import { describe, expect, it } from 'vitest';

import { MatterController } from '../src/matter/MatterController.js';
import type { ClusterEventReport, EventDelivery } from '../src/matter/MatterController.js';
import type { EventMarkStore } from '../src/matter/eventMarks.js';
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

interface Reported {
  readonly number: bigint;
  readonly delivery: EventDelivery;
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

function harness(eventMarks?: EventMarkStore) {
  const requests: SubscribeRequest[] = [];
  const peer = {
    peerAddress: { nodeId: NODE_ID },
    behaviors: { has: () => false },
    interaction: {
      subscribe: async (request: SubscribeRequest) => {
        requests.push(request);
        return fakeSustainedSubscription(requests.length, 60);
      },
    },
  };

  const controller = new MatterController({
    node: { peers: [peer] } as never,
    log: () => undefined,
    ...(eventMarks === undefined ? {} : { eventMarks }),
  });

  const subscribe = async (sink: (event: ClusterEventReport) => EventDelivery): Promise<bigint> => {
    await controller.subscribeCluster(NODE_ID, ENDPOINT, BOOLEAN_STATE, undefined, 1, 60, { onReport: () => undefined, onEvent: sink });
    return requests[requests.length - 1]!.eventFilters![0]!.eventMin;
  };

  const report = async (eventNumber: bigint): Promise<void> => {
    await requests[requests.length - 1]!.updated(reportOf(eventNumber));
  };

  const floorAfter = async (reported: readonly Reported[]): Promise<bigint> => {
    const answers = new Map(reported.map(entry => [entry.number, entry.delivery]));
    const sink = (event: ClusterEventReport): EventDelivery => answers.get(event.eventNumber);

    await subscribe(sink);
    for (const entry of reported) await report(entry.number);
    return subscribe(sink);
  };

  return { controller, floorAfter, subscribe, report };
}

function survivingMarkStore(): EventMarkStore {
  const marks = new Map<bigint, bigint>();
  return {
    get: nodeId => marks.get(nodeId),
    set: (nodeId, eventNumber) => {
      const seen = marks.get(nodeId);
      if (seen === undefined || eventNumber > seen) marks.set(nodeId, eventNumber);
    },
    delete: nodeId => marks.delete(nodeId),
  };
}

function deferred<T>(): { promise: Promise<T>; resolve: (value: T) => void } {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(done => (resolve = done));
  return { promise, resolve };
}

describe('the event floor a re-subscribe asks for', () => {
  it('does not move past an event the session could not carry', async () => {
    const { floorAfter } = harness();

    const floor = await floorAfter([{ number: EVENT_NUMBER, delivery: false }]);

    expect(
      floor,
      'the undelivered event is below the new floor, so the device may still be asked for it',
    ).toBeLessThanOrEqual(EVENT_NUMBER);
  });

  it('forgets the durable event mark when a peer is removed', async () => {
    const marks = survivingMarkStore();
    const { controller, subscribe, report } = harness(marks);
    await subscribe(() => true);
    await report(EVENT_NUMBER);
    expect(await subscribe(() => true)).toBe(EVENT_NUMBER + 1n);

    await controller.forgetNode(NODE_ID);

    expect(await subscribe(() => true)).toBe(1n);
  });

  it('ignores a delivery answer that settles after the node was forgotten', async () => {
    const marks = survivingMarkStore();
    const { controller, subscribe, report } = harness(marks);
    const answer = deferred<boolean>();
    await subscribe(() => answer.promise);
    await report(EVENT_NUMBER);

    await controller.forgetNode(NODE_ID);
    answer.resolve(true);
    await new Promise(resolve => setImmediate(resolve));

    expect(marks.get(NODE_ID)).toBeUndefined();
    expect(await subscribe(() => true)).toBe(1n);
  });

  it('does not move past an event whose delivery resolves false later', async () => {
    const { floorAfter } = harness();

    const floor = await floorAfter([{ number: EVENT_NUMBER, delivery: Promise.resolve(false) }]);

    expect(floor).toBeLessThanOrEqual(EVENT_NUMBER);
  });

  it('moves past an event the sink confirms', async () => {
    const { floorAfter } = harness();

    const floor = await floorAfter([{ number: EVENT_NUMBER, delivery: Promise.resolve(true) }]);

    expect(floor).toBe(EVENT_NUMBER + 1n);
  });

  it('keeps persisted marks across peer close and controller recreation', async () => {
    const values = new Map<bigint, bigint>([[NODE_ID, EVENT_NUMBER]]);
    const marks: EventMarkStore = { get: id => values.get(id), set: (id, mark) => values.set(id, mark), delete: id => values.delete(id) };
    const first = harness(marks);
    await first.controller.releasePeers();
    const restarted = harness(marks);
    await expect(restarted.subscribe(() => true)).resolves.toBe(EVENT_NUMBER + 1n);
    expect(marks.get(NODE_ID)).toBe(EVENT_NUMBER);
  });

  it('moves past an event when the sink offers no answer at all', async () => {
    const { floorAfter } = harness();

    const floor = await floorAfter([{ number: EVENT_NUMBER, delivery: undefined }]);

    expect(floor).toBe(EVENT_NUMBER + 1n);
  });

  it('stops at a rejected event even when later ones were delivered', async () => {
    const { floorAfter } = harness();

    const floor = await floorAfter([
      { number: 5n, delivery: Promise.resolve(true) },
      { number: 6n, delivery: Promise.resolve(false) },
      { number: 7n, delivery: Promise.resolve(true) },
    ]);

    expect(floor, 'the hole is asked for again, and the delivered event below it is not').toBe(6n);
  });

  it('keeps the hole across a restart rather than persisting the highest delivered number', async () => {
    const marks = survivingMarkStore();
    await harness(marks).floorAfter([
      { number: 5n, delivery: Promise.resolve(true) },
      { number: 6n, delivery: Promise.resolve(false) },
      { number: 7n, delivery: Promise.resolve(true) },
    ]);

    const floor = await harness(marks).subscribe(() => true);

    expect(floor, 'a restarted adapter still asks for the event it never carried').toBe(6n);
  });

  it('does not hand over an event twice when the hole drags the tail above it back', async () => {
    const { subscribe, report } = harness();
    const handed: bigint[] = [];
    let sixCarried = false;
    const sink = (event: ClusterEventReport): EventDelivery => {
      handed.push(event.eventNumber);
      if (event.eventNumber !== 6n) return Promise.resolve(true);
      const answer = sixCarried;
      sixCarried = true;
      return Promise.resolve(answer);
    };

    await subscribe(sink);
    for (const number of [5n, 6n, 7n]) await report(number);
    const floor = await subscribe(sink);
    for (const number of [6n, 7n]) await report(number);

    expect(floor).toBe(6n);
    expect(handed, 'the replayed event above the hole was forwarded a second time').toEqual([5n, 6n, 7n, 6n]);
  });
});
