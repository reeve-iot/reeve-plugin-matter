import { describe, expect, it } from 'vitest';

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

function harness(options: { live?: boolean; budgetMs?: number } = {}) {
  const requests: SubscribeRequest[] = [];
  const subscriptions: FakeSustainedSubscription[] = [];
  const peer = {
    peerAddress: { nodeId: NODE_ID },
    behaviors: { has: () => false },
    interaction: {
      subscribe: async (request: SubscribeRequest) => {
        requests.push(request);
        const subscription = fakeSustainedSubscription(subscriptions.length + 1, 60, { live: options.live ?? true });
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
  const response = (await handler(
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
  return { emitted, registry, response };
}

const established = (emitted: { dataKind: string; payload: Record<string, unknown> }[]) =>
  emitted.filter(frame => frame.dataKind === MatterDataKind.SubscriptionEstablished);

describe('a cluster subscription that outlives the loss of its peer', () => {
  it('asks matter.js for a sustained subscription', async () => {
    const { controller, requests } = harness();

    await controller.subscribeCluster(NODE_ID, 1, 6, undefined, 1, 60, { onReport: () => undefined });

    expect(requests[0]?.sustain).toBe(true);
  });

  it('refuses a subscribe whose subscription is not live within the budget and ends the attempt', async () => {
    const { controller, subscriptions } = harness({ live: false, budgetMs: 1 });

    const subscribed = controller.subscribeCluster(NODE_ID, 1, 6, undefined, 1, 60, { onReport: () => undefined });

    await expect(subscribed).rejects.toMatchObject({ name: 'MatterSubscriptionNotLiveError' });
    expect(subscriptions[0]?.closed()).toBe(true);
  });

  it('answers a subscribe that never went live as peer_unreachable', async () => {
    const { controller } = harness({ live: false, budgetMs: 1 });

    const { response } = await handlerOver(controller);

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
});
