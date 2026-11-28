import { afterEach, describe, expect, it } from 'vitest';

import { EsphomeClient } from '../src/esphome/EsphomeClient.js';
import { BluetoothProxyFeature, describeBluetoothProxyFeatures } from '../src/esphome/messages.js';
import { FakeEsphomeDevice, type FakeEsphomeDeviceOptions } from './support/fakeEsphomeDevice.js';

interface Line {
  level: string;
  message: string;
  fields?: Record<string, unknown>;
}

const open: EsphomeClient[] = [];
afterEach(async () => {
  for (const client of open.splice(0)) await client.close().catch(() => undefined);
});

async function connect(options: FakeEsphomeDeviceOptions = {}) {
  const device = new FakeEsphomeDevice(options);
  const lines: Line[] = [];
  const log = ((level: string, message: string, fields?: Record<string, unknown>) =>
    lines.push({ level, message, ...(fields ? { fields } : {}) })) as never;
  const client = await EsphomeClient.open({
    host: 'esp32.local',
    port: 6053,
    log,
    deviceInfoTimeoutMs: 100,
    openSocket: async () => device.socket,
  });
  open.push(client);
  return { device, client, lines };
}

describe('the feature flags, against the enum they come from', () => {
  it('places every flag where bluetooth_proxy.h places it', () => {
    expect(BluetoothProxyFeature.PassiveScan).toBe(1 << 0);
    expect(BluetoothProxyFeature.ActiveConnections).toBe(1 << 1);
    expect(BluetoothProxyFeature.RemoteCaching).toBe(1 << 2);
    expect(BluetoothProxyFeature.Pairing).toBe(1 << 3);
    expect(BluetoothProxyFeature.CacheClearing).toBe(1 << 4);
    expect(BluetoothProxyFeature.RawAdvertisements).toBe(1 << 5);
    expect(BluetoothProxyFeature.StateAndMode).toBe(1 << 6);
    expect(BluetoothProxyFeature.ConnectionParamsSetting).toBe(1 << 7);
  });

  it('names the six flags an active proxy on the board firmware reports', () => {
    expect(describeBluetoothProxyFeatures(63)).toEqual([
      'PASSIVE_SCAN',
      'ACTIVE_CONNECTIONS',
      'REMOTE_CACHING',
      'PAIRING',
      'CACHE_CLEARING',
      'RAW_ADVERTISEMENTS',
    ]);
  });

  it('names nothing for a board with no bluetooth_proxy component at all', () => {
    expect(describeBluetoothProxyFeatures(0)).toEqual([]);
  });

  it('reports an unknown high bit rather than dropping it', () => {
    expect(describeBluetoothProxyFeatures(1 << 9)).toEqual(['bit9']);
  });
});

describe('the probe on connect', () => {
  it('asks the device what it can do', async () => {
    const { device } = await connect();
    expect(device.calls).toContain('deviceInfo');
  });

  it('logs the capability at info, with the flags named rather than as a number', async () => {
    const { lines } = await connect({ bluetoothProxyFeatureFlags: 63 });

    const line = lines.find(l => l.level === 'info' && /bluetooth proxy/i.test(l.message));
    expect(line).toBeDefined();
    expect(line?.fields?.['features']).toContain('ACTIVE_CONNECTIONS');
    expect(line?.fields?.['bluetoothProxyFeatureFlags']).toBe(63);
  });

  it('warns that a PASSIVE proxy can never commission, rather than reporting it as a radio', async () => {
    const { lines } = await connect({ bluetoothProxyFeatureFlags: BluetoothProxyFeature.PassiveScan });

    const warned = lines.filter(l => l.level === 'warn' && /active/i.test(l.message));
    expect(warned).toHaveLength(1);
  });

  it('warns when the board runs no bluetooth_proxy at all', async () => {
    const { lines } = await connect({ bluetoothProxyFeatureFlags: 0 });
    expect(lines.filter(l => l.level === 'warn' && /active/i.test(l.message))).toHaveLength(1);
  });

  it('says nothing alarming about a proxy that can connect', async () => {
    const { lines } = await connect({ bluetoothProxyFeatureFlags: 63 });
    expect(lines.filter(l => l.level === 'warn')).toHaveLength(0);
  });

  it('still opens when the device never answers the probe', async () => {
    const { client, lines } = await connect({ silentOnDeviceInfo: true });

    expect(client.closed).toBe(false);
    expect(lines.filter(l => l.level === 'warn' && /capabilit/i.test(l.message))).toHaveLength(1);
  });
});

describe('the firmware version, rated on connect', () => {
  it('warns that an old board is expected to fail Matter commissioning, naming both versions', async () => {
    const { lines } = await connect({ esphomeVersion: 'esp32-ble-proxy (esphome v2024.7.3)' });

    const warned = lines.find(l => l.level === 'warn' && l.message.includes('predates Matter BLE commissioning'));
    expect(warned).toBeDefined();
    expect(warned?.fields?.version).toBe('2024.7.3');
    expect(warned?.fields?.minimum).toBe('2026.6.0');
  });

  it('says so when the version cannot be read, rather than treating unknown as current', async () => {
    const { lines } = await connect({ esphomeVersion: 'a board that says nothing useful' });

    expect(lines.some(l => l.level === 'warn' && l.message.includes('could not read the ESPHome version'))).toBe(true);
  });
});
