import { createServer, type AddressInfo, type Server, type Socket } from 'node:net';
import { afterEach, describe, expect, it } from 'vitest';

import { EsphomeClient, type EsphomeSocket } from '../src/esphome/EsphomeClient.js';
import { FakeEsphomeDevice } from './support/fakeEsphomeDevice.js';

const ATTEMPTS = 6;
const HANDSHAKE_MS = 150;

const quiet = (() => undefined) as never;

async function silentBoard() {
  const held = new Set<Socket>();
  const server: Server = createServer(socket => {
    held.add(socket);
    socket.on('close', () => held.delete(socket));
    socket.resume();
  });
  await new Promise<void>(resolve => server.listen(0, '127.0.0.1', resolve));
  return {
    port: (server.address() as AddressInfo).port,
    open: () => held.size,
    async stop(): Promise<void> {
      for (const socket of held) socket.destroy();
      await new Promise<void>(resolve => server.close(() => resolve()));
    },
  };
}

function watched(inner: EsphomeSocket): EsphomeSocket & { ended: boolean } {
  const wrapper = {
    ended: false,
    write: (bytes: Uint8Array) => inner.write(bytes),
    onData: (listener: (chunk: Uint8Array) => void) => inner.onData(listener),
    onClose: (listener: (reason: string) => void) => inner.onClose(listener),
    end: () => {
      wrapper.ended = true;
      inner.end();
    },
  };
  return wrapper;
}

const boards: { stop: () => Promise<void> }[] = [];
afterEach(async () => {
  for (const board of boards.splice(0)) await board.stop();
});

describe('a failed ESPHome connect leaves nothing open on the board', () => {
  it('holds no socket after each of six handshakes the board never answers', async () => {
    const board = await silentBoard();
    boards.push(board);

    for (let attempt = 1; attempt <= ATTEMPTS; attempt++) {
      await expect(
        EsphomeClient.open({
          host: '127.0.0.1',
          port: board.port,
          log: quiet,
          handshakeTimeoutMs: HANDSHAKE_MS,
        }),
      ).rejects.toThrow(/hello|handshake/i);

      await expect.poll(() => board.open(), { timeout: 2_000 }).toBe(0);
    }
  });

  it('closes the socket when the board rejects the api password', async () => {
    const device = new FakeEsphomeDevice({ apiVersionMinor: 13, password: 'the right one' });
    const socket = watched(device.socket);

    await expect(
      EsphomeClient.open({
        host: 'esp32.local',
        port: 6053,
        log: quiet,
        password: 'the wrong one',
        handshakeTimeoutMs: HANDSHAKE_MS,
        openSocket: async () => socket,
      }),
    ).rejects.toThrow(/rejected the api password/i);

    expect(socket.ended).toBe(true);
  });

  it('asks to disconnect before dropping the socket, so the board frees the slot at once', async () => {
    const device = new FakeEsphomeDevice({ apiVersionMinor: 13, password: 'the right one' });

    await expect(
      EsphomeClient.open({
        host: 'esp32.local',
        port: 6053,
        log: quiet,
        password: 'the wrong one',
        handshakeTimeoutMs: HANDSHAKE_MS,
        openSocket: async () => device.socket,
      }),
    ).rejects.toThrow();

    expect(device.calls).toContain('disconnect');
  });
});
