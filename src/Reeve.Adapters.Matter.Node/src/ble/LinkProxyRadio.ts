import type { LogSink } from '../matter/environment.js';
import { BleProxyRequestError, type BleProxyLink, type ProxyEvent } from './BleProxyLink.js';
import { BLE_CONNECT_TIMEOUT_MS, RadioDisconnectedError, type ProxyRadio } from './ProxyRadio.js';
import type { ProxyRadioState } from './proxyProtocol.js';

export interface LinkProxyRadioOptions {
  readonly link: BleProxyLink;
  readonly log: LogSink;
  readonly initialState: ProxyRadioState;
  readonly connectTimeoutMs?: number;
}

export class LinkProxyRadio implements ProxyRadio {
  readonly #link: BleProxyLink;
  readonly #log: LogSink;
  readonly #connectTimeoutMs: number;
  readonly #held = new Set<string>();
  #state: ProxyRadioState;
  #stateChange: ((state: ProxyRadioState) => void) | undefined;
  #discovered: ((peripheral: string, serviceData: Uint8Array) => void) | undefined;
  #disconnected: ((peripheral: string, reason: string) => void) | undefined;
  #notify:
    | ((peripheral: string, service: string, characteristic: string, data: Uint8Array) => void)
    | undefined;

  constructor(options: LinkProxyRadioOptions) {
    this.#link = options.link;
    this.#log = options.log;
    this.#state = options.initialState;
    this.#connectTimeoutMs = options.connectTimeoutMs ?? BLE_CONNECT_TIMEOUT_MS;
    this.#link.onEvent(event => this.#handle(event));
    this.#link.onClosed(reason => this.#linkEnded(reason));
  }

  get state(): ProxyRadioState {
    return this.#state;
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
    await this.#request({ op: 'scan.start' });
  }

  async stopScanning(): Promise<void> {
    if (this.#link.closed) return;
    await this.#request({ op: 'scan.stop' });
  }

  async connect(peripheral: string): Promise<number> {
    const result = await this.#request({ op: 'connect', peripheral }, this.#connectTimeoutMs);
    this.#held.add(peripheral);
    return result.attMtu ?? 0;
  }

  async disconnect(peripheral: string): Promise<void> {
    this.#held.delete(peripheral);
    await this.#request({ op: 'disconnect', peripheral });
  }

  async discover(peripheral: string, service: string): Promise<readonly string[]> {
    const result = await this.#request({ op: 'discover', peripheral, service });
    return result.characteristics ?? [];
  }

  async read(peripheral: string, service: string, characteristic: string): Promise<Uint8Array> {
    const result = await this.#request({ op: 'read', peripheral, service, characteristic });
    if (result.data === undefined) {
      throw new Error(`the BLE proxy answered a read of ${characteristic} on ${peripheral} with no data`);
    }
    return result.data;
  }

  async write(
    peripheral: string,
    service: string,
    characteristic: string,
    data: Uint8Array,
    withResponse: boolean,
  ): Promise<void> {
    await this.#request({ op: 'write', peripheral, service, characteristic, data, withResponse });
  }

  async subscribe(peripheral: string, service: string, characteristic: string): Promise<void> {
    await this.#request({ op: 'subscribe', peripheral, service, characteristic });
  }

  async unsubscribe(peripheral: string, service: string, characteristic: string): Promise<void> {
    await this.#request({ op: 'unsubscribe', peripheral, service, characteristic });
  }

  async #request(
    args: Parameters<BleProxyLink['request']>[0],
    timeoutMs?: number,
  ): Promise<Awaited<ReturnType<BleProxyLink['request']>>> {
    try {
      return await this.#link.request(args, timeoutMs === undefined ? {} : { timeoutMs });
    } catch (error) {
      if (error instanceof BleProxyRequestError && error.reason === 'disconnected') {
        throw new RadioDisconnectedError(error.message, { cause: error });
      }
      if (this.#link.closed) {
        throw new RadioDisconnectedError(
          error instanceof Error ? error.message : String(error),
          { cause: error },
        );
      }
      throw error;
    }
  }

  #handle(event: ProxyEvent): void {
    switch (event.event) {
      case 'radioState':
        this.#state = event.state;
        this.#stateChange?.(event.state);
        return;
      case 'discovered':
        this.#discovered?.(event.peripheral, event.serviceData);
        return;
      case 'notify':
        this.#notify?.(event.peripheral, event.service, event.characteristic, event.data);
        return;
      case 'peripheralDisconnected':
        this.#held.delete(event.peripheral);
        this.#disconnected?.(event.peripheral, event.reason);
        return;
    }
  }

  #linkEnded(reason: string): void {
    const held = [...this.#held];
    this.#held.clear();
    if (held.length > 0) {
      this.#log('warn', 'the BLE proxy link ended — every open peripheral session is gone with it', {
        sessions: held.length,
        reason,
      });
    }
    for (const peripheral of held) this.#disconnected?.(peripheral, `the BLE proxy link ended: ${reason}`);
  }
}
