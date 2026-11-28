import { describe, expect, it } from 'vitest';

import { NobleScanning, type NobleAdvertisingPeripheral, type NobleLike } from '../src/ble/nobleScanning.js';
import type { NoblePeripheralLike } from '../src/ble/NobleProxyRadio.js';
import type { ProxyRadioState } from '../src/ble/proxyProtocol.js';

const MATTER_UUID = 'fff6';

class FakeNoble implements NobleLike {
  readonly scans: { uuids: string[]; duplicates: boolean }[] = [];
  stops = 0;
  cleared = 0;
  #state: ((state: string) => void) | undefined;
  #discover: ((peripheral: NobleAdvertisingPeripheral) => void) | undefined;

  on(event: 'stateChange' | 'discover', listener: never): unknown {
    if (event === 'stateChange') this.#state = listener as unknown as (state: string) => void;
    else this.#discover = listener as unknown as (peripheral: NobleAdvertisingPeripheral) => void;
    return this;
  }
  refuseScans = false;

  async startScanningAsync(uuids: string[], duplicates: boolean): Promise<void> {
    if (this.refuseScans) throw new Error('Command Disallowed');
    this.scans.push({ uuids, duplicates });
  }
  async stopScanningAsync(): Promise<void> {
    this.stops++;
  }
  removeAllListeners(): unknown {
    this.cleared++;
    return this;
  }

  becomes(state: string): void {
    this.#state?.(state);
  }
  sees(peripheral: Partial<NobleAdvertisingPeripheral> & { address: string }): void {
    this.#discover?.({
      state: 'disconnected',
      connectable: true,
      advertisement: {},
      connectAsync: async () => undefined,
      disconnectAsync: async () => undefined,
      discoverServicesAsync: async () => [],
      once: () => undefined,
      ...peripheral,
    } as NobleAdvertisingPeripheral);
  }
}

function advertisement(bytes = 8): { uuid: string; data: Buffer } {
  return { uuid: MATTER_UUID, data: Buffer.alloc(bytes, 7) };
}

interface Rig {
  readonly noble: FakeNoble;
  readonly scanning: NobleScanning;
  readonly seen: { address: string; bytes: number }[];
  readonly states: ProxyRadioState[];
  readonly lines: { level: string; message: string }[];
}

function rig(): Rig {
  const noble = new FakeNoble();
  const lines: Rig['lines'] = [];
  const states: ProxyRadioState[] = [];
  const scanning = new NobleScanning({
    noble,
    log: (level, message) => lines.push({ level, message }),
    onStateChange: state => states.push(state),
  });
  const seen: Rig['seen'] = [];
  scanning.setDiscoveryCallback((peripheral: NoblePeripheralLike, data) =>
    seen.push({ address: peripheral.address, bytes: data.length }),
  );
  return { noble, scanning, seen, states, lines };
}

