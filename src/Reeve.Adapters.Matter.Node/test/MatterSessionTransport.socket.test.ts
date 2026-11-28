import type { AddressInfo } from 'node:net';
import { WsWorkloadClientTransportFactory } from '@reeve-iot/workload-client';
import { afterEach, describe, expect, it } from 'vitest';
import { WebSocket, WebSocketServer } from 'ws';

import { MatterDataKind } from '../src/protocol/matterSessionFrames.js';
import { CapturingTransportFactory, MAX_BUFFERED_AMOUNT } from '../src/session/MatterSessionTransport.js';

const cleanups: (() => void)[] = [];
afterEach(() => {
  for (const cleanup of cleanups.splice(0)) cleanup();
});

async function pair() {
  const server = new WebSocketServer({ host: '127.0.0.1', port: 0 });
  await new Promise(resolve => server.once('listening', resolve));
  const accepted = new Promise<WebSocket>(resolve => server.once('connection', resolve));
  const { port } = server.address() as AddressInfo;
  const factory = new CapturingTransportFactory(new WsWorkloadClientTransportFactory(`ws://127.0.0.1:${port}`, () => 'token'));
  const transport = factory.create();
  const abort = new AbortController();
  await transport.connect(abort.signal);
  const peer = await accepted;
  factory.markEstablished();
  cleanups.push(() => {
    abort.abort();
    void transport.dispose();
    peer.terminate();
    server.close();
  });
  return { factory, transport: transport as unknown as { bufferedAmount: number }, peer };
}

const until = async (condition: () => boolean, what: string): Promise<void> => {
  for (let i = 0; i < 2000 && !condition(); i++) await new Promise(resolve => setTimeout(resolve, 5));
  if (!condition()) throw new Error(`timed out waiting for ${what}`);
};

describe('CapturingTransportFactory over a real WebSocket', () => {
  it('queues at most one report for an attribute while the gateway stalls, then delivers the latest after the real drain', async () => {
    const { factory, transport, peer } = await pair();
    const received: { dataKind: string; payload: { attributeId?: number; valueJson?: string } }[] = [];
    peer.on('message', data => received.push(JSON.parse(data.toString())));
    (peer as unknown as { _socket: { pause(): void; resume(): void } })._socket.pause();

    const filler = 'x'.repeat(256 * 1024);
    let events = 0;
    while (transport.bufferedAmount <= MAX_BUFFERED_AMOUNT) {
      void factory.sendData({ nodeId: 7n, endpointId: 1, clusterId: 59, eventId: 1, eventNumber: ++events, filler }, MatterDataKind.ClusterEvent);
      await new Promise(resolve => setTimeout(resolve, 1));
      expect(events).toBeLessThan(400);
    }

    for (let value = 0; value < 10_000; value++) {
      await factory.sendData({ nodeId: 7n, endpointId: 1, clusterId: 6, attributeId: 0, valueJson: String(value) }, MatterDataKind.ClusterSubscribeEvent);
    }
    expect(received.filter(m => m.payload.attributeId === 0)).toHaveLength(0);

    (peer as unknown as { _socket: { resume(): void } })._socket.resume();
    await until(() => received.some(m => m.payload.valueJson === '9999'), 'the latest report to arrive');
    await until(() => received.filter(m => m.dataKind === MatterDataKind.ClusterEvent).length === events, 'every event to arrive');

    expect(received.filter(m => m.payload.attributeId === 0).map(m => m.payload.valueJson)).toEqual(['9999']);
  }, 30_000);
});
