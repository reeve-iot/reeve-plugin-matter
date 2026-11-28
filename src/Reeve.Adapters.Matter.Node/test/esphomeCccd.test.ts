import { afterEach, describe, expect, it } from 'vitest';
import { MatterBle } from '@matter/protocol';

import { EsphomeProxyRadio } from '../src/ble/EsphomeProxyRadio.js';
import { EsphomeClient } from '../src/esphome/EsphomeClient.js';
import { normalizeBleUuid } from '../src/ble/proxyProtocol.js';
import { FakeEsphomeDevice } from './support/fakeEsphomeDevice.js';

const DEVICE = 'aa:bb:cc:dd:ee:ff';
const C2 = normalizeBleUuid(MatterBle.C2_CHARACTERISTIC_UUID);
const SERVICE = MatterBle.SERVICE_UUID_SHORT;

const open: EsphomeClient[] = [];
afterEach(async () => {
  for (const client of open.splice(0)) await client.close().catch(() => undefined);
});

async function rig() {
  const device = new FakeEsphomeDevice({ addresses: [DEVICE] });
  const client = await EsphomeClient.open({
    host: 'esp32.local',
    port: 6053,
    log: (() => undefined) as never,
    openSocket: async () => device.socket,
  });
  open.push(client);
  const radio = new EsphomeProxyRadio({ client, log: (() => undefined) as never, connectTimeoutMs: 3_000, gattTimeoutMs: 3_000 });
  await radio.startScanning();
  await radio.connect(DEVICE);
  await radio.discover(DEVICE, SERVICE);
  return { device, radio };
}

describe('subscribing over an ESPHome proxy', () => {
  it('writes the client configuration descriptor, not only the notify request', async () => {
    const r = await rig();
    await r.radio.subscribe(DEVICE, SERVICE, C2);

    expect(r.device.calls.some(call => call.startsWith('notify handle='))).toBe(true);
    expect(r.device.calls.some(call => call.startsWith('writeDescriptor handle='))).toBe(true);
  });

  it('asks for indications on an indicate characteristic, because the wrong bit is answered with silence', async () => {
    const r = await rig();
    await r.radio.subscribe(DEVICE, SERVICE, C2);

    const written = r.device.calls.find(call => call.startsWith('writeDescriptor'));
    expect(written).toMatch(/value=2$/);
  });

  it('clears the descriptor on unsubscribe, so the peripheral stops sending', async () => {
    const r = await rig();
    await r.radio.subscribe(DEVICE, SERVICE, C2);
    await r.radio.unsubscribe(DEVICE, SERVICE, C2);

    const written = r.device.calls.filter(call => call.startsWith('writeDescriptor'));
    expect(written[written.length - 1]).toMatch(/value=0$/);
  });
});
