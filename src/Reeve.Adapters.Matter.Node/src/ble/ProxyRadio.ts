import type { ProxyRadioState } from './proxyProtocol.js';

export const BLE_CONNECT_TIMEOUT_MS = 120_000;

export class RadioDisconnectedError extends Error {
  constructor(message: string, options?: { cause?: unknown }) {
    super(message, options);
    this.name = 'RadioDisconnectedError';
  }
}

export interface ProxyRadio {
  readonly state: ProxyRadioState;
  onStateChange(listener: (state: ProxyRadioState) => void): void;
  onDiscovered(listener: (peripheral: string, serviceData: Uint8Array) => void): void;
  onDisconnected(listener: (peripheral: string, reason: string) => void): void;
  onNotify(
    listener: (peripheral: string, service: string, characteristic: string, data: Uint8Array) => void,
  ): void;

  startScanning(): Promise<void>;
  stopScanning(): Promise<void>;
  connect(peripheral: string): Promise<number>;
  disconnect(peripheral: string): Promise<void>;
  discover(peripheral: string, service: string): Promise<readonly string[]>;
  read(peripheral: string, service: string, characteristic: string): Promise<Uint8Array>;
  write(
    peripheral: string,
    service: string,
    characteristic: string,
    data: Uint8Array,
    withResponse: boolean,
  ): Promise<void>;
  subscribe(peripheral: string, service: string, characteristic: string): Promise<void>;
  unsubscribe(peripheral: string, service: string, characteristic: string): Promise<void>;
}
