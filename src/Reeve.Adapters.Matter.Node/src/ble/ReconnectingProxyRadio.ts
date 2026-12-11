import type { LogSink } from '../matter/environment.js';
import { RadioDisconnectedError, type ProxyRadio } from './ProxyRadio.js';
import type { ProxyRadioState } from './proxyProtocol.js';

export interface RadioSession {
  readonly radio: ProxyRadio;
  readonly ended: Promise<string>;
  close(): Promise<void>;
}

export type OpenRadio = () => Promise<RadioSession>;

const FIRST_RETRY_DELAY_MS = 1_000;

const MAX_RETRY_DELAY_MS = 30_000;

const UNREACHABLE_HEARTBEAT_MS = 60_000;

export interface ReconnectingProxyRadioOptions {
  readonly first?: RadioSession | undefined;
  readonly open: OpenRadio;
  readonly log: LogSink;
  readonly firstRetryDelayMs?: number;
  readonly maxRetryDelayMs?: number;
  readonly unreachableHeartbeatMs?: number;
}

export class ReconnectingProxyRadio implements ProxyRadio {
  #session: RadioSession | undefined;
  #state: ProxyRadioState;
  #stateSince = Date.now();
  #wantScan = false;
  #closed = false;
  #everConnected = false;
  #downSince = 0;
  #reconnecting = false;
  #lastComplaintAt = 0;

  readonly #open: OpenRadio;
  readonly #log: LogSink;
  readonly #firstRetryDelayMs: number;
  readonly #maxRetryDelayMs: number;
  readonly #heartbeatMs: number;

  #stateChange: ((state: ProxyRadioState) => void) | undefined;
  #discovered: ((peripheral: string, serviceData: Uint8Array) => void) | undefined;
  #disconnected: ((peripheral: string, reason: string) => void) | undefined;
  #notify:
    | ((peripheral: string, service: string, characteristic: string, data: Uint8Array) => void)
    | undefined;

  constructor(options: ReconnectingProxyRadioOptions) {
    this.#open = options.open;
    this.#log = options.log;
    this.#firstRetryDelayMs = options.firstRetryDelayMs ?? FIRST_RETRY_DELAY_MS;
    this.#maxRetryDelayMs = options.maxRetryDelayMs ?? MAX_RETRY_DELAY_MS;
    this.#heartbeatMs = options.unreachableHeartbeatMs ?? UNREACHABLE_HEARTBEAT_MS;
    this.#state = options.first?.radio.state ?? 'unknown';
    if (options.first !== undefined) this.#adopt(options.first);
  }

