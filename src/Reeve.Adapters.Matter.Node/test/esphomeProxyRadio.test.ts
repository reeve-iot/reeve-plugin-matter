import { afterEach, describe, expect, it } from 'vitest';
import { Millis, ServerAddress } from '@matter/general';
import { BleScanner } from '@matter/protocol';

import { EsphomeProxyRadio, matterServiceData } from '../src/ble/EsphomeProxyRadio.js';
import { RadioDisconnectedError } from '../src/ble/ProxyRadio.js';
import { ReeveBleProxy } from '../src/ble/ReeveBleProxy.js';
import { EsphomeClient } from '../src/esphome/EsphomeClient.js';
import { ScannerState } from '../src/esphome/messages.js';
import { FakeEsphomeDevice, type FakeEsphomeDeviceOptions } from './support/fakeEsphomeDevice.js';

const DEVICE = 'aa:bb:cc:dd:ee:ff';
const KEY = Uint8Array.from(Buffer.alloc(32, 0x2b));

const open: EsphomeClient[] = [];
afterEach(async () => {
  for (const client of open.splice(0)) await client.close().catch(() => undefined);
});

interface Line {
  level: string;
  message: string;
  fields?: Record<string, unknown>;
}

async function rig(options: FakeEsphomeDeviceOptions = {}) {
  const device = new FakeEsphomeDevice({ addresses: [DEVICE], encryptionKey: KEY, ...options });
  const lines: Line[] = [];
  const log = ((level: string, message: string, fields?: Record<string, unknown>) =>
    lines.push({ level, message, ...(fields ? { fields } : {}) })) as never;
  const client = await EsphomeClient.open({
    host: 'esp32.local',
    port: 6053,
    encryptionKey: options.encryptionKey === undefined && 'encryptionKey' in options ? undefined : KEY,
    log,
    openSocket: async () => device.socket,
  });
  open.push(client);
  const radio = new EsphomeProxyRadio({ client, log, connectTimeoutMs: 3_000, gattTimeoutMs: 3_000 });
  return { device, client, radio, lines };
}

const bleAddress = (peripheral: string): ServerAddress =>
  ({ type: 'ble', peripheralAddress: peripheral }) as ServerAddress;

const settled = () => new Promise(resolve => setTimeout(resolve, 20));

describe('advertisements, which arrive raw', () => {
  it('finds the Matter service data inside an AD list', () => {
    const payload = Uint8Array.from([0, 1, 2, 3, 4, 5, 6, 7]);
    const advertisement = Uint8Array.from([0x02, 0x01, 0x06, 0x0b, 0x16, 0xf6, 0xff, ...payload]);

    expect(matterServiceData(advertisement)).toEqual(payload);
  });

  it('refuses service data that is not eight bytes, rather than handing matter.js noise', () => {
    const advertisement = Uint8Array.from([0x06, 0x16, 0xf6, 0xff, 1, 2, 3]);
    expect(matterServiceData(advertisement)).toBeUndefined();
  });

  it('ignores the zero padding the firmware sends after the real structures', () => {
    const advertisement = Uint8Array.from([0x02, 0x01, 0x06, 0x00, 0x00, 0x00, 0x00]);
    expect(matterServiceData(advertisement)).toBeUndefined();
  });

  it('does not read manufacturer data as service data, however much it looks like it', () => {
    const advertisement = Uint8Array.from([0x0b, 0xff, 0xf6, 0xff, 0, 1, 2, 3, 4, 5, 6, 7]);

    expect(matterServiceData(advertisement)).toBeUndefined();
  });

  it('does not read 128-bit service data as the 16-bit kind', () => {
    const advertisement = Uint8Array.from([0x0b, 0x21, 0xf6, 0xff, 0, 1, 2, 3, 4, 5, 6, 7]);

    expect(matterServiceData(advertisement)).toBeUndefined();
  });

  it('walks past a structure that is not service data', () => {
    const payload = Uint8Array.from([0, 9, 9, 9, 9, 9, 9, 0]);
    const advertisement = Uint8Array.from([
      0x04, 0x09, 0x61, 0x62, 0x63,
      0x0b, 0x16, 0xf6, 0xff, ...payload,
    ]);

    expect(matterServiceData(advertisement)).toEqual(payload);
  });
});

