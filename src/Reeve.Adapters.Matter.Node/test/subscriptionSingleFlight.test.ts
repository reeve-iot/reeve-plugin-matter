import { describe, expect, it } from 'vitest';

import type { MatterController } from '../src/matter/MatterController.js';
import { MatterDataKind } from '../src/protocol/matterSessionFrames.js';
import {
  SubscriptionRegistry,
  createClusterSubscribeHandler,
} from '../src/session/handlers/clusterSubscribe.js';

const NODE = 0x1122334455667766n;
const OTHER_NODE = 0x1122334455667763n;

interface Emitted {
  readonly dataKind: string;
  readonly payload: Record<string, unknown>;
}

function gatedController(options: { failWith?: Error } = {}) {
  const releases: Array<() => void> = [];
  const closed: number[] = [];
  let attempts = 0;

  const controller = {
    holdsNoRoute: () => false,
    subscribeCluster: async (
      _nodeId: bigint,
      _endpointId: number,
      _clusterId: number,
      _attributeIds: readonly number[] | undefined,
      _minFloor: number,
      _maxCeiling: number,
      sinks: { onReport: (value: { endpointId: number; clusterId: number; attributeId: number; value: unknown }) => void },
    ) => {
      const ordinal = ++attempts;
      await new Promise<void>(resolve => releases.push(resolve));
      if (options.failWith !== undefined) throw options.failWith;
      const subscriptionId = 70 + ordinal;
      sinks.onReport({ endpointId: 65535, clusterId: 4294967295, attributeId: ordinal, value: ordinal });
      return {
        subscriptionId,
        maxIntervalSeconds: 300,
        live: () => true,
        close: async () => {
          closed.push(subscriptionId);
        },
      };
    },
  } as unknown as MatterController;

  return {
    controller,
    attempts: () => attempts,
    closed,
    release: async () => {
      for (const resolve of releases.splice(0)) resolve();
      await new Promise<void>(resolve => setImmediate(resolve));
      for (const resolve of releases.splice(0)) resolve();
    },
    releaseAt: async (index: number) => {
      releases.splice(index, 1)[0]?.();
      await new Promise<void>(resolve => setImmediate(resolve));
    },
  };
}

function harnessFor(controller: MatterController) {
  const emitted: Emitted[] = [];
  const registry = new SubscriptionRegistry();
  const handler = createClusterSubscribeHandler(
    {
      getController: () => controller,
      emitData: async (payload, dataKind) => {
        emitted.push({ dataKind, payload: payload as Record<string, unknown> });
        return true;
      },
      log: () => undefined,
    },
    registry,
  );

  const subscribe = (
    correlationId: string,
    nodeId: bigint = NODE,
    terms: { maxIntervalCeilingSeconds?: number; includeEvents?: boolean; attributeIds?: number[] } = {},
  ) =>
    handler(
      {
        commandKind: 'matter.cluster.subscribe',
        correlationId,
        payloadJson: JSON.stringify({
          correlationId,
          nodeId: nodeId.toString(),
          endpointId: 65535,
          clusterId: 4294967295,
          minIntervalFloorSeconds: 1,
          maxIntervalCeilingSeconds: terms.maxIntervalCeilingSeconds ?? 300,
          includeEvents: terms.includeEvents ?? true,
          ...(terms.attributeIds === undefined ? {} : { attributeIds: terms.attributeIds }),
        }),
      } as never,
      new AbortController().signal,
    );

  const drain = async () => {
    await new Promise<void>(resolve => setImmediate(resolve));
    await new Promise<void>(resolve => setImmediate(resolve));
  };

  return { emitted, subscribe, drain, registry };
}

const ackOf = (response: unknown) =>
  JSON.parse((response as { payloadJson: string }).payloadJson) as Record<string, unknown>;

const establishedFrames = (emitted: Emitted[]) =>
  emitted.filter(e => e.dataKind === MatterDataKind.SubscriptionEstablished);

const A = '00000000-0000-4000-8000-00000000000a';
const B = '00000000-0000-4000-8000-00000000000b';

