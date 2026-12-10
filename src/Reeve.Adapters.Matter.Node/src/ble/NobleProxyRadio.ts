import { inspect } from 'node:util';
import type { LogSink } from '../matter/environment.js';
import type { ProxyRadio } from './ProxyRadio.js';
import { normalizeBleUuid, type ProxyRadioState } from './proxyProtocol.js';
import { radioFaultHint } from './radioFault.js';
import { rememberRecent } from './recentAddresses.js';

export interface NobleCharacteristicLike {
  readonly uuid: string;
  readonly properties?: readonly string[];
  readAsync(): Promise<Buffer>;
  writeAsync(data: Buffer, withoutResponse: boolean): Promise<void>;
  subscribeAsync(): Promise<void>;
  unsubscribeAsync(): Promise<void>;
  on(event: 'data', listener: (data: Buffer, isNotification: boolean) => void): unknown;
  removeListener(event: 'data', listener: (data: Buffer, isNotification: boolean) => void): unknown;
}

export interface NobleServiceLike {
  readonly uuid: string;
  discoverCharacteristicsAsync(): Promise<NobleCharacteristicLike[]>;
}

export interface NoblePeripheralLike {
  readonly address: string;
  readonly state: string;
  readonly mtu?: number | null | undefined;
  connectAsync(): Promise<void>;
  cancelConnect?(): void;
  disconnectAsync(): Promise<void>;
  discoverServicesAsync(uuids?: string[]): Promise<NobleServiceLike[]>;
  once(event: 'disconnect', listener: (reason: unknown) => void): unknown;
  once(event: 'mtu', listener: (mtu: number) => void): unknown;
  removeListener?(event: 'mtu', listener: (mtu: number) => void): unknown;
}

export interface NobleScanningClient {
  setDiscoveryCallback(callback: (peripheral: NoblePeripheralLike, serviceData: Uint8Array) => void): void;
  startScanning(): Promise<void>;
  stopScanning(): Promise<void>;
  pauseScanning(): Promise<void>;
  resumeScanning(): Promise<void>;
  readonly scanGeneration: number;
  close?(): void;
}

const ATT_MTU_TIMEOUT_MS = 2_000;

const CONNECT_TIMEOUT_MS = 15_000;

const RADIO_READY_GRACE_MS = 3_000;

export interface NobleProxyRadioOptions {
  readonly log: LogSink;
  readonly client: NobleScanningClient;
  readonly initialState?: ProxyRadioState;
  readonly attMtuTimeoutMs?: number;
  readonly connectTimeoutMs?: number;
  readonly radioReadyGraceMs?: number;
}

interface Sighting {
  readonly peripheral: NoblePeripheralLike;
  readonly generation: number;
}

interface Open {
  readonly peripheral: NoblePeripheralLike;
  readonly characteristics: Map<string, NobleCharacteristicLike>;
  readonly listeners: Map<string, (data: Buffer, isNotification: boolean) => void>;
  readonly services: Map<string, string>;
}

export class NobleProxyRadio implements ProxyRadio {
  #state: ProxyRadioState;
  readonly #log: LogSink;
  readonly #client: NobleScanningClient;
  readonly #attMtuTimeoutMs: number;
  readonly #connectTimeoutMs: number;
  readonly #radioReadyGraceMs: number;
  readonly #known = new Map<string, Sighting>();
  readonly #sightingWaiters = new Map<string, Set<() => void>>();
  readonly #stateWaiters = new Set<() => void>();
  #scanWanted = false;
  readonly #open = new Map<string, Open>();
  #connecting = 0;
  #deferralLogged = false;

  #stateChange: ((state: ProxyRadioState) => void) | undefined;
  #discovered: ((peripheral: string, serviceData: Uint8Array) => void) | undefined;
  #disconnected: ((peripheral: string, reason: string) => void) | undefined;
  #notify:
    | ((peripheral: string, service: string, characteristic: string, data: Uint8Array) => void)
    | undefined;

