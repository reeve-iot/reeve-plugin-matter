import { SessionProtocol, WorkloadSessionClient, type WorkloadClientTransport } from '@reeve-iot/workload-client';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { MatterDataKind } from '../src/protocol/matterSessionFrames.js';
import { CapturingTransportFactory } from '../src/session/MatterSessionTransport.js';
import { MAX_BUFFERED_AMOUNT } from '../src/session/MatterSessionTransport.js';

class FlowControlledSocket implements WorkloadClientTransport {
  readonly sent: string[] = [];
  failSend = false;
  bufferedAmount = 0;
  private readonly pending: { end: number; settle: (error?: Error) => void }[] = [];
  private flushedTotal = 0;
  private queuedTotal = 0;
  private readonly drainListeners = new Set<() => void>();

  connect(): Promise<void> {
    return Promise.resolve();
  }
  send(utf8Frame: Uint8Array): Promise<void> {
    if (this.failSend) return Promise.reject(new Error('transport not open'));
    this.sent.push(Buffer.from(utf8Frame).toString('utf-8'));
    this.bufferedAmount += utf8Frame.length;
    this.queuedTotal += utf8Frame.length;
    return new Promise((resolve, reject) => {
      this.pending.push({ end: this.queuedTotal, settle: error => (error ? reject(error) : resolve()) });
    });
  }
  preload(bytes: number): void {
    this.bufferedAmount += bytes;
    this.queuedTotal += bytes;
  }
  flush(bytes = this.bufferedAmount): void {
    const taken = Math.min(bytes, this.bufferedAmount);
    this.bufferedAmount -= taken;
    this.flushedTotal += taken;
    while (this.pending.length > 0 && this.pending[0]!.end <= this.flushedTotal) this.pending.shift()!.settle();
    if (taken > 0 && this.bufferedAmount === 0) for (const listener of [...this.drainListeners]) listener();
  }
  onDrain(listener: () => void): () => void {
    this.drainListeners.add(listener);
    return () => this.drainListeners.delete(listener);
  }
  receive(): Promise<Uint8Array | null> {
    return Promise.resolve(null);
  }
  close(): Promise<void> {
    return Promise.resolve();
  }
  dispose(): Promise<void> {
    return Promise.resolve();
  }
}

class FakeTransport implements WorkloadClientTransport {
  readonly sent: string[] = [];
  failSend = false;

  connect(): Promise<void> {
    return Promise.resolve();
  }
  send(utf8Frame: Uint8Array): Promise<void> {
    if (this.failSend) return Promise.reject(new Error('transport not open'));
    this.sent.push(Buffer.from(utf8Frame).toString('utf-8'));
    return Promise.resolve();
  }
  receive(): Promise<Uint8Array | null> {
    return Promise.resolve(null);
  }
  close(): Promise<void> {
    return Promise.resolve();
  }
  dispose(): Promise<void> {
    return Promise.resolve();
  }
}

function factoryOver(transports: (FakeTransport | FlowControlledSocket)[], onEmitError?: (e: unknown) => void) {
  let i = 0;
  return new CapturingTransportFactory({ create: () => transports[i++]! }, onEmitError);
}

