import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { afterEach, describe, expect, it } from 'vitest';
import { WebSocket, WebSocketServer } from 'ws';

import { BleProxyLink, type ProxySocket } from '../src/ble/BleProxyLink.js';
import { connectBleProxy, serveBleProxy, type BleProxyService } from '../src/ble/webSocketProxy.js';
import { FakeGattRadio } from './support/fakeGattRadio.js';

const DEVICE = 'aa:bb:cc:dd:ee:ff';
const TOKEN = 'test-token-that-is-long-enough-to-be-accepted';
const HEARTBEAT_MS = 60;

const running: BleProxyService[] = [];
const sockets: WebSocket[] = [];
const teardown: (() => Promise<void>)[] = [];

afterEach(async () => {
  for (const socket of sockets.splice(0)) socket.terminate();
  for (const service of running.splice(0)) await service.close().catch(() => undefined);
  for (const stop of teardown.splice(0)) await stop().catch(() => undefined);
});

function goSilent(socket: WebSocket): void {
  (socket as unknown as { _socket: { pause(): void } })._socket.pause();
}

const eventually = async (predicate: () => boolean, budgetMs = 3_000): Promise<boolean> => {
  const deadline = Date.now() + budgetMs;
  while (Date.now() < deadline) {
    if (predicate()) return true;
    await new Promise(resolve => setTimeout(resolve, 10));
  }
  return predicate();
};

async function dialUntilAccepted(port: number, budgetMs = 3_000): Promise<ProxySocket | undefined> {
  const deadline = Date.now() + budgetMs;
  while (Date.now() < deadline) {
    const socket = await connectBleProxy({
      endpoint: `ws://127.0.0.1:${port}`,
      token: TOKEN,
      log: () => undefined,
    }).catch(() => undefined);
    if (socket !== undefined) return socket;
    await new Promise(resolve => setTimeout(resolve, 25));
  }
  return undefined;
}

describe('the BLE proxy server, when its client stops answering', () => {
  it('frees the radio for the next adapter instead of holding the slot forever', async () => {
    const radio = new FakeGattRadio([DEVICE]);
    const service = await serveBleProxy({
      radio,
      token: TOKEN,
      log: () => undefined,
      host: '127.0.0.1',
      port: 0,
      heartbeatIntervalMs: HEARTBEAT_MS,
    });
    running.push(service);

    const held = new WebSocket(`ws://127.0.0.1:${service.port}`, {
      headers: { Authorization: `Bearer ${TOKEN}` },
    });
    sockets.push(held);
    await new Promise<void>((resolve, reject) => {
      held.once('open', () => resolve());
      held.once('error', reject);
    });
    await expect(
      connectBleProxy({ endpoint: `ws://127.0.0.1:${service.port}`, token: TOKEN, log: () => undefined }),
    ).rejects.toThrow(/HTTP 409/);

    goSilent(held);
    const freed = await dialUntilAccepted(service.port);

    expect(freed).toBeDefined();
    const link = new BleProxyLink({ socket: freed!, log: () => undefined, requestTimeoutMs: 2_000 });
    await expect(link.open()).resolves.toMatchObject({ radioState: 'poweredOn' });
    await link.close();
  });
});

describe('the BLE proxy client, when the proxy stops answering', () => {
  it('fails the socket so the reconnecting radio can dial again', async () => {
    const http = createServer();
    const upgrades = new WebSocketServer({ noServer: true });
    http.on('upgrade', (request, socket, head) => {
      upgrades.handleUpgrade(request, socket, head, ws => {
        sockets.push(ws);
        goSilent(ws);
      });
    });
    await new Promise<void>(resolve => http.listen(0, '127.0.0.1', () => resolve()));
    teardown.push(async () => await new Promise<void>(resolve => http.close(() => resolve())));
    const port = (http.address() as AddressInfo).port;

    const socket = await connectBleProxy({
      endpoint: `ws://127.0.0.1:${port}`,
      token: TOKEN,
      log: () => undefined,
      heartbeatIntervalMs: HEARTBEAT_MS,
    });
    const reasons: string[] = [];
    socket.onClose(reason => reasons.push(reason));

    expect(await eventually(() => reasons.length > 0)).toBe(true);
  });
});