  start(): this {
    if (this.#session !== undefined || this.#closed || this.#reconnecting) return this;
    this.#reconnecting = true;
    this.#downSince = Date.now();
    void this.#reconnect();
    return this;
  }

  get state(): ProxyRadioState {
    return this.#state;
  }

  get connected(): boolean {
    return this.#session !== undefined;
  }

  get stateForMs(): number {
    return Date.now() - this.#stateSince;
  }

  onStateChange(listener: (state: ProxyRadioState) => void): void {
    this.#stateChange = listener;
  }
  onDiscovered(listener: (peripheral: string, serviceData: Uint8Array) => void): void {
    this.#discovered = listener;
  }
  onDisconnected(listener: (peripheral: string, reason: string) => void): void {
    this.#disconnected = listener;
  }
  onNotify(
    listener: (peripheral: string, service: string, characteristic: string, data: Uint8Array) => void,
  ): void {
    this.#notify = listener;
  }

  async startScanning(): Promise<void> {
    this.#wantScan = true;
    await this.#live().startScanning();
  }

  async stopScanning(): Promise<void> {
    this.#wantScan = false;
    if (this.#session === undefined) return;
    await this.#session.radio.stopScanning();
  }

  async connect(peripheral: string): Promise<number> {
    return this.#live().connect(peripheral);
  }

  async disconnect(peripheral: string): Promise<void> {
    if (this.#session === undefined) return;
    await this.#session.radio.disconnect(peripheral);
  }

  async discover(peripheral: string, service: string): Promise<readonly string[]> {
    return this.#live().discover(peripheral, service);
  }

  async read(peripheral: string, service: string, characteristic: string): Promise<Uint8Array> {
    return this.#live().read(peripheral, service, characteristic);
  }

  async write(
    peripheral: string,
    service: string,
    characteristic: string,
    data: Uint8Array,
    withResponse: boolean,
  ): Promise<void> {
    await this.#live().write(peripheral, service, characteristic, data, withResponse);
  }

  async subscribe(peripheral: string, service: string, characteristic: string): Promise<void> {
    await this.#live().subscribe(peripheral, service, characteristic);
  }

  async unsubscribe(peripheral: string, service: string, characteristic: string): Promise<void> {
    await this.#live().unsubscribe(peripheral, service, characteristic);
  }

  async close(): Promise<void> {
    this.#closed = true;
    const session = this.#session;
    this.#session = undefined;
    await session?.close().catch(() => undefined);
  }

  #live(): ProxyRadio {
    if (this.#session === undefined) {
      throw new RadioDisconnectedError('the BLE proxy is not connected — reconnecting');
    }
    return this.#session.radio;
  }

  #adopt(session: RadioSession): void {
    this.#session = session;
    this.#everConnected = true;
    session.radio.onStateChange(state => {
      this.#setState(state);
      this.#stateChange?.(state);
    });
    session.radio.onDiscovered((peripheral, serviceData) => this.#discovered?.(peripheral, serviceData));
    session.radio.onDisconnected((peripheral, reason) => this.#disconnected?.(peripheral, reason));
    session.radio.onNotify((peripheral, service, characteristic, data) =>
      this.#notify?.(peripheral, service, characteristic, data),
    );
    this.#state = session.radio.state;
    this.#stateSince = Date.now();
    void session.ended.then(reason => this.#ended(reason));
  }

  #setState(state: ProxyRadioState): void {
    if (state !== this.#state) this.#stateSince = Date.now();
    this.#state = state;
  }

  #ended(reason: string): void {
    if (this.#closed) return;
    this.#session = undefined;
    this.#downSince = Date.now();
    this.#setState('unknown');
    this.#stateChange?.('unknown');
    this.#log('warn', 'the BLE proxy went away — reconnecting', { reason });
    void this.#reconnect();
  }

  async #reconnect(): Promise<void> {
    let delay = this.#firstRetryDelayMs;
    let attempt = 0;
    while (!this.#closed) {
      attempt++;
      await this.#wait(delay);
      if (this.#closed) return;
      try {
        const session = await this.#open();
        if (this.#closed) {
          await session.close().catch(() => undefined);
          return;
        }
        this.#announceArrival(session, attempt);
        if (this.#wantScan) await this.#resumeScanning();
        return;
      } catch (error) {
        this.#complainIfDue(attempt, delay, error);
        delay = Math.min(delay * 2, this.#maxRetryDelayMs);
      }
    }
  }

  #announceArrival(session: RadioSession, attempt: number): void {
    const arrived = !this.#everConnected;
    this.#adopt(session);
    this.#log(
      session.radio.state === 'poweredOn' ? 'info' : 'warn',
      arrived
        ? 'the BLE proxy answered at last — commissioning over BLE is available'
        : 'the BLE proxy is back',
      { radio: session.radio.state, attempts: attempt, downForMs: Date.now() - this.#downSince },
    );
    this.#stateChange?.(this.#state);
  }

  #resumeScanning(): Promise<void> | undefined {
    return this.#session?.radio.startScanning().catch((error: unknown) => {
      this.#log('warn', 'the BLE proxy came back but would not resume scanning', {
        error: String(error),
      });
    });
  }

  #complainIfDue(attempt: number, delay: number, error: unknown): void {
    const now = Date.now();
    if (attempt !== 1 && now - this.#lastComplaintAt < this.#heartbeatMs) return;
    this.#lastComplaintAt = now;
    this.#log('warn', 'the BLE proxy is still unreachable', {
      attempt,
      downForMs: now - this.#downSince,
      nextAttemptInMs: Math.min(delay * 2, this.#maxRetryDelayMs),
      error: String(error),
    });
  }

  async #wait(delay: number): Promise<void> {
    await new Promise<void>(resolve => {
      setTimeout(resolve, delay).unref();
    });
  }
}