describe('CapturingTransportFactory', () => {
  it('reports no connection before the client has asked for a transport', async () => {
    const factory = factoryOver([new FakeTransport()]);
    expect(factory.isConnected).toBe(false);
    await expect(factory.sendData({ a: 1 }, MatterDataKind.IcdCheckin)).resolves.toBe(false);
  });

  it('frames a custom dataKind and writes it to the live transport', async () => {
    const transport = new FakeTransport();
    const factory = factoryOver([transport]);
    factory.create();
    factory.markEstablished();

    await expect(
      factory.sendData({ nodeId: '1', icdCounter: 7 }, MatterDataKind.IcdCheckin),
    ).resolves.toBe(true);

    expect(transport.sent).toHaveLength(1);
    const parsed = SessionProtocol.parse(transport.sent[0]!);
    expect(parsed.isSuccess).toBe(true);
    expect(parsed.error).toBe('none');
    expect(parsed.envelope?.dataKind).toBe('matterIcdCheckin');
    expect(parsed.envelope?.type).toBe('data');

    const read = SessionProtocol.tryReadData<{ nodeId: string; icdCounter: number }>(
      parsed.envelope!,
      MatterDataKind.IcdCheckin,
    );
    expect(read.isSuccess).toBe(true);
    expect(read.payload).toMatchObject({ nodeId: '1', icdCounter: 7 });

    expect(SessionProtocol.tryReadData(parsed.envelope!, MatterDataKind.ThreadStatus).isSuccess).toBe(false);
  });

  it('emits on the NEWEST transport after a reconnect, not the discarded one', async () => {
    const first = new FakeTransport();
    const second = new FakeTransport();
    const factory = factoryOver([first, second]);

    factory.create();
    factory.markEstablished();
    await factory.sendData({ n: 1 }, MatterDataKind.ClusterEvent);
    factory.create();
    factory.markEstablished();
    await factory.sendData({ n: 2 }, MatterDataKind.ClusterEvent);

    expect(first.sent).toHaveLength(1);
    expect(second.sent).toHaveLength(1);
    expect(JSON.parse(second.sent[0]!).payload).toMatchObject({ n: 2 });
  });

  it('stops reporting connected once the transport is disposed or closed', async () => {
    const transport = new FakeTransport();
    const factory = factoryOver([transport]);
    const captured = factory.create();
    factory.markEstablished();
    expect(factory.isConnected).toBe(true);

    await captured.dispose();
    expect(factory.isConnected).toBe(false);
    await expect(factory.sendData({ x: 1 }, MatterDataKind.ThreadStatus)).resolves.toBe(false);
  });

  describe('session-establishment gating', () => {
    it('refuses to emit between create() and the snapshot, even though the socket is open', async () => {
      const transport = new FakeTransport();
      const factory = factoryOver([transport]);
      factory.create();

      expect(factory.isConnected).toBe(false);
      await expect(factory.sendData({ n: 1 }, MatterDataKind.ClusterEvent)).resolves.toBe(false);
      expect(transport.sent, 'nothing may reach the socket before the snapshot').toHaveLength(0);

      factory.markEstablished();
      await expect(factory.sendData({ n: 1 }, MatterDataKind.ClusterEvent)).resolves.toBe(true);
      expect(transport.sent).toHaveLength(1);
    });

    it('a fresh transport revokes establishment, so a reconnect cannot emit before its snapshot', async () => {
      const first = new FakeTransport();
      const second = new FakeTransport();
      const factory = factoryOver([first, second]);

      factory.create();
      factory.markEstablished();
      await factory.sendData({ n: 1 }, MatterDataKind.ClusterEvent);
      expect(first.sent).toHaveLength(1);

      factory.create();
      expect(factory.isConnected).toBe(false);
      await expect(factory.sendData({ n: 2 }, MatterDataKind.ClusterEvent)).resolves.toBe(false);
      expect(second.sent).toHaveLength(0);
    });

    it('markLost() closes the window on a fault without waiting for a new transport', async () => {
      const transport = new FakeTransport();
      const factory = factoryOver([transport]);
      factory.create();
      factory.markEstablished();
      expect(factory.isConnected).toBe(true);

      factory.markLost();
      expect(factory.isConnected).toBe(false);
      await expect(factory.sendData({ n: 1 }, MatterDataKind.ThreadStatus)).resolves.toBe(false);
    });
  });

  it('swallows a send fault, reports it, and returns false', async () => {
    const onEmitError = vi.fn();
    const transport = new FakeTransport();
    transport.failSend = true;
    const factory = factoryOver([transport], onEmitError);
    factory.create();
    factory.markEstablished();

    await expect(factory.sendData({ x: 1 }, MatterDataKind.ThreadStatus)).resolves.toBe(false);
    expect(onEmitError).toHaveBeenCalledTimes(1);
  });

  it('passes through the transport methods it decorates', async () => {
    const transport = new FakeTransport();
    const connect = vi.spyOn(transport, 'connect');
    const receive = vi.spyOn(transport, 'receive');
    const factory = factoryOver([transport]);
    const captured = factory.create();

    await captured.connect(new AbortController().signal);
    await captured.receive(new AbortController().signal);
    expect(connect).toHaveBeenCalled();
    expect(receive).toHaveBeenCalled();
  });

  describe('under socket backpressure', () => {
    const report = (attributeId: number, valueJson: string) => ({ nodeId: 7n, endpointId: 1, clusterId: 6, attributeId, valueJson });
    const values = (socket: FlowControlledSocket, attributeId = 0) =>
      socket.sent.map(frame => JSON.parse(frame).payload).filter(p => p.attributeId === attributeId).map(p => p.valueJson);
    const settle = () => new Promise(resolve => setImmediate(resolve));

    function stalled() {
      const socket = new FlowControlledSocket();
      const factory = factoryOver([socket]);
      factory.create();
      factory.markEstablished();
      socket.preload(MAX_BUFFERED_AMOUNT + 1);
      return { socket, factory };
    }

    it('coalesces stalled attribute reports to the latest value and flushes on drain', async () => {
      const { socket, factory } = stalled();
      for (let value = 0; value < 10_000; value++) {
        await factory.sendData(report(0, String(value)), MatterDataKind.ClusterSubscribeEvent);
      }
      expect(socket.sent).toHaveLength(0);

      socket.flush();
      await settle();
      expect(values(socket)).toEqual(['9999']);
    });

    it('sends every report in order while the socket is below the buffer threshold', async () => {
      const socket = new FlowControlledSocket();
      const factory = factoryOver([socket]);
      factory.create();
      factory.markEstablished();

      for (let value = 0; value < 4; value++) {
        const sent = factory.sendData(report(0, String(value)), MatterDataKind.ClusterSubscribeEvent);
        socket.flush();
        await sent;
      }
      expect(values(socket)).toEqual(['0', '1', '2', '3']);
    });

    it('never writes a newer report ahead of a queued older one when the buffer falls below the threshold without draining', async () => {
      const { socket, factory } = stalled();
      await factory.sendData(report(1, 'other'), MatterDataKind.ClusterSubscribeEvent);
      await factory.sendData(report(0, 'old'), MatterDataKind.ClusterSubscribeEvent);
      socket.flush(socket.bufferedAmount - (MAX_BUFFERED_AMOUNT - 1));
      expect(socket.bufferedAmount).toBe(MAX_BUFFERED_AMOUNT - 1);

      const newest = factory.sendData(report(0, 'new'), MatterDataKind.ClusterSubscribeEvent);
      socket.flush();
      await newest;
      await settle();
      socket.flush();

      expect(values(socket).at(-1)).toBe('new');
      expect(values(socket)).not.toContain('old');
    });

    it('writes every event while reports are coalesced', async () => {
      const { socket, factory } = stalled();
      await factory.sendData(report(0, 'queued'), MatterDataKind.ClusterSubscribeEvent);
      for (const eventNumber of [1, 2, 3]) {
        void factory.sendData({ nodeId: 7n, endpointId: 1, clusterId: 59, eventId: 1, eventNumber }, MatterDataKind.ClusterEvent);
      }
      await settle();
      expect(socket.sent).toHaveLength(3);
    });

    it('drops keep-alives while the socket is above the buffer threshold', async () => {
      const { socket, factory } = stalled();
      await factory.sendData({ nodeId: 7n, endpointId: 1, clusterId: 6 }, MatterDataKind.SubscriptionKeepAlive);
      expect(socket.sent).toHaveLength(0);
    });

    it('stops a flush when a send crosses the threshold and retains the rest until drain', async () => {
      const { socket, factory } = stalled();
      const big = 'x'.repeat(MAX_BUFFERED_AMOUNT);
      for (const attributeId of [1, 2, 3]) {
        await factory.sendData(report(attributeId, big), MatterDataKind.ClusterSubscribeEvent);
      }
      socket.flush();
      await settle();
      expect(socket.sent).toHaveLength(1);

      socket.flush();
      await settle();
      socket.flush();
      await settle();
      socket.flush();
      expect(socket.sent).toHaveLength(3);
    });

    it('retries the latest queued value after the socket rejects a flush write', async () => {
      const { socket, factory } = stalled();
      await factory.sendData(report(0, 'latest'), MatterDataKind.ClusterSubscribeEvent);
      socket.failSend = true;
      socket.flush();
      await settle();
      expect(socket.sent).toHaveLength(0);

      socket.failSend = false;
      socket.preload(1);
      socket.flush();
      await settle();
      expect(values(socket)).toEqual(['latest']);
    });
  });
});

