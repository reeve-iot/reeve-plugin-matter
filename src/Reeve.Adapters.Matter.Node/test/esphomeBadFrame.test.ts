import { afterEach, describe, expect, it } from 'vitest';

import { EsphomeProxyRadio } from '../src/ble/EsphomeProxyRadio.js';
import { EsphomeClient, type EsphomeSocket } from '../src/esphome/EsphomeClient.js';
import { MessageType } from '../src/esphome/messages.js';
import { FakeEsphomeDevice } from './support/fakeEsphomeDevice.js';

const TRUNCATED_ADVERTISEMENTS = Uint8Array.from([0x00, 0x03, 0x5d, 0xff, 0xff, 0xff]);

const DISCONNECT_THEN_PING = Uint8Array.from([
  0x00, 0x00, MessageType.DisconnectRequest, 0x00, 0x00, MessageType.PingRequest,
]);

const PING = Uint8Array.from([0x00, 0x00, MessageType.PingRequest]);

interface Line {
  level: string;
  message: string;
}

const open: EsphomeClient[] = [];
afterEach(async () => {
  for (const client of open.splice(0)) await client.close().catch(() => undefined);
});

function tapped(inner: EsphomeSocket): {
  socket: EsphomeSocket;
  deliver: (bytes: Uint8Array) => void;
  breakWrites: () => void;
} {
  const listeners: ((chunk: Uint8Array) => void)[] = [];
  let broken = false;
  return {
    socket: {
      write: bytes => {
        if (broken) throw new Error('write EPIPE');
        inner.write(bytes);
      },
      onData: listener => {
        listeners.push(listener);
        inner.onData(listener);
      },
      onClose: listener => inner.onClose(listener),
      end: () => inner.end(),
    },
    deliver: bytes => {
      for (const listener of [...listeners]) listener(bytes);
    },
    breakWrites: () => {
      broken = true;
    },
  };
}

async function rig() {
  const device = new FakeEsphomeDevice();
  const tap = tapped(device.socket);
  const lines: Line[] = [];
  const log = ((level: string, message: string) => lines.push({ level, message })) as never;
  const client = await EsphomeClient.open({
    host: 'esp32.local',
    port: 6053,
    log,
    openSocket: async () => tap.socket,
  });
  open.push(client);
  return { client, lines, log, deliver: tap.deliver, breakWrites: tap.breakWrites };
}

const throws = (): never => {
  throw new Error('the decoder ran off the end of the message');
};

describe('a frame a consumer cannot read', () => {
  it('does not escape the socket handler when a listener throws', async () => {
    const r = await rig();
    r.client.onFrame(throws);

    expect(() => r.deliver(TRUNCATED_ADVERTISEMENTS)).not.toThrow();
  });

  it('still reaches the other listeners, so one bad consumer cannot silence the rest', async () => {
    const r = await rig();
    const seen: number[] = [];
    r.client.onFrame(throws);
    r.client.onFrame(frame => seen.push(frame.type));

    r.deliver(TRUNCATED_ADVERTISEMENTS);

    expect(seen).toEqual([MessageType.BluetoothLERawAdvertisementsResponse]);
  });

  it('says so at a level production actually logs', async () => {
    const r = await rig();
    r.client.onFrame(throws);

    r.deliver(TRUNCATED_ADVERTISEMENTS);

    expect(r.lines.filter(line => line.level === 'warn' && /threw/.test(line.message))).not.toHaveLength(0);
  });

  it('contains a waiter whose own matcher throws, and the next waiter still matches', async () => {
    const r = await rig();
    const broken = r.client.expect(throws, { timeoutMs: 50, what: 'a matcher that throws' });
    const wanted = r.client.expect(
      frame => (frame.type === MessageType.BluetoothLERawAdvertisementsResponse ? 'matched' : undefined),
      { timeoutMs: 1_000, what: 'the raw advertisements' },
    );

    expect(() => r.deliver(TRUNCATED_ADVERTISEMENTS)).not.toThrow();

    await expect(wanted).resolves.toBe('matched');
    await expect(broken).rejects.toThrow(/was not answered/);
  });

  it('▶ survives the exact bytes that took the process down, through the radio that decodes them', async () => {
    const r = await rig();
    new EsphomeProxyRadio({ client: r.client, log: r.log, connectTimeoutMs: 2_000, gattTimeoutMs: 2_000 });

    expect(() => r.deliver(TRUNCATED_ADVERTISEMENTS)).not.toThrow();
    expect(r.client.closed, 'a bad frame is dropped, not treated as a dead link').toBe(false);
  });
});

describe('a well-formed frame the client cannot answer', () => {
  it('does not escape the socket handler, so the answer nobody can send cannot end the process', async () => {
    const r = await rig();

    expect(() => r.deliver(DISCONNECT_THEN_PING)).not.toThrow();

    expect(r.client.closed, 'the disconnect in front of it still ended the link').toBe(true);
  });

  it('still fails the link when the answer cannot go out at all, rather than dropping it and reading on', async () => {
    const r = await rig();
    r.breakWrites();

    expect(() => r.deliver(PING)).not.toThrow();

    expect(r.client.closed).toBe(true);
  });

  it('says so at a level production actually logs', async () => {
    const r = await rig();

    r.deliver(DISCONNECT_THEN_PING);

    const reported = r.lines.filter(line => line.level === 'warn' && /could not be handled/.test(line.message));
    expect(reported).not.toHaveLength(0);
  });
});