describe('two overlapping subscribes for one scope', () => {
  it('closes the prior subscription when the requested attributes change', async () => {
    const gate = gatedController();
    const { subscribe, registry } = harnessFor(gate.controller);

    const first = subscribe(A, NODE, { attributeIds: [1] });
    await gate.release();
    await first;
    const second = subscribe(B, NODE, { attributeIds: [2] });
    await gate.release();
    await second;

    expect(gate.attempts()).toBe(2);
    expect(gate.closed).toEqual([71]);
    expect(registry.size).toBe(1);
  });

  it('keeps the newest attribute request when an older establish finishes last', async () => {
    const gate = gatedController();
    const { subscribe, registry } = harnessFor(gate.controller);

    const older = subscribe(A, NODE, { attributeIds: [1] });
    const newer = subscribe(B, NODE, { attributeIds: [2] });
    await gate.releaseAt(1);
    await newer;
    await gate.releaseAt(0);
    await older;

    expect(gate.closed).toEqual([71]);
    expect(registry.size).toBe(1);
    await registry.forgetNode(NODE);
    expect(gate.closed).toEqual([71, 72]);
  });

  it('closes a first establish that resolves after node cleanup', async () => {
    const gate = gatedController();
    const { subscribe, registry } = harnessFor(gate.controller);
    const pending = subscribe(A, NODE, { attributeIds: [1] });

    await registry.forgetNode(NODE);
    await gate.releaseAt(0);
    await pending;

    expect(gate.closed).toEqual([71]);
    expect(registry.size).toBe(0);
  });

  it('does not acknowledge or prime an establish that finishes after its node was forgotten', async () => {
    const gate = gatedController();
    const { emitted, subscribe, registry, drain } = harnessFor(gate.controller);
    const pending = subscribe(A, NODE, { attributeIds: [1] });

    await registry.forgetNode(NODE);
    await gate.releaseAt(0);
    const response = await pending;
    await drain();

    expect(gate.closed).toEqual([71]);
    expect(registry.size).toBe(0);
    expect(ackOf(response)['success']).toBe(false);
    expect(emitted).toEqual([]);
  });

  it('does not prime a subscription forgotten after its acknowledgement', async () => {
    const gate = gatedController();
    const { emitted, subscribe, registry, drain } = harnessFor(gate.controller);
    const pending = subscribe(A, NODE, { attributeIds: [1] });
    await gate.releaseAt(0);
    const response = await pending;
    expect(ackOf(response)['success']).toBe(true);

    await registry.forgetNode(NODE);
    await drain();

    expect(registry.size).toBe(0);
    expect(emitted.filter(frame => frame.dataKind === MatterDataKind.ClusterSubscribeEvent)).toEqual([]);
  });

  it('only acknowledges and primes the newer attributes after an in-flight replacement', async () => {
    const gate = gatedController();
    const { emitted, subscribe, registry, drain } = harnessFor(gate.controller);
    const older = subscribe(A, NODE, { attributeIds: [1] });
    const newer = subscribe(B, NODE, { attributeIds: [2] });

    await gate.releaseAt(1);
    const newerResponse = await newer;
    await gate.releaseAt(0);
    const olderResponse = await older;
    await drain();

    expect(ackOf(newerResponse)['success']).toBe(true);
    expect(ackOf(olderResponse)['success']).toBe(false);
    expect(establishedFrames(emitted).map(frame => frame.payload['correlationId'])).toEqual([B]);
    expect(emitted.filter(frame => frame.dataKind === MatterDataKind.ClusterSubscribeEvent)
      .map(frame => frame.payload['attributeId'])).toEqual([2]);
    expect(registry.size).toBe(1);
  });

  it('ask the device for ONE subscription, not two', async () => {
    const gate = gatedController();
    const { subscribe, drain } = harnessFor(gate.controller);

    const first = subscribe(A);
    const second = subscribe(B);
    await gate.release();
    await Promise.all([first, second]);
    await drain();

    expect(gate.attempts()).toBe(1);
    expect(gate.closed).toEqual([]);
  });

  it('answer BOTH callers with their own correlationId and the shared subscriptionId', async () => {
    const gate = gatedController();
    const { subscribe, drain } = harnessFor(gate.controller);

    const first = subscribe(A);
    const second = subscribe(B);
    await gate.release();
    const [firstAck, secondAck] = [ackOf(await first), ackOf(await second)];
    await drain();

    expect(firstAck['success']).toBe(true);
    expect(secondAck['success']).toBe(true);
    expect(firstAck['correlationId']).toBe(A);
    expect(secondAck['correlationId']).toBe(B);
    expect(firstAck['subscriptionId']).toBe(secondAck['subscriptionId']);
  });

  it('emit an established frame for EACH caller, both carrying the publisher grant', async () => {
    const gate = gatedController();
    const { emitted, subscribe, drain } = harnessFor(gate.controller);

    const first = subscribe(A);
    const second = subscribe(B);
    await gate.release();
    await Promise.all([first, second]);
    await drain();

    const established = establishedFrames(emitted);
    expect(established).toHaveLength(2);
    expect(established.map(e => e.payload['correlationId']).sort()).toEqual([A, B]);
    expect(established.every(e => e.payload['grantedMaxIntervalSeconds'] === 300)).toBe(true);
  });
});

describe('what single-flight must NOT collapse', () => {
  it('gives two DIFFERENT scopes their own subscriptions', async () => {
    const gate = gatedController();
    const { subscribe, drain } = harnessFor(gate.controller);

    const first = subscribe(A, NODE);
    const second = subscribe(B, OTHER_NODE);
    await gate.release();
    await Promise.all([first, second]);
    await drain();

    expect(gate.attempts()).toBe(2);
  });

  it('still re-subscribes when the calls are SEQUENTIAL, and closes the one it replaced', async () => {
    const gate = gatedController();
    const { subscribe, drain } = harnessFor(gate.controller);

    const first = subscribe(A);
    await gate.release();
    await first;
    await drain();

    const second = subscribe(B);
    await gate.release();
    await second;
    await drain();

    expect(gate.attempts()).toBe(2);
    expect(gate.closed).toEqual([71]);
  });

  it('does not join a request asking for DIFFERENT terms', async () => {
    const gate = gatedController();
    const { subscribe, drain } = harnessFor(gate.controller);

    const first = subscribe(A);
    const second = subscribe(B, NODE, { maxIntervalCeilingSeconds: 60 });
    await gate.release();
    await Promise.all([first, second]);
    await drain();

    expect(gate.attempts()).toBe(2);
  });

  it('does not let a joined caller inherit a FAILURE it should report itself, nor poison the key', async () => {
    const failing = gatedController({ failWith: new Error('the Matter controller is not ready yet') });
    const { emitted, subscribe, drain } = harnessFor(failing.controller);

    const first = subscribe(A);
    const second = subscribe(B);
    await failing.release();
    const [firstAck, secondAck] = [ackOf(await first), ackOf(await second)];
    await drain();

    expect(firstAck['success']).toBe(false);
    expect(secondAck['success']).toBe(false);
    expect(establishedFrames(emitted)).toHaveLength(0);

    const third = subscribe(A);
    await failing.release();
    await third;
    await drain();
    expect(failing.attempts()).toBe(2);
  });
});
