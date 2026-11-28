import { afterEach, describe, expect, it } from 'vitest';

import { EsphomeProxyRadio } from '../src/ble/EsphomeProxyRadio.js';
import { EsphomeClient } from '../src/esphome/EsphomeClient.js';
import { MessageType } from '../src/esphome/messages.js';
import { ProtoReader } from '../src/esphome/protobuf.js';
import { FakeEsphomeDevice } from './support/fakeEsphomeDevice.js';

const DEVICE = 'aa:bb:cc:dd:ee:ff';
interface Line { level: string; message: string; fields?: Record<string, unknown> }

const open: EsphomeClient[] = [];
afterEach(async () => {
  for (const client of open.splice(0)) await client.close().catch(() => undefined);
});

async function rig() {
  const device = new FakeEsphomeDevice({ addresses: [DEVICE] });
  const lines: Line[] = [];
  const sent: { type: number; payload: Uint8Array }[] = [];
  device.onSent((type, payload) => sent.push({ type, payload }));
  const log = ((level: string, message: string, fields?: Record<string, unknown>) =>
    lines.push({ level, message, ...(fields ? { fields } : {}) })) as never;
  const client = await EsphomeClient.open({ host: 'esp32.local', port: 6053, log, openSocket: async () => device.socket });
  open.push(client);
  const radio = new EsphomeProxyRadio({ client, log, connectTimeoutMs: 2_000, gattTimeoutMs: 2_000 });
  return { device, radio, lines, sent };
}

const settled = () => new Promise(resolve => setTimeout(resolve, 20));

function flagsOf(payload: Uint8Array): number {
  const reader = new ProtoReader(payload);
  for (let field = reader.next(); field !== undefined; field = reader.next()) {
    if (field.field === 1 && field.wire === 0) return Number(reader.varint());
    reader.skip(field.wire);
  }
  return 0;
}

describe('subscribing for BLE advertisements', () => {
  it('sets the raw-advertisement bit on the wire, which is bit 0 and not bit 5', async () => {
    const r = await rig();
    await r.radio.startScanning();
    await settled();

    const subscribe = r.sent.filter(f => f.type === MessageType.SubscribeBluetoothLEAdvertisementsRequest);
    expect(subscribe, 'startScanning must send exactly one subscription').toHaveLength(1);
    expect(flagsOf(subscribe[0]!.payload) & 0x01).not.toBe(0);
  });

  it('receives Matter advertisements from a board that gates them on that bit', async () => {
    const r = await rig();
    const seen: string[] = [];
    r.radio.onDiscovered(peripheral => seen.push(peripheral));
    await r.radio.startScanning();
    await settled();
    r.device.advertise(DEVICE, { discriminator: 3840 });
    await settled();

    expect(seen).toEqual([DEVICE]);
  });

  it('warns when the board sends parsed advertisements, because Matter cannot read them', async () => {
    const r = await rig();
    await r.radio.startScanning();
    await settled();
    r.device.forceParsedAdvertisements();
    r.device.advertise(DEVICE, { discriminator: 3840 });
    await settled();

    const warning = r.lines.filter(l => l.level === 'warn' && /parsed BLE advertisements/i.test(l.message));
    expect(warning, 'a parsed advertisement must be reported, not dropped').toHaveLength(1);
  });
});