describe('an ESPHome radio', () => {
  it('reports the scanner state, which is the diagnostic noble cannot give', async () => {
    const r = await rig();
    const states: string[] = [];
    r.radio.onStateChange(state => states.push(state));

    r.device.announceScannerState(ScannerState.Running);
    r.device.announceScannerState(ScannerState.Failed);
    await settled();

    expect(states).toEqual(['poweredOn', 'unsupported']);
    expect(r.radio.state).toBe('unsupported');
  });

  it('puts the board’s connection budget in the log, because a full one refuses for its own reasons', async () => {
    const r = await rig();
    await r.radio.startScanning();
    await settled();

    const budget = r.lines.find(line => line.message === 'the ESPHome proxy reported its connection budget');
    expect(budget?.fields).toEqual({ free: 3, limit: 3 });
    expect(budget?.level).toBe('info');
  });

  it('carries the address type from the advertisement into the connect', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE, { addressType: 1 });
    await settled();

    await r.radio.connect(DEVICE);

    expect(r.device.calls).toContain(`connect ${DEVICE} type=5 addressType=1`);
  });

  it('asks for the V3 connect type, because the firmware removed V1', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE);
    await settled();
    await r.radio.connect(DEVICE);

    expect(r.device.calls.some(call => call.includes('type=5'))).toBe(true);
  });

  it('finds the Matter service even though the firmware sends it as a short UUID', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE);
    await settled();
    await r.radio.connect(DEVICE);

    const characteristics = await r.radio.discover(DEVICE, 'fff6');

    expect(characteristics).toHaveLength(2);
  });

  it('refuses an operation on a peripheral it is not holding, as a disconnect', async () => {
    const r = await rig();
    const failure = await r.radio
      .read(DEVICE, 'fff6', '18ee2ef5-263d-4559-959f-4f9c429f9d11')
      .then(() => undefined)
      .catch((error: unknown) => error);

    expect(failure).toBeInstanceOf(RadioDisconnectedError);
    expect(String(failure)).toMatch(/is not connected/);
  });

  it('turns a GATT error from the firmware into a disconnect rather than a deadline', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE);
    await settled();
    await r.radio.connect(DEVICE);
    await r.radio.discover(DEVICE, 'fff6');
    const failure = await r.radio
      .write(DEVICE, 'fff6', '18ee2ef5-263d-4559-959f-4f9c429f9d12', Uint8Array.from([1]), true)
      .then(() => undefined)
      .catch((error: unknown) => error);

    expect(failure).toBeInstanceOf(RadioDisconnectedError);
    expect(String(failure)).toMatch(/ESP-IDF error 133/);
  });

  it('reports every held peripheral as gone when the ESP32 does', async () => {
    const r = await rig();
    const gone: string[] = [];
    r.radio.onDisconnected(peripheral => gone.push(peripheral));
    await r.radio.startScanning();
    r.device.advertise(DEVICE);
    await settled();
    await r.radio.connect(DEVICE);

    r.device.end('the ESP32 rebooted');
    await settled();

    expect(gone).toEqual([DEVICE]);
    const died = r.lines.find(line => line.level === 'warn' && /ESPHome connection ended/.test(line.message));
    expect(died?.fields?.['sessions']).toBe(1);
  });

  it('keeps the advertisement subscription while it holds a connection, because dropping it frees the link', async () => {
    const r = await rig();
    const gone: string[] = [];
    r.radio.onDisconnected(peripheral => gone.push(peripheral));
    await r.radio.startScanning();
    r.device.advertise(DEVICE);
    await settled();
    await r.radio.connect(DEVICE);

    await r.radio.stopScanning();
    await settled();

    expect(gone).toEqual([]);
    expect(r.device.calls).not.toContain('unsubscribeAdvertisements');
  });

  it('sends the unsubscribe it held back once the last connection is gone', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE);
    await settled();
    await r.radio.connect(DEVICE);
    await r.radio.stopScanning();
    await settled();

    await r.radio.disconnect(DEVICE);
    await settled();

    expect(r.device.calls).toContain('unsubscribeAdvertisements');
  });

  it('unsubscribes at once when it holds nothing, so an idle scan does not stay subscribed forever', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE);
    await settled();

    await r.radio.stopScanning();
    await settled();

    expect(r.device.calls).toContain('unsubscribeAdvertisements');
  });

  it('does not let a held-back unsubscribe stop the scan that came after it', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE);
    await settled();
    await r.radio.connect(DEVICE);
    await r.radio.stopScanning();
    await settled();

    await r.radio.startScanning();
    await r.radio.disconnect(DEVICE);
    await settled();

    expect(r.device.calls).not.toContain('unsubscribeAdvertisements');
  });
});

