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
const find = (lines: Line[], re: RegExp) => lines.filter(l => re.test(l.message));

describe('a scan says that it started and what it heard', () => {
  it('says the subscription went out, so silence afterwards is the radio and not the log', async () => {
    const r = await rig();
    await r.radio.startScanning();
    await settled();

    expect(find(r.lines, /scan/i).filter(l => l.level === 'info')).not.toHaveLength(0);
  });

  it('counts nothing when the board sends nothing, and says so on stop', async () => {
    const r = await rig();
    await r.radio.startScanning();
    await settled();
    await r.radio.stopScanning();
    await settled();

    const summary = find(r.lines, /scan stopped/i)[0];
    expect(summary).toBeDefined();
    expect(summary?.fields?.['advertisements']).toBe(0);
    expect(summary?.fields?.['matterAdvertisements']).toBe(0);
  });

  it('counts an advertisement the board sends that is NOT a Matter one', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE, { serviceData: Uint8Array.from([1, 2, 3]) });
    await settled();
    await r.radio.stopScanning();
    await settled();

    const summary = find(r.lines, /scan stopped/i)[0];
    expect(summary?.fields?.['advertisements']).toBe(1);
    expect(summary?.fields?.['matterAdvertisements']).toBe(0);
  });

  it('counts a Matter advertisement separately, so a lost one is OUR fault and reads that way', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE, { discriminator: 3840 });
    await settled();
    await r.radio.stopScanning();
    await settled();

    const summary = find(r.lines, /scan stopped/i)[0];
    expect(summary?.fields?.['advertisements']).toBe(1);
    expect(summary?.fields?.['matterAdvertisements']).toBe(1);
  });

  it('says the board is talking on the FIRST advertisement, not only after the scan ends', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE, { discriminator: 3840 });
    await settled();

    expect(find(r.lines, /first BLE advertisement/i)).toHaveLength(1);
  });

  it('says it once, not once per advertisement', async () => {
    const r = await rig();
    await r.radio.startScanning();
    for (let i = 0; i < 4; i++) r.device.advertise(DEVICE, { discriminator: 3840 });
    await settled();

    expect(find(r.lines, /first BLE advertisement/i)).toHaveLength(1);
  });

  it('starts each scan from zero, so a second attempt does not inherit the first one is counts', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE, { discriminator: 3840 });
    await settled();
    await r.radio.stopScanning();
    await settled();

    await r.radio.startScanning();
    await settled();
    await r.radio.stopScanning();
    await settled();

    const summaries = find(r.lines, /scan stopped/i);
    expect(summaries).toHaveLength(2);
    expect(summaries[1]?.fields?.['advertisements']).toBe(0);
  });
});

describe('the counts survive the link dying', () => {
  it('still reports what it heard when the board went away mid-scan', async () => {
    const r = await rig();
    await r.radio.startScanning();
    r.device.advertise(DEVICE, { discriminator: 3840 });
    await settled();

    r.device.end('the board went away');
    await settled();
    await r.radio.stopScanning();
    await settled();

    const summary = find(r.lines, /scan stopped/i)[0];
    expect(summary, 'a closed client must not swallow the summary').toBeDefined();
    expect(summary?.fields?.['matterAdvertisements']).toBe(1);
  });
});
