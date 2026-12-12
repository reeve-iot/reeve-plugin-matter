import { describe, expect, it } from 'vitest';

import { SubscriptionRegistry } from '../src/session/handlers/clusterSubscribe.js';

const NODE = 7n;
const OTHER_NODE = 8n;

async function hold(registry: SubscriptionRegistry, nodeId: bigint, endpointId: number, live: (() => boolean) | undefined): Promise<void> {
  const key = SubscriptionRegistry.keyFor(nodeId, endpointId, 6);
  await registry.replace(nodeId, key, { close: async () => {}, ...(live === undefined ? {} : { live }) }, registry.reserve(nodeId, key));
}

describe('a node whose sustained subscription is not live', () => {
  it('is re-establishing as soon as one of its subscriptions is not live', async () => {
    const registry = new SubscriptionRegistry();
    let live = true;
    await hold(registry, NODE, 1, () => true);
    await hold(registry, NODE, 2, () => live);
    expect(registry.isReestablishing(NODE)).toBe(false);
    live = false;
    expect(registry.isReestablishing(NODE)).toBe(true);
    live = true;
    expect(registry.isReestablishing(NODE)).toBe(false);
  });

  it('is not confused with another node or with a subscription that reports no liveness', async () => {
    const registry = new SubscriptionRegistry();
    await hold(registry, OTHER_NODE, 1, () => false);
    await hold(registry, NODE, 1, undefined);
    expect(registry.isReestablishing(NODE)).toBe(false);
    expect(registry.isReestablishing(OTHER_NODE)).toBe(true);
  });
});