describe('the whole stack, with an ESP32 where the dongle was', () => {
  it('discovers a commissionable device and carries a Matter message to it and back', async () => {
    const r = await rig();
    const proxy = new ReeveBleProxy({ radio: r.radio, log: (() => undefined) as never, handshakeTimeoutMs: 5_000, retryDelayMs: 0 });
    const inbound: Uint8Array[] = [];
    proxy.centralInterface.onData((_socket, data) => inbound.push(data as Uint8Array));

    const scanning = (proxy.scanner as BleScanner).findCommissionableDevices({ longDiscriminator: 3840 }, Millis(3_000));
    await settled();
    r.device.advertise(DEVICE);
    const devices = await scanning;

    expect(devices).toHaveLength(1);
    expect(devices[0]).toMatchObject({ D: 3840, deviceIdentifier: DEVICE });

    const channel = await proxy.centralInterface.openChannel(bleAddress(DEVICE));
    const outbound = new Uint8Array(500);
    for (let index = 0; index < outbound.length; index++) outbound[index] = (index * 7) % 256;
    await channel.send(outbound);

    expect(r.device.radio.matterMessagesAt(DEVICE)).toEqual([outbound]);

    await r.device.radio.sendFromPeripheral(DEVICE, new Uint8Array([9, 8, 7]));
    await settled();
    expect(inbound).toEqual([new Uint8Array([9, 8, 7])]);
  });

  it('carries a Matter message after the scanner stops, which is what matter.js does mid-commissioning', async () => {
    const r = await rig();
    const proxy = new ReeveBleProxy({ radio: r.radio, log: (() => undefined) as never, handshakeTimeoutMs: 5_000, retryDelayMs: 0 });
    proxy.centralInterface.onData(() => undefined);
    const scanning = (proxy.scanner as BleScanner).findCommissionableDevices({ longDiscriminator: 3840 }, Millis(3_000));
    await settled();
    r.device.advertise(DEVICE);
    await scanning;
    const channel = await proxy.centralInterface.openChannel(bleAddress(DEVICE));

    await (proxy.scanner as BleScanner).close();
    await settled();
    const outbound = Uint8Array.from([1, 2, 3, 4]);
    await channel.send(outbound);

    expect(r.device.radio.matterMessagesAt(DEVICE)).toEqual([outbound]);
  });

  it('writes the handshake before enabling notifications, and the ESP32 relays that order unchanged', async () => {
    const r = await rig();
    const proxy = new ReeveBleProxy({ radio: r.radio, log: (() => undefined) as never, handshakeTimeoutMs: 5_000, retryDelayMs: 0 });
    proxy.centralInterface.onData(() => undefined);
    const scanning = (proxy.scanner as BleScanner).findCommissionableDevices({ longDiscriminator: 3840 }, Millis(3_000));
    await settled();
    r.device.advertise(DEVICE);
    await scanning;
    await proxy.centralInterface.openChannel(bleAddress(DEVICE));

    const notify = r.device.calls.findIndex(call => call.startsWith('notify handle=42 enable=true'));
    const write = r.device.calls.findIndex(call => call.startsWith('write handle=41'));
    expect(write).toBeGreaterThanOrEqual(0);
    expect(notify).toBeGreaterThan(write);
  });

  it('retries a connect the firmware refused, because a first attempt failing is ordinary', async () => {
    const r = await rig({ failConnects: 1 });
    const proxy = new ReeveBleProxy({ radio: r.radio, log: (() => undefined) as never, handshakeTimeoutMs: 5_000, retryDelayMs: 0 });
    proxy.centralInterface.onData(() => undefined);
    const scanning = (proxy.scanner as BleScanner).findCommissionableDevices({ longDiscriminator: 3840 }, Millis(3_000));
    await settled();
    r.device.advertise(DEVICE);
    await scanning;

    await expect(proxy.centralInterface.openChannel(bleAddress(DEVICE))).resolves.toBeDefined();
    expect(r.device.calls.filter(call => call.startsWith(`connect ${DEVICE}`))).toHaveLength(2);
  });
});

describe('a device whose API is not encrypted', () => {
  it('works, and the connection log says the link is unauthenticated', async () => {
    const device = new FakeEsphomeDevice({ addresses: [DEVICE] });
    const lines: Line[] = [];
    const client = await EsphomeClient.open({
      host: 'esp32.local',
      port: 6053,
      log: ((level: string, message: string, fields?: Record<string, unknown>) =>
        lines.push({ level, message, ...(fields ? { fields } : {}) })) as never,
      openSocket: async () => device.socket,
    });
    open.push(client);

    expect(client.deviceName).toBe('');
    const connected = lines.find(line => line.message === 'connected to an ESPHome device');
    expect(connected?.fields?.encryption).toMatch(/NONE/);
    expect(connected?.fields?.device).toBe('esphome-proxy');
  });
});
