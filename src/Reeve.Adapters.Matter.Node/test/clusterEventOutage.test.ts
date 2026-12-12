import { describe, expect, it } from 'vitest';

import { MatterController } from '../src/matter/MatterController.js';
import { MatterDataKind } from '../src/protocol/matterSessionFrames.js';
import {
  SubscriptionRegistry,
  createClusterSubscribeHandler,
} from '../src/session/handlers/clusterSubscribe.js';
import { fakeSustainedSubscription } from './support/fakeSustainedSubscription.js';

const NODE_ID = 0x1122334455667790n;
const BOOLEAN_STATE = 0x0045;
const STATE_CHANGE_EVENT = 0x00;
const ENDPOINT = 1;
const EVENT_NUMBER = 7n;

interface SubscribeRequest {
  readonly eventFilters?: readonly { readonly eventMin: bigint }[];
  readonly updated: (data: AsyncIterable<unknown>) => Promise<void>;
}

async function* just<T>(value: T): AsyncIterable<T> {
  yield value;
}

function reportOf(eventNumber: bigint): AsyncIterable<unknown> {
  return just(
    just({
      kind: 'event-value',
      path: { endpointId: ENDPOINT, clusterId: BOOLEAN_STATE, eventId: STATE_CHANGE_EVENT },
      value: { stateValue: true },
      number: eventNumber,
      priority: 1,
    }),
  );
}