describe('NobleScanning and the radio’s state', () => {
  it('does not scan before the radio is powered on, and says so', async () => {
    const r = rig();
    await r.scanning.startScanning();

    expect(r.noble.scans).toEqual([]);
    expect(r.lines.some(line => line.level === 'warn' && /not powered on/.test(line.message))).toBe(true);
  });

  it('picks the scan up by itself when the radio arrives', async () => {
    const r = rig();
    await r.scanning.startScanning();
    r.noble.becomes('poweredOn');
    await new Promise(resolve => setTimeout(resolve, 5));

    expect(r.noble.scans).toEqual([{ uuids: [MATTER_UUID], duplicates: true }]);
  });

  it('does not resume a scan nobody asked for', async () => {
    const r = rig();
    r.noble.becomes('poweredOn');
    await new Promise(resolve => setTimeout(resolve, 5));

    expect(r.noble.scans).toEqual([]);
  });

  it('reports the state it was given, and anything it does not know as unknown', () => {
    const r = rig();
    r.noble.becomes('poweredOn');
    r.noble.becomes('unauthorized');
    r.noble.becomes('something-new');

    expect(r.states).toEqual(['poweredOn', 'unauthorized', 'unknown']);
    expect(r.scanning.state).toBe('unknown');
  });

  it('warns for every state except a working one', () => {
    const r = rig();
    r.noble.becomes('poweredOn');
    r.noble.becomes('poweredOff');

    const levels = r.lines.filter(line => /radio is/.test(line.message)).map(line => line.level);
    expect(levels).toEqual(['info', 'warn']);
  });

  it('scans once however many times it is asked', async () => {
    const r = rig();
    r.noble.becomes('poweredOn');
    await r.scanning.startScanning();
    await r.scanning.startScanning();

    expect(r.noble.scans).toHaveLength(1);
  });

  it('does not claim to be scanning after the radio refused to start', async () => {
    const r = rig();
    r.noble.becomes('poweredOn');
    r.noble.refuseScans = true;

    await expect(r.scanning.startScanning()).rejects.toThrow(/Command Disallowed/);
    expect(r.lines.some(line => /refused to start scanning/.test(line.message))).toBe(true);

    r.noble.refuseScans = false;
    await r.scanning.resumeScanning();
    expect(r.noble.scans).toHaveLength(1);
  });

  it('retries a paused scan whose resume was refused, rather than giving up silently', async () => {
    const r = rig();
    r.noble.becomes('poweredOn');
    await r.scanning.startScanning();
    await r.scanning.pauseScanning();
    r.noble.refuseScans = true;

    await expect(r.scanning.resumeScanning()).rejects.toThrow();

    r.noble.refuseScans = false;
    await r.scanning.resumeScanning();
    expect(r.noble.scans).toHaveLength(2);
  });

  it('does not stop a scan that is not running', async () => {
    const r = rig();
    await r.scanning.stopScanning();
    expect(r.noble.stops).toBe(0);
  });
});

describe('NobleScanning and what counts as a device', () => {
  it('forwards a commissionable Matter advertisement', () => {
    const r = rig();
    r.noble.sees({ address: 'aa:bb', advertisement: { serviceData: [advertisement()] } });

    expect(r.seen).toEqual([{ address: 'aa:bb', bytes: 8 }]);
  });

  it('finds the Matter service data among others in the same advertisement', () => {
    const r = rig();
    r.noble.sees({
      address: 'aa:bb',
      advertisement: { serviceData: [{ uuid: '180a', data: Buffer.alloc(4) }, advertisement()] },
    });

    expect(r.seen).toHaveLength(1);
  });

  it('accepts the long spelling of the Matter service UUID, because some stacks report it', () => {
    const r = rig();
    r.noble.sees({
      address: 'aa:bb',
      advertisement: { serviceData: [{ uuid: '0000fff6-0000-1000-8000-00805f9b34fb', data: Buffer.alloc(8) }] },
    });

    expect(r.seen).toHaveLength(1);
  });

  it('ignores a peripheral that cannot be connected to', () => {
    const r = rig();
    r.noble.sees({ address: 'aa:bb', connectable: false, advertisement: { serviceData: [advertisement()] } });

    expect(r.seen).toEqual([]);
  });

  it('ignores a peripheral advertising no Matter service at all', () => {
    const r = rig();
    r.noble.sees({ address: 'aa:bb', advertisement: { serviceData: [{ uuid: '180a', data: Buffer.alloc(8) }] } });
    r.noble.sees({ address: 'cc:dd', advertisement: {} });

    expect(r.seen).toEqual([]);
  });

  it('refuses an advertisement that is not the eight bytes the specification defines', () => {
    const r = rig();
    r.noble.sees({ address: 'aa:bb', advertisement: { serviceData: [advertisement(6)] } });

    expect(r.seen).toEqual([]);
    expect(r.lines.some(line => /wrong payload length/.test(line.message))).toBe(true);
  });
});

describe('NobleScanning and which scan heard a peripheral', () => {
  it('counts a scan once however many times it is asked, and again after a pause', async () => {
    const r = rig();
    r.noble.becomes('poweredOn');
    expect(r.scanning.scanGeneration).toBe(0);

    await r.scanning.startScanning();
    await r.scanning.startScanning();
    expect(r.scanning.scanGeneration).toBe(1);

    await r.scanning.pauseScanning();
    await r.scanning.resumeScanning();
    expect(r.scanning.scanGeneration).toBe(2);
  });
});
