import { BLE_CONNECT_TIMEOUT_MS } from './ProxyRadio.js';
import type { ProxyRadioState } from './proxyProtocol.js';

export type RadioTransport = 'hci' | 'esphome';

export function radioFaultHint(state: ProxyRadioState, transport: RadioTransport = 'hci'): string {
  return transport === 'esphome' ? esphomeHint(state) : hciHint(state);
}

function hciHint(state: ProxyRadioState): string {
  switch (state) {
    case 'unknown':
      return (
        'it never answered: the process most likely cannot open the HCI socket (it needs root, or ' +
        'CAP_NET_RAW and CAP_NET_ADMIN), the adapter is down (hciconfig up), or rfkill blocks it'
      );
    case 'unauthorized':
      return 'opening the HCI socket was refused with EPERM: run as root, or grant CAP_NET_RAW and CAP_NET_ADMIN';
    case 'unsupported':
      return (
        'no usable Bluetooth LE adapter answered on the bound HCI index (or the socket could not be opened: ' +
        'EPERM/EACCES): check the adapter exists, supports LE, and the process may open it'
      );
    case 'poweredOff':
      return 'the adapter is down or blocked: bring it up (hciconfig up) and clear any rfkill block';
    case 'resetting':
      return 'the adapter is resetting; it did not come back within the wait';
    case 'poweredOn':
      return 'the radio is powered on';
  }
}

function esphomeHint(state: ProxyRadioState): string {
  switch (state) {
    case 'unknown':
      return 'the board has not reported its scanner state yet; it does so once a scan is subscribed';
    case 'poweredOff':
    case 'resetting':
      return 'the board\'s scanner is idle or stopped, which is normal between scans';
    case 'unsupported':
      return 'the board reported its BLE scanner as failed: check its esp32_ble and bluetooth_proxy configuration';
    case 'unauthorized':
      return 'the board refused the request';
    case 'poweredOn':
      return 'the board\'s scanner is running';
  }
}

export interface RadioSnapshot {
  readonly transport: RadioTransport;
  readonly state: ProxyRadioState;
  readonly connected: boolean;
  readonly stateForMs: number;
}

export const POWERED_OFF_GRACE_MS = 8_000;
export const UNANSWERED_RADIO_MS = 15_000;

export interface BleOnlyFaultOptions {
  readonly poweredOffGraceMs?: number;
  readonly unansweredMs?: number;
  readonly sleep?: (ms: number) => Promise<void>;
}

export async function bleOnlyFault(
  read: () => RadioSnapshot | undefined,
  options: BleOnlyFaultOptions = {},
): Promise<string | undefined> {
  const graceMs = options.poweredOffGraceMs ?? POWERED_OFF_GRACE_MS;
  const unansweredMs = options.unansweredMs ?? UNANSWERED_RADIO_MS;
  const sleep = options.sleep ?? (ms => new Promise<void>(resolve => setTimeout(resolve, ms)));
  const refusal = (state: ProxyRadioState): string =>
    `This device can only be commissioned over Bluetooth, but the Bluetooth radio on the proxy host is ${state}, not powered on: ${radioFaultHint(state)}.`;
  for (;;) {
    const snapshot = read();
    if (snapshot === undefined || snapshot.transport !== 'hci' || !snapshot.connected) return undefined;
    switch (snapshot.state) {
      case 'unauthorized':
      case 'unsupported':
        return refusal(snapshot.state);
      case 'unknown':
        return snapshot.stateForMs >= unansweredMs ? refusal('unknown') : undefined;
      case 'poweredOff':
        if (snapshot.stateForMs >= graceMs) return refusal('poweredOff');
        await sleep(Math.min(250, graceMs - snapshot.stateForMs));
        continue;
      default:
        return undefined;
    }
  }
}

export function describePermissionFailure(error: unknown): string | undefined {
  const code = (error as { code?: unknown } | null | undefined)?.code;
  if (code !== 'EPERM' && code !== 'EACCES') return undefined;
  const syscall = (error as { syscall?: unknown }).syscall;
  return (
    `${String(code)}${typeof syscall === 'string' ? ` from ${syscall}` : ''}: the process is not allowed to ` +
    'open the Bluetooth HCI socket — run it as root, or grant CAP_NET_RAW and CAP_NET_ADMIN'
  );
}

export function readMilliseconds(raw: string | undefined, name: string, fallback: number): number {
  if (raw === undefined || raw === '') return fallback;
  const value = Number(raw);
  if (!Number.isInteger(value) || value <= 0) {
    throw new Error(`${name} must be a positive whole number of milliseconds, got "${raw}"`);
  }
  return value;
}

export const MAX_CONNECT_TIMEOUT_MS = Math.floor((BLE_CONNECT_TIMEOUT_MS - 5_000) / 2);
