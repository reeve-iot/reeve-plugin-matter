import { SessionProtocol, type AdapterCommandResponse, type SessionEnvelope, type WorkloadClientTransport } from '@reeve-iot/workload-client';
import { describe, expect, it } from 'vitest';

import { MatterCommandKind } from '../src/protocol/matterSessionFrames.js';
import { CommandRefusal } from '../src/session/LongCommandDispatcher.js';
import { MatterSessionOwner } from '../src/session/MatterSessionOwner.js';
import { CapturingTransportFactory, chainInterceptors } from '../src/session/MatterSessionTransport.js';
import { NodeCommandLanes } from '../src/session/NodeCommandLanes.js';
import { LongCommandDispatcher } from '../src/session/LongCommandDispatcher.js';

class Wire {
  readonly sent: SessionEnvelope[] = [];
  sendEnvelope(envelope: SessionEnvelope): Promise<void> {
    this.sent.push(envelope);
    return Promise.resolve();
  }
  responseFor(correlationId: string): AdapterCommandResponse | undefined {
    return this.sent
      .filter(envelope => envelope.type === 'commandResponse')
      .map(envelope => envelope.payload as AdapterCommandResponse)
      .find(response => response.correlationId === correlationId);
  }
}

function deferred() {
  let resolve!: () => void;
  const promise = new Promise<void>(r => (resolve = r));
  return { promise, resolve };
}

const tick = () => new Promise<void>(resolve => setImmediate(resolve));

function frame(commandKind: string, correlationId: string, payload: Record<string, unknown> = {}): SessionEnvelope {
  return SessionProtocol.createCommand({
    commandKind,
    correlationId,
    payloadJson: JSON.stringify({ correlationId, ...payload }),
  });
}

function setup(gates: Map<string, Promise<void>> = new Map()) {
  const started: string[] = [];
  const owner = new MatterSessionOwner();
  owner.register(MatterCommandKind.ClusterRead, async cmd => {
    started.push(cmd.correlationId);
    await gates.get(cmd.correlationId);
    return { correlationId: cmd.correlationId, success: true };
  });
  return { owner, started, wire: new Wire() };
}

