import { afterEach, describe, expect, it } from 'vitest';

import { EsphomeProxyRadio } from '../src/ble/EsphomeProxyRadio.js';
import { EsphomeClient } from '../src/esphome/EsphomeClient.js';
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
  const log = ((level: string, message: string, fields?: Record<string, unknown>) =>
    lines.push({ level, message, ...(fields ? { fields } : {}) })) as never;
  const client = await EsphomeClient.open({ host: 'esp32.local', port: 6053, log, openSocket: async () => device.socket });
  open.push(client);
  const radio = new EsphomeProxyRadio({ client, log, connectTimeoutMs: 2_000, gattTimeoutMs: 2_000 });
  return { device, radio, lines };
}

const settled = () => new Promise(resolve => setTimeout(resolve, 20));
const linkDied = (lines: Line[]) =>
  lines.filter(l => l.level === 'warn' && /ESPHome connection ended/i.test(l.message));

describe('a dead ESPHome link is visible', () => {
  it('warns when the link dies with no peripheral session open', async () => {
    const r = await rig();
    await r.radio.startScanning();
    await settled();

    r.device.end('the device went away');
    await settled();

    expect(linkDied(r.lines)).not.toHaveLength(0);
  });

  it('names the reason, so the log says what killed it rather than that something did', async () => {
    const r = await rig();
    await r.radio.startScanning();
    await settled();

    r.device.end('the socket closed');
    await settled();

    expect(linkDied(r.lines)[0]?.fields?.['reason']).toBe('the socket closed');
  });

  it('still warns when the link dies with sessions open, and says how many were lost', async () => {
    const r = await rig();
    await r.radio.startScanning();
    await r.radio.connect(DEVICE);
    await settled();

    r.device.end('the device went away');
    await settled();

    expect(linkDied(r.lines)[0]?.fields?.['sessions']).toBe(1);
  });
});
