import { afterEach, describe, expect, it, vi } from 'vitest';

import { MatterController } from '../src/matter/MatterController.js';
import { MatterDataKind } from '../src/protocol/matterSessionFrames.js';
import { SubscriptionRegistry, createClusterSubscribeHandler } from '../src/session/handlers/clusterSubscribe.js';

import { fakeSustainedSubscription, type FakeSustainedSubscription } from './support/fakeSustainedSubscription.js';

const NODE_ID = 0x1122334455667799n;
const CORRELATION = '00000000-0000-4000-8000-000000000009';

interface SubscribeRequest {
  readonly sustain?: boolean;
  readonly keepSubscriptions?: boolean;
}

function harness(options: { live?: boolean | ((attempt: number) => boolean); budgetMs?: number } = {}) {
  const requests: SubscribeRequest[] = [];
  const subscriptions: FakeSustainedSubscription[] = [];
  const peer = {
    peerAddress: { nodeId: NODE_ID },
    behaviors: { has: () => false },
    interaction: {
      subscribe: async (request: SubscribeRequest) => {
        requests.push(request);
        const attempt = subscriptions.length + 1;
        const live = typeof options.live === 'function' ? options.live(attempt) : (options.live ?? true);
        const subscription = fakeSustainedSubscription(attempt, 60, { live });
        subscriptions.push(subscription);
        return subscription;
      },
    },
  };
  const controller = new MatterController({
    node: { peers: [peer], env: { get: () => [] } } as never,
    log: () => undefined,
    ...(options.budgetMs === undefined ? {} : { subscribeEstablishBudgetMs: options.budgetMs }),
  });
  return { controller, requests, subscriptions };
}

async function handlerOver(controller: MatterController) {
  const emitted: { dataKind: string; payload: Record<string, unknown> }[] = [];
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
  const send = async () =>
    (await handler(
    {
      commandKind: 'matter.cluster.subscribe',
      correlationId: CORRELATION,
      payloadJson: JSON.stringify({
        correlationId: CORRELATION,
        nodeId: NODE_ID.toString(),
        endpointId: 1,
        clusterId: 6,
        minIntervalFloorSeconds: 1,
        maxIntervalCeilingSeconds: 60,
      }),
    } as never,
    new AbortController().signal,
  )) as { success: boolean; errorCode?: string };
  const response = await send();
  return { emitted, registry, response, send };
}

const established = (emitted: { dataKind: string; payload: Record<string, unknown> }[]) =>
  emitted.filter(frame => frame.dataKind === MatterDataKind.SubscriptionEstablished);

afterEach(() => {
  vi.useRealTimers();
});

describe('a cluster subscription that outlives the loss of its peer', () => {
  it('asks matter.js for a sustained subscription', async () => {
    const { controller, requests } = harness();

    await controller.subscribeCluster(NODE_ID, 1, 6, undefined, 1, 60, { onReport: () => undefined });

    expect(requests[0]?.sustain).toBe(true);
  });

  it('refuses a subscribe whose subscription is not live within the budget and ends the attempt', async () => {
    vi.useFakeTimers();
    const { controller, subscriptions } = harness({ live: false, budgetMs: 30_000 });

    const subscribed = controller.subscribeCluster(NODE_ID, 1, 6, undefined, 1, 60, { onReport: () => undefined });
    const refusal = expect(subscribed).rejects.toMatchObject({ name: 'MatterSubscriptionNotLiveError' });
    await vi.advanceTimersByTimeAsync(30_000);

    await refusal;
    expect(subscriptions[0]?.closed()).toBe(true);
  });

  it('answers a subscribe that never went live as peer_unreachable', async () => {
    vi.useFakeTimers();
    const { controller } = harness({ live: false, budgetMs: 30_000 });

    const pending = handlerOver(controller);
    await vi.advanceTimersByTimeAsync(30_000);
    const { response } = await pending;

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('peer_unreachable');
  });

  it('tells the gateway with a new established frame each time the subscription is live again', async () => {
    const { controller, subscriptions } = harness();
    const { emitted } = await handlerOver(controller);
    await new Promise<void>(resolve => setImmediate(resolve));
    expect(established(emitted)).toHaveLength(1);

    subscriptions[0]!.goLost();
    subscriptions[0]!.goLive(41);
    await new Promise<void>(resolve => setImmediate(resolve));

    const frames = established(emitted);
    expect(frames).toHaveLength(2);
    expect(frames[1]!.payload['subscriptionId']).toBe(41);
    expect(frames[1]!.payload['correlationId']).toBe(frames[0]!.payload['correlationId']);
  });

  it('reports the node as re-establishing exactly while its sustained subscription is not live', async () => {
    const { controller, subscriptions } = harness();
    const { registry } = await handlerOver(controller);
    expect(registry.isReestablishing(NODE_ID)).toBe(false);

    subscriptions[0]!.goLost();
    expect(registry.isReestablishing(NODE_ID)).toBe(true);

    subscriptions[0]!.goLive(41);
    expect(registry.isReestablishing(NODE_ID)).toBe(false);
  });

  it('ends the sustained subscription when the node is forgotten', async () => {
    const { controller, subscriptions } = harness();
    const { registry } = await handlerOver(controller);

    await registry.forgetNode(NODE_ID);

    expect(subscriptions[0]?.closed()).toBe(true);
  });

  it('ends every sustained subscription when the registry closes', async () => {
    const { controller, subscriptions } = harness();
    const { registry } = await handlerOver(controller);

    await registry.closeAll();

    expect(subscriptions[0]?.closed()).toBe(true);
  });

  it('does not tell the gateway about a re-establishment once the subscription was superseded', async () => {
    const { controller, subscriptions } = harness();
    const first = await handlerOver(controller);
    await first.registry.forgetNode(NODE_ID);

    subscriptions[0]!.goLive(55);
    await new Promise<void>(resolve => setImmediate(resolve));

    expect(established(first.emitted)).toHaveLength(1);
  });

  it('keeps telling the gateway about the old subscription when a later subscribe is refused', async () => {
    vi.useFakeTimers();
    const { controller, subscriptions } = harness({ live: attempt => attempt === 1, budgetMs: 30_000 });
    const { emitted, send } = await handlerOver(controller);
    await vi.advanceTimersByTimeAsync(0);
    expect(established(emitted)).toHaveLength(1);

    const refused = send();
    await vi.advanceTimersByTimeAsync(30_000);
    expect((await refused).success).toBe(false);
    expect(subscriptions[0]?.closed()).toBe(false);

    subscriptions[0]!.goLost();
    subscriptions[0]!.goLive(77);
    await vi.advanceTimersByTimeAsync(0);

    const frames = established(emitted);
    expect(frames).toHaveLength(2);
    expect(frames[1]!.payload['subscriptionId']).toBe(77);
  });
});
