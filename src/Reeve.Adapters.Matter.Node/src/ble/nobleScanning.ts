import { MatterBle } from '@matter/protocol';

import type { LogSink } from '../matter/environment.js';
import type { NoblePeripheralLike, NobleScanningClient } from './NobleProxyRadio.js';
import type { ProxyRadioState } from './proxyProtocol.js';
import { rememberRecentKey } from './recentAddresses.js';

export interface NobleServiceData {
  readonly uuid: string;
  readonly data: Buffer | Uint8Array;
}

export interface NobleAdvertisingPeripheral extends NoblePeripheralLike {
  readonly connectable?: boolean | undefined;
  readonly advertisement: { readonly localName?: string | undefined; readonly serviceData?: readonly NobleServiceData[] | undefined };
}

export interface NobleLike {
  on(event: 'stateChange', listener: (state: string) => void): unknown;
  on(event: 'discover', listener: (peripheral: NobleAdvertisingPeripheral) => void): unknown;
  startScanningAsync(serviceUuids: string[], allowDuplicates: boolean): Promise<void>;
  stopScanningAsync(): Promise<void>;
  removeAllListeners(): unknown;
}

const KNOWN_STATES: readonly ProxyRadioState[] = [
  'poweredOn',
  'poweredOff',
  'resetting',
  'unauthorized',
  'unsupported',
  'unknown',
];

export interface NobleScanningOptions {
  readonly noble: NobleLike;
  readonly log: LogSink;
  readonly onStateChange?: (state: ProxyRadioState) => void;
}

export class NobleScanning implements NobleScanningClient {
  #state: ProxyRadioState = 'unknown';
  #wanted = false;
  #scanning = false;
  #generation = 0;
  #callback: ((peripheral: NoblePeripheralLike, serviceData: Uint8Array) => void) | undefined;

  readonly #noble: NobleLike;
  readonly #log: LogSink;
  readonly #onStateChange: ((state: ProxyRadioState) => void) | undefined;

  constructor(options: NobleScanningOptions) {
    this.#noble = options.noble;
    this.#log = options.log;
    this.#onStateChange = options.onStateChange;

    this.#noble.on('stateChange', raw => {
      const state = (KNOWN_STATES as readonly string[]).includes(raw) ? (raw as ProxyRadioState) : 'unknown';
      this.#state = state;
      this.#log(state === 'poweredOn' ? 'info' : 'warn', `the Bluetooth radio is ${state}`, { state, raw });
      this.#onStateChange?.(state);
      if (state === 'poweredOn') {
        if (this.#wanted) void this.startScanning();
        return;
      }
      this.#scanning = false;
    });

    this.#noble.on('discover', peripheral => this.#discovered(peripheral));
  }

  readonly #announced = new Set<string>();

  get state(): ProxyRadioState {
    return this.#state;
  }

  get scanGeneration(): number {
    return this.#generation;
  }

  setDiscoveryCallback(callback: (peripheral: NoblePeripheralLike, serviceData: Uint8Array) => void): void {
    this.#callback = callback;
  }

  async startScanning(): Promise<void> {
    this.#wanted = true;
    if (this.#scanning) return;
    if (this.#state !== 'poweredOn') {
      this.#log('warn', 'asked to scan while the Bluetooth radio is not powered on — deferring', {
        state: this.#state,
      });
      return;
    }
    this.#log('info', 'scanning for Matter devices', { service: MatterBle.SERVICE_UUID_SHORT });
    await this.#scan();
  }

  async stopScanning(): Promise<void> {
    this.#wanted = false;
    if (!this.#scanning) return;
    this.#scanning = false;
    this.#log('info', 'no longer scanning for Matter devices', {});
    await this.#noble.stopScanningAsync();
  }

  async pauseScanning(): Promise<void> {
    if (!this.#scanning) return;
    this.#scanning = false;
    this.#log('info', 'pausing the scan to open a connection', {});
    await this.#noble.stopScanningAsync();
  }

  async resumeScanning(): Promise<void> {
    if (!this.#wanted || this.#scanning || this.#state !== 'poweredOn') return;
    this.#log('info', 'resuming the scan', {});
    await this.#scan();
  }

  async #scan(): Promise<void> {
    this.#scanning = true;
    this.#generation++;
    try {
      await this.#noble.startScanningAsync([MatterBle.SERVICE_UUID_SHORT], true);
    } catch (error) {
      this.#scanning = false;
      this.#log('warn', 'the Bluetooth radio refused to start scanning', { error: String(error) });
      throw error;
    }
  }

  close(): void {
    this.#noble.removeAllListeners();
  }

  #discovered(peripheral: NobleAdvertisingPeripheral): void {
    if (peripheral.connectable === false) {
      return;
    }
    const matter = (peripheral.advertisement.serviceData ?? []).find(entry => MatterBle.isServiceUuid(entry.uuid));
    if (matter === undefined) return;
    if (matter.data.length !== 8) {
      this.#log('info', 'a peripheral advertises the Matter service with the wrong payload length — ignoring', {
        peripheral: peripheral.address,
        bytes: matter.data.length,
      });
      return;
    }
    const announced = this.#announced.has(peripheral.address);
    rememberRecentKey(this.#announced, peripheral.address);
    if (!announced) this.#log('info', 'heard a Matter device', { peripheral: peripheral.address });
    this.#callback?.(peripheral, new Uint8Array(matter.data));
  }
}