  constructor(options: NobleProxyRadioOptions) {
    this.#log = options.log;
    this.#client = options.client;
    this.#attMtuTimeoutMs = options.attMtuTimeoutMs ?? ATT_MTU_TIMEOUT_MS;
    this.#connectTimeoutMs = options.connectTimeoutMs ?? CONNECT_TIMEOUT_MS;
    this.#radioReadyGraceMs = options.radioReadyGraceMs ?? RADIO_READY_GRACE_MS;
    this.#state = options.initialState ?? 'unknown';
    this.#client.setDiscoveryCallback((peripheral, serviceData) => {
      rememberRecent(this.#known, peripheral.address, { peripheral, generation: this.#client.scanGeneration });
      for (const wake of [...(this.#sightingWaiters.get(peripheral.address) ?? [])]) wake();
      this.#discovered?.(peripheral.address, serviceData);
    });
  }

  get state(): ProxyRadioState {
    return this.#state;
  }

  announceState(state: ProxyRadioState): void {
    this.#state = state;
    if (state === 'poweredOn') this.#deferralLogged = false;
    for (const wake of [...this.#stateWaiters]) wake();
    this.#stateChange?.(state);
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
    this.#scanWanted = true;
    if (this.#state !== 'poweredOn' && !this.#deferralLogged) {
      this.#deferralLogged = true;
      this.#log('error', 'asked to scan while the Bluetooth radio is not powered on — the scan starts when it is', {
        state: this.#state,
        cause: radioFaultHint(this.#state),
      });
    }
    await this.#client.startScanning();
  }

  async stopScanning(): Promise<void> {
    this.#scanWanted = false;
    await this.#client.stopScanning();
  }

  async #requirePoweredOn(what: string): Promise<void> {
    if (isTransient(this.#state)) await this.#waitForState(this.#radioReadyGraceMs);
    if (this.#state === 'poweredOn') return;
    throw new Error(
      `the Bluetooth radio is ${this.#state}, not poweredOn, so the proxy cannot ${what}: ${radioFaultHint(this.#state)}`,
    );
  }

  async #waitForState(timeoutMs: number): Promise<void> {
    await new Promise<void>(resolve => {
      const settle = (): void => {
        if (isTransient(this.#state)) return;
        clearTimeout(timer);
        this.#stateWaiters.delete(settle);
        resolve();
      };
      const timer = setTimeout(() => {
        this.#stateWaiters.delete(settle);
        resolve();
      }, timeoutMs);
      this.#stateWaiters.add(settle);
    });
  }

  async connect(address: string): Promise<number> {
    const known = this.#known.get(address);
    if (known === undefined) {
      throw new Error(`no such peripheral ${address} — it has not been seen in a scan`);
    }
    let peripheral = known.peripheral;
    if (peripheral.state !== 'connected') {
      await this.#requirePoweredOn(`connect to ${address}`);
      if (known.generation !== this.#client.scanGeneration) peripheral = await this.#hearAgain(address);
      await this.#client.pauseScanning();
      await this.#connectWithin(address, peripheral);
    }
    this.#open.set(address, {
      peripheral,
      characteristics: new Map(),
      listeners: new Map(),
      services: new Map(),
    });
    peripheral.once('disconnect', reason => {
      this.#forget(address);
      this.#log('info', 'a BLE peripheral disconnected', { peripheral: address, reason: describeReason(reason) });
      this.#disconnected?.(address, describeReason(reason));
    });
    return await this.#negotiatedMtu(peripheral, address);
  }

  async #hearAgain(address: string): Promise<NoblePeripheralLike> {
    const started = Date.now();
    this.#log('info', 'the peripheral was last heard before the current scan started — waiting to hear it again', {
      peripheral: address,
      waitMs: this.#connectTimeoutMs,
    });
    const borrowed = !this.#scanWanted;
    if (borrowed) await this.#client.startScanning();
    else await this.#resumeIfIdle();
    try {
      const heard = await new Promise<boolean>(resolve => {
        const wake = (): void => {
          if ((this.#known.get(address)?.generation ?? -1) !== this.#client.scanGeneration) return;
          done(true);
        };
        const done = (result: boolean): void => {
          clearTimeout(timer);
          const waiting = this.#sightingWaiters.get(address);
          waiting?.delete(wake);
          if (waiting?.size === 0) this.#sightingWaiters.delete(address);
          resolve(result);
        };
        const timer = setTimeout(() => done(false), this.#connectTimeoutMs);
        const waiters = this.#sightingWaiters.get(address) ?? new Set<() => void>();
        waiters.add(wake);
        this.#sightingWaiters.set(address, waiters);
      });
      if (!heard) {
        this.#expire(address);
        this.#log('warn', 'a peripheral was not heard again, so no connection was opened to it', {
          peripheral: address,
          elapsedMs: Date.now() - started,
        });
        throw new Error(
          `no such peripheral ${address} — not heard again since the scan started (waited ${Date.now() - started} ms)`,
        );
      }
      const heardAgain = this.#known.get(address);
      if (heardAgain === undefined) {
        throw new Error(`no such peripheral ${address} — it was forgotten while waiting to hear it again`);
      }
      return heardAgain.peripheral;
    } finally {
      if (borrowed && !this.#scanWanted) await this.#client.stopScanning().catch(() => undefined);
    }
  }

  async #connectWithin(address: string, peripheral: NoblePeripheralLike): Promise<void> {
    const started = Date.now();
    this.#connecting++;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let attempt: Promise<void> | undefined;
    let timedOut = false;
    let failure: unknown;
    try {
      attempt = peripheral.connectAsync();
      const outcome = await Promise.race([
        attempt.then(() => 'connected' as const),
        new Promise<'timeout'>(resolve => {
          timer = setTimeout(() => resolve('timeout'), this.#connectTimeoutMs);
        }),
      ]);
      timedOut = outcome === 'timeout';
    } catch (error) {
      failure = error;
    } finally {
      clearTimeout(timer);
      this.#connecting--;
    }
    if (!timedOut && failure === undefined) return;

    this.#expire(address);
    const elapsedMs = Date.now() - started;
    if (timedOut) {
      try {
        peripheral.cancelConnect?.();
      } catch (error) {
        this.#log('warn', 'the pending BLE connection could not be cancelled at the radio', {
          peripheral: address,
          error: String(error),
        });
      }
      attempt?.then(
        () => void peripheral.disconnectAsync().catch(() => undefined),
        () => undefined,
      );
      this.#log('warn', 'a BLE connection did not complete in time — cancelled, and the scan resumes', {
        peripheral: address,
        elapsedMs,
        timeoutMs: this.#connectTimeoutMs,
      });
    } else {
      this.#log('warn', 'a BLE connection attempt failed', { peripheral: address, elapsedMs, error: String(failure) });
    }
    await this.#resumeIfIdle();
    if (!timedOut) throw failure;
    throw new Error(`connecting to ${address} did not complete within ${elapsedMs} ms — the device did not answer`);
  }

