import { afterEach, describe, expect, it } from 'vitest';

import { EsphomeClient, EsphomeError } from '../src/esphome/EsphomeClient.js';
import { MessageType } from '../src/esphome/messages.js';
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

function harness(device: FakeEsphomeDeviceOptions = {}, clientPassword?: string) {
  const fake = new FakeEsphomeDevice(device);
  const lines: Line[] = [];
  const sent: number[] = [];
  fake.onSent(type => sent.push(type));
  const log = ((level: string, message: string, fields?: Record<string, unknown>) =>
    lines.push({ level, message, ...(fields ? { fields } : {}) })) as never;
  const connect = async () => {
    const client = await EsphomeClient.open({
      host: 'esp32.local',
      port: 6053,
      log,
      deviceInfoTimeoutMs: 100,
      authenticationTimeoutMs: 100,
      openSocket: async () => fake.socket,
      ...(clientPassword === undefined ? {} : { password: clientPassword }),
    });
    open.push(client);
    return client;
  };
  return { device: fake, lines, sent, connect };
}

describe('a board running ESPHome 2026.1.0 or newer', () => {
  it('opens without waiting for an answer that firmware never sends', async () => {
    const h = harness({ apiVersionMinor: 15, esphomeVersion: '2026.8.2' });

    const client = await h.connect();

    expect(client.closed).toBe(false);
    expect(h.lines.find(line => line.message === 'connected to an ESPHome device')?.fields).toMatchObject({
      apiVersion: '1.15',
      esphome: '2026.8.2',
    });
  });

  it('does not put the deprecated authentication message on the wire at all', async () => {
    const h = harness({ apiVersionMinor: 15 });

    await h.connect();

    expect(h.sent).toContain(MessageType.HelloRequest);
    expect(h.sent).not.toContain(MessageType.ConnectRequest);
    expect(h.device.calls).not.toContain('connect');
  });

  it('reaches a link the board serves bluetooth_proxy requests on', async () => {
    const h = harness({ apiVersionMinor: 15 });
    const client = await h.connect();

    const answered = client.expect(
      frame => (frame.type === MessageType.BluetoothConnectionsFreeResponse ? frame : undefined),
      { timeoutMs: 500, what: 'the free-connection count' },
    );
    client.send(MessageType.SubscribeBluetoothConnectionsFreeRequest, new Uint8Array());

    expect((await answered).type).toBe(MessageType.BluetoothConnectionsFreeResponse);
    expect(h.device.calls).not.toContain('unauthenticatedAccess');
    expect(client.closed).toBe(false);
  });
});

describe('a board older than 2026.1.0, which still has the step', () => {
  it('still authenticates, because that firmware refuses bluetooth_proxy requests until it has', async () => {
    const h = harness({ apiVersionMinor: 10, esphomeVersion: '2024.7.3' });

    await h.connect();

    expect(h.sent).toContain(MessageType.ConnectRequest);
    expect(h.device.calls).toContain('connect');
  });

  it('still fails a wrong password, which is the one answer that is still fatal', async () => {
    const h = harness({ apiVersionMinor: 10, password: 'the-right-one' }, 'a-different-one');

    await expect(h.connect()).rejects.toThrow(EsphomeError);
  });

  it('carries on when that firmware does not answer, rather than losing the radio to a timeout', async () => {
    const h = harness({ apiVersionMinor: 10, silentOnConnect: true });

    const client = await h.connect();

    expect(client.closed).toBe(false);
    expect(h.lines.filter(line => line.level === 'warn').map(line => line.message)).toContain(
      'an ESPHome device did not answer the deprecated authentication — carrying on without it',
    );
  });
});