class SilentAfterHandshakeTransport extends FakeTransport {
  private acknowledged = false;
  disposed = false;

  override receive(signal?: AbortSignal): Promise<Uint8Array | null> {
    if (!this.acknowledged) {
      this.acknowledged = true;
      const ack = SessionProtocol.createHelloAck({ protocol: { version: '1', minSupported: '1' }, heartbeatSeconds: 30 });
      return Promise.resolve(SessionProtocol.serializeToUtf8Bytes(ack));
    }
    return new Promise((_resolve, reject) => {
      signal?.addEventListener('abort', () => reject(new Error('receive aborted')), { once: true });
    });
  }
  override dispose(): Promise<void> {
    this.disposed = true;
    return Promise.resolve();
  }
}

describe('a gateway that goes silent', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('is reported as a faulted session and connected to again', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'performance'] });
    const first = new SilentAfterHandshakeTransport();
    const second = new SilentAfterHandshakeTransport();
    const faults: unknown[] = [];
    let established = 0;
    const client = new WorkloadSessionClient({
      gatewayUrl: 'ws://gateway/ws/workloads/instance',
      token: 'token',
      instanceId: 'instance',
      appVersion: '1.2.3',
      specHash: 'spec',
      owner: {
        buildSnapshot: () => ({ devices: [], states: [] }),
        handleCommand: command => ({ correlationId: command.correlationId, success: true }),
      },
      transportFactory: factoryOver([first, second]),
      observer: {
        onSessionEstablished: () => established++,
        onSessionFaulted: error => faults.push(error),
      },
      delay: () => Promise.resolve(),
    });
    client.start();
    try {
      await vi.advanceTimersByTimeAsync(59_999);
      expect(established).toBe(1);
      expect(faults).toEqual([]);

      await vi.advanceTimersByTimeAsync(1);

      expect(faults).toHaveLength(1);
      expect(first.disposed).toBe(true);
      expect(established).toBe(2);
    } finally {
      await client.stop();
    }
  });
});