describe('NodeCommandLanes', () => {
  it('serves a command to another node while the first node is still blocked', async () => {
    const gateA = deferred();
    const { owner, started, wire } = setup(new Map([['a-1', gateA.promise]]));
    const lanes = new NodeCommandLanes(owner);

    expect(lanes.intercept(frame(MatterCommandKind.ClusterRead, 'a-1', { nodeId: '1' }), wire)).toBe(true);
    expect(lanes.intercept(frame(MatterCommandKind.ClusterRead, 'b-1', { nodeId: '2' }), wire)).toBe(true);
    await tick();

    expect(started).toEqual(['a-1', 'b-1']);
    expect(wire.responseFor('b-1')?.success).toBe(true);
    expect(wire.responseFor('a-1')).toBeUndefined();

    gateA.resolve();
    await tick();
    expect(wire.responseFor('a-1')?.success).toBe(true);
  });

  it('runs commands to the same node one at a time in arrival order', async () => {
    const gateFirst = deferred();
    const { owner, started, wire } = setup(new Map([['first', gateFirst.promise]]));
    const lanes = new NodeCommandLanes(owner);

    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'first', { nodeId: '7' }), wire);
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'second', { nodeId: 7 }), wire);
    await tick();
    expect(started).toEqual(['first']);

    gateFirst.resolve();
    await tick();
    expect(started).toEqual(['first', 'second']);
    expect(wire.responseFor('second')?.success).toBe(true);
  });

  it('leaves a command without a node id to the session client', () => {
    const { owner, wire } = setup();
    const lanes = new NodeCommandLanes(owner);
    expect(lanes.intercept(frame(MatterCommandKind.ClusterRead, 'r-1'), wire)).toBe(false);
    expect(lanes.intercept(frame(MatterCommandKind.GetThreadDataset, 'g-1', { nodeId: '1' }), wire)).toBe(false);
    expect(wire.sent).toEqual([]);
  });

  it('runs a repeated message id once', async () => {
    const { owner, started, wire } = setup();
    const lanes = new NodeCommandLanes(owner);
    const envelope = frame(MatterCommandKind.ClusterRead, 'dup', { nodeId: '1' });

    expect(lanes.intercept(envelope, wire)).toBe(true);
    expect(lanes.intercept(envelope, wire)).toBe(true);
    await tick();

    expect(started).toEqual(['dup']);
  });

  it('refuses a command when the node already holds the bound', async () => {
    const gate = deferred();
    const { owner, started, wire } = setup(new Map([['c-0', gate.promise]]));
    const lanes = new NodeCommandLanes(owner, 2);

    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'c-0', { nodeId: '1' }), wire);
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'c-1', { nodeId: '1' }), wire);
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'c-2', { nodeId: '1' }), wire);
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'other', { nodeId: '2' }), wire);
    await tick();

    expect(wire.responseFor('c-2')).toMatchObject({ success: false, errorCode: CommandRefusal.Busy });
    expect(wire.responseFor('other')?.success).toBe(true);
    expect(started).not.toContain('c-2');

    gate.resolve();
    await tick();
    expect(wire.responseFor('c-1')?.success).toBe(true);
  });

  it('refuses queued commands as session lost on the next session', async () => {
    const gate = deferred();
    const { owner, started, wire } = setup(new Map([['q-0', gate.promise]]));
    const lanes = new NodeCommandLanes(owner);

    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'q-0', { nodeId: '1' }), wire);
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'q-1', { nodeId: '1' }), wire);
    await tick();
    lanes.onTransportEnded();
    gate.resolve();
    await tick();

    const next = new Wire();
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'n-1', { nodeId: '1' }), next);
    await tick();

    expect(started).not.toContain('q-1');
    expect(next.responseFor('q-1')).toMatchObject({ success: false, errorCode: CommandRefusal.SessionLost });
    expect(next.responseFor('n-1')?.success).toBe(true);
  });

  it('refuses a command that waited past the bound without running it', async () => {
    const gate = deferred();
    const { owner, started, wire } = setup(new Map([['s-0', gate.promise]]));
    let clock = 0;
    const lanes = new NodeCommandLanes(owner, 256, () => {}, 10_000, () => clock);

    lanes.intercept(frame(MatterCommandKind.ClusterRead, 's-0', { nodeId: '1' }), wire);
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'stale', { nodeId: '1' }), wire);
    clock = 5_000;
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'fresh', { nodeId: '1' }), wire);
    await tick();
    clock = 10_001;
    gate.resolve();
    await tick();

    expect(started).toEqual(['s-0', 'fresh']);
    expect(wire.responseFor('stale')).toMatchObject({ success: false, errorCode: CommandRefusal.Busy });
    expect(wire.responseFor('fresh')?.success).toBe(true);
  });

  it('does not answer on the next transport a command whose session ended without a notice', async () => {
    const gate = deferred();
    const { owner, wire } = setup(new Map([['old', gate.promise]]));
    const lanes = new NodeCommandLanes(owner);

    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'old', { nodeId: '1' }), wire);
    await tick();
    const next = new Wire();
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'new', { nodeId: '2' }), next);
    gate.resolve();
    await tick();

    expect(next.responseFor('old')).toBeUndefined();
    expect(wire.responseFor('old')).toBeUndefined();
    expect(next.responseFor('new')?.success).toBe(true);
  });

  it('leaves long-lane kinds to the dispatcher ahead of it in the chain', () => {
    const { owner, wire } = setup();
    const chain = chainInterceptors(new LongCommandDispatcher(owner), new NodeCommandLanes(owner));
    expect(chain.intercept(frame(MatterCommandKind.ForgetNode, 'f-1', { nodeId: '1' }), wire)).toBe(true);
    expect(new NodeCommandLanes(owner).intercept(frame(MatterCommandKind.ForgetNode, 'f-2', { nodeId: '1' }), wire)).toBe(false);
  });

  it('answers an unstarted command session_lost once when the end is noticed twice', async () => {
    const gate = deferred();
    const { owner, wire } = setup(new Map([['d-0', gate.promise]]));
    const lanes = new NodeCommandLanes(owner);

    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'd-0', { nodeId: '1' }), wire);
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'd-1', { nodeId: '1' }), wire);
    await tick();
    lanes.onTransportEnded();
    const next = new Wire();
    lanes.intercept(frame(MatterCommandKind.ClusterRead, 'n-1', { nodeId: '2' }), next);
    gate.resolve();
    await tick();

    const refusals = next.sent.filter(
      envelope => envelope.type === 'commandResponse' && (envelope.payload as AdapterCommandResponse).correlationId === 'd-1',
    );
    expect(refusals).toHaveLength(1);
  });

  it('stops queued commands when the transport is closed without a close event', async () => {
    const gate = deferred();
    const { owner, started } = setup(new Map([['t-0', gate.promise]]));
    const lanes = new NodeCommandLanes(owner);

    class Scripted implements WorkloadClientTransport {
      readonly sent: string[] = [];
      private waiter: ((frame: Uint8Array) => void) | undefined;
      connect(): Promise<void> {
        return Promise.resolve();
      }
      send(frame: Uint8Array): Promise<void> {
        this.sent.push(Buffer.from(frame).toString('utf-8'));
        return Promise.resolve();
      }
      receive(): Promise<Uint8Array | null> {
        return new Promise(resolve => (this.waiter = resolve));
      }
      push(envelope: SessionEnvelope): void {
        this.waiter?.(SessionProtocol.serializeToUtf8Bytes(envelope));
      }
      close(): Promise<void> {
        return Promise.resolve();
      }
      dispose(): Promise<void> {
        return Promise.resolve();
      }
    }
    const first = new Scripted();
    const second = new Scripted();
    const transports = [first, second];
    let created = 0;
    const factory = new CapturingTransportFactory({ create: () => transports[created++]! });
    factory.setInboundInterceptor(lanes);
    const signal = new AbortController().signal;

    const one = factory.create();
    await one.connect(signal);
    first.push(frame(MatterCommandKind.ClusterRead, 't-0', { nodeId: '1' }));
    await tick();
    first.push(frame(MatterCommandKind.ClusterRead, 't-1', { nodeId: '1' }));
    await tick();
    await one.close(1000, 'gone');
    gate.resolve();
    await tick();
    expect(started).toEqual(['t-0']);

    const two = factory.create();
    await two.connect(signal);
    second.push(frame(MatterCommandKind.ClusterRead, 't-2', { nodeId: '2' }));
    await tick();

    const answers = second.sent.map(text => SessionProtocol.parse(text).envelope!.payload as AdapterCommandResponse);
    expect(answers.find(answer => answer.correlationId === 't-1')).toMatchObject({ errorCode: CommandRefusal.SessionLost });
    expect(started).toEqual(['t-0', 't-2']);
  });
});