function harness() {
  const requests: SubscribeRequest[] = [];
  const deviceLog: bigint[] = [];
  let failNextSubscribe = false;

  const peer = {
    peerAddress: { nodeId: NODE_ID },
    behaviors: { has: () => false },
    interaction: {
      subscribe: async (request: SubscribeRequest) => {
        requests.push(request);
        const floor = request.eventFilters?.[0]?.eventMin ?? 0n;
        for (const eventNumber of deviceLog) {
          if (eventNumber >= floor) await request.updated(reportOf(eventNumber));
        }
        if (failNextSubscribe) {
          failNextSubscribe = false;
          throw new Error('injected: the subscribe was refused after the log was replayed');
        }
        return fakeSustainedSubscription(requests.length, 60);
      },
    },
  };

  const controllerWarnings: string[] = [];
  const controller = new MatterController({
    node: { peers: [peer], env: { get: () => [] } } as never,
    log: (level, message) => {
      if (level === 'warn') controllerWarnings.push(message);
    },
  });

  const frames: { dataKind: string; payload: Record<string, unknown> }[] = [];
  let connected = true;
  const handler = createClusterSubscribeHandler(
    {
      getController: () => controller,
      emitData: async (payload, dataKind) => {
        if (!connected) return false;
        frames.push({ dataKind, payload: payload as Record<string, unknown> });
        await new Promise(resolve => setTimeout(resolve, 0));
        return true;
      },
      log: () => undefined,
    },
    new SubscriptionRegistry(),
  );

  const attemptSubscribe = async (correlationId: string): Promise<boolean> => {
    const response = await handler(
      {
        commandKind: 'matter.cluster.subscribe',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"${correlationId}","nodeId":${NODE_ID},"endpointId":${ENDPOINT},"clusterId":${BOOLEAN_STATE},"minIntervalFloorSeconds":1,"maxIntervalCeilingSeconds":60}`,
      },
      new AbortController().signal,
    );
    return response.success;
  };

  const subscribe = async (correlationId: string): Promise<void> => {
    expect(await attemptSubscribe(correlationId), 'the subscribe was refused').toBe(true);
  };

  const deviceEmits = async (eventNumber: bigint): Promise<void> => {
    deviceLog.push(eventNumber);
    await requests[requests.length - 1]?.updated(reportOf(eventNumber));
  };

  const eventFrames = (): Record<string, unknown>[] =>
    frames.filter(frame => frame.dataKind === MatterDataKind.ClusterEvent).map(frame => frame.payload);

  const eventNumbers = (): bigint[] => eventFrames().map(payload => payload['eventNumber'] as bigint);

  const settle = async (): Promise<void> => {
    for (let turn = 0; turn < 8; turn++) await new Promise(resolve => setTimeout(resolve, 1));
  };

  return {
    subscribe,
    attemptSubscribe,
    controllerWarnings,
    deviceEmits,
    eventFrames,
    eventNumbers,
    settle,
    failNextSubscribe: () => {
      failNextSubscribe = true;
    },
    disconnect: () => {
      connected = false;
    },
    reconnect: () => {
      connected = true;
    },
  };
}

describe('a cluster event raised while the WS transport is down', () => {
  it('is delivered by the re-subscribe that follows the reconnect', async () => {
    const rig = harness();

    await rig.subscribe('sub-1');
    rig.disconnect();
    await rig.deviceEmits(EVENT_NUMBER);
    await rig.settle();
    expect(rig.eventFrames(), 'nothing can be carried while the session is down').toHaveLength(0);

    rig.reconnect();
    await rig.subscribe('sub-2');
    await rig.settle();

    const delivered = rig.eventFrames();
    expect(
      delivered.length,
      'the event was marked forwarded while nothing could receive it, so no subscribe will ever ask for it again',
    ).toBe(1);
    expect(delivered[0]!['eventNumber']).toBe(EVENT_NUMBER);
  });

  it('is delivered after the reconnect when the subscribe itself is what replayed it', async () => {
    const rig = harness();

    rig.disconnect();
    await rig.deviceEmits(EVENT_NUMBER);
    await rig.subscribe('sub-1');
    await rig.settle();
    expect(rig.eventFrames(), 'nothing can be carried while the session is down').toHaveLength(0);

    rig.reconnect();
    await rig.subscribe('sub-2');
    await rig.settle();

    expect(
      rig.eventFrames().length,
      'a queued frame that answered nothing counted as forwarded before it was ever written',
    ).toBe(1);
  });

  it('is delivered even when the device reported again before the re-subscribe landed', async () => {
    const rig = harness();

    await rig.subscribe('sub-1');
    await rig.deviceEmits(5n);
    await rig.settle();

    rig.disconnect();
    await rig.deviceEmits(6n);
    await rig.settle();

    rig.reconnect();
    await rig.deviceEmits(7n);
    await rig.settle();

    await rig.subscribe('sub-2');
    await rig.settle();

    expect(
      rig.eventNumbers(),
      'the delivered event above the dropped one raised the floor past it, for good',
    ).toEqual([5n, 7n, 6n]);
  });

  it('is not sent twice when the re-subscribe overtakes the write that carried it', async () => {
    const rig = harness();

    await rig.subscribe('sub-1');
    await rig.deviceEmits(EVENT_NUMBER);
    await rig.subscribe('sub-2');
    await rig.settle();

    expect(rig.eventNumbers()).toEqual([EVENT_NUMBER]);
  });

  it('leaves no unanswered event behind when the subscribe that queued it throws', async () => {
    const rig = harness();

    rig.disconnect();
    await rig.deviceEmits(EVENT_NUMBER);
    rig.failNextSubscribe();
    expect(await rig.attemptSubscribe('sub-1'), 'the injected failure did not reach the handler').toBe(false);
    await rig.settle();

    rig.reconnect();
    await rig.subscribe('sub-2');
    await rig.settle();

    expect(rig.eventNumbers()).toEqual([EVENT_NUMBER]);
    expect(
      rig.controllerWarnings,
      'the next subscribe sat out its whole budget waiting for an answer that was never coming',
    ).not.toContain('a subscribe did not wait out every pending event delivery; the device may replay one');
  });

  it('is not sent twice when the first subscribe did carry it', async () => {
    const rig = harness();

    await rig.subscribe('sub-1');
    await rig.deviceEmits(EVENT_NUMBER);
    await rig.settle();
    expect(rig.eventFrames()).toHaveLength(1);

    await rig.subscribe('sub-2');
    await rig.settle();

    expect(rig.eventFrames(), 'the plugin cannot tell a replayed event from a live one').toHaveLength(1);
  });
});
