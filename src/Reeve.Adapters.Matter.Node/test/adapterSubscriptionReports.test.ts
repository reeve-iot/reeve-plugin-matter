import { describe, expect, it, vi } from 'vitest';
import type { ServerNode } from '@matter/main';

import { MatterController } from '../src/matter/MatterController.js';

import { fakeSustainedSubscription } from './support/fakeSustainedSubscription.js';

describe('adapter peer subscriptions', () => {
  it('delivers repeated reports through one adapter subscription', async () => {
    const updates: Array<(data: AsyncIterable<unknown>) => Promise<void>> = [];
    const subscribe = vi.fn(async (options: { updated: (data: AsyncIterable<unknown>) => Promise<void> }) => {
      updates.push(options.updated);
      return fakeSustainedSubscription(updates.length, 30);
    });
    const peer = {
      peerAddress: { nodeId: 42n },
      behaviors: { has: () => false },
      interaction: { subscribe },
    };
    const controller = new MatterController({
      node: { peers: { *[Symbol.iterator]() { yield peer; } } } as unknown as ServerNode,
      log: () => undefined,
    });
    const onReport = vi.fn();

    await controller.subscribeCluster(42n, 1, 6, undefined, 1, 30, { onReport });
    const report = {
      kind: 'attr-value',
      path: { endpointId: 1, clusterId: 6, attributeId: 0 },
      value: true,
    };
    await updates[0]!((async function* () { yield (async function* () { yield report; })(); })());
    await updates[0]!((async function* () { yield (async function* () { yield { ...report, value: false }; })(); })());

    expect(subscribe).toHaveBeenCalledOnce();
    expect(onReport).toHaveBeenCalledTimes(2);
    expect(onReport.mock.calls[0]![0]).toMatchObject({ endpointId: 1, clusterId: 6, attributeId: 0 });
  });
});