  #expire(address: string): void {
    const known = this.#known.get(address);
    if (known !== undefined) this.#known.set(address, { peripheral: known.peripheral, generation: -1 });
  }

  async #negotiatedMtu(peripheral: NoblePeripheralLike, address: string): Promise<number> {
    const known = peripheral.mtu;
    if (typeof known === 'number' && known > 0) return known;

    const mtu = await new Promise<number>(resolve => {
      let timer: ReturnType<typeof setTimeout> | undefined;
      const settle = (negotiated: number): void => {
        clearTimeout(timer);
        resolve(negotiated);
      };
      timer = setTimeout(() => {
        peripheral.removeListener?.('mtu', settle);
        resolve(0);
      }, this.#attMtuTimeoutMs);
      peripheral.once('mtu', settle);
    });

    this.#log(
      mtu > 0 ? 'info' : 'warn',
      mtu > 0
        ? 'the ATT MTU exchange answered'
        : 'the ATT MTU exchange did not answer — every BTP segment falls back to the 20-byte floor',
      { peripheral: address, mtu },
    );
    return mtu;
  }

  async disconnect(address: string): Promise<void> {
    const open = this.#open.get(address);
    this.#forget(address);
    if (open === undefined) return;
    if (open.peripheral.state === 'connected') {
      await open.peripheral.disconnectAsync();
    }
  }

  async discover(address: string, service: string): Promise<readonly string[]> {
    const open = this.#require(address);
    const wanted = normalizeBleUuid(service);
    const services = await open.peripheral.discoverServicesAsync([service]);
    const found: string[] = [];
    for (const candidate of services) {
      if (normalizeBleUuid(candidate.uuid) !== wanted) continue;
      for (const characteristic of await candidate.discoverCharacteristicsAsync()) {
        const key = normalizeBleUuid(characteristic.uuid);
        open.characteristics.set(key, characteristic);
        open.services.set(key, candidate.uuid);
        found.push(characteristic.uuid);
        this.#log('info', 'characteristic', {
          peripheral: address,
          uuid: characteristic.uuid,
          properties: (characteristic as { properties?: readonly string[] }).properties?.join(',') ?? 'unknown',
        });
      }
    }
    return found;
  }

  async read(address: string, _service: string, characteristic: string): Promise<Uint8Array> {
    const found = this.#characteristic(address, characteristic);
    return new Uint8Array(await found.readAsync());
  }

  async write(
    address: string,
    _service: string,
    characteristic: string,
    data: Uint8Array,
    withResponse: boolean,
  ): Promise<void> {
    const found = this.#characteristic(address, characteristic);
    this.#log('info', 'writing', {
      peripheral: address,
      characteristic: found.uuid,
      bytes: data.length,
      withResponse,
    });
    await found.writeAsync(Buffer.from(data), !withResponse);
  }

  async subscribe(address: string, _service: string, characteristic: string): Promise<void> {
    const open = this.#require(address);
    const key = normalizeBleUuid(characteristic);
    const found = this.#characteristic(address, characteristic);
    if (open.listeners.has(key)) return;

    const listener = (data: Buffer): void => {
      this.#log('info', 'a notification arrived', {
        peripheral: address,
        characteristic: found.uuid,
        bytes: data.length,
      });
      this.#notify?.(address, open.services.get(key) ?? characteristic, found.uuid, new Uint8Array(data));
    };
    open.listeners.set(key, listener);
    found.on('data', listener);
    await found.subscribeAsync();
    this.#log('info', 'subscribed', {
      peripheral: address,
      characteristic: found.uuid,
      properties: (found as { properties?: readonly string[] }).properties?.join(',') ?? 'unknown',
    });
  }

  async unsubscribe(address: string, _service: string, characteristic: string): Promise<void> {
    const open = this.#require(address);
    const key = normalizeBleUuid(characteristic);
    const found = this.#characteristic(address, characteristic);
    const listener = open.listeners.get(key);
    if (listener !== undefined) {
      found.removeListener('data', listener);
      open.listeners.delete(key);
    }
    await found.unsubscribeAsync();
  }

  #require(address: string): Open {
    const open = this.#open.get(address);
    if (open === undefined) throw new Error(`peripheral ${address} is not connected`);
    return open;
  }

  #characteristic(address: string, characteristic: string): NobleCharacteristicLike {
    const open = this.#require(address);
    const found = open.characteristics.get(normalizeBleUuid(characteristic));
    if (found === undefined) {
      throw new Error(`no such characteristic ${characteristic} on ${address} — discover the service first`);
    }
    return found;
  }

  #forget(address: string): void {
    const open = this.#open.get(address);
    if (open === undefined) return;
    this.#open.delete(address);
    this.#expire(address);
    for (const [key, listener] of open.listeners) {
      open.characteristics.get(key)?.removeListener('data', listener);
    }
    open.listeners.clear();
    void this.#resumeIfIdle();
  }

  async #resumeIfIdle(): Promise<void> {
    if (this.#connecting > 0) return;
    if (this.#open.size > 0) return;
    await this.#client.resumeScanning().catch(() => undefined);
  }
}

function isTransient(state: ProxyRadioState): boolean {
  return state === 'unknown' || state === 'resetting' || state === 'poweredOff';
}

function describeReason(reason: unknown): string {
  if (typeof reason === 'number') return `0x${reason.toString(16).padStart(2, '0')}`;
  if (reason === undefined) return 'unknown';
  return typeof reason === 'string' ? reason : inspect(reason);
}
