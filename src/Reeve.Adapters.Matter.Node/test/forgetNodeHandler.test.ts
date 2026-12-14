import { describe, expect, it } from 'vitest';

import { createMatterController } from '../src/matter/MatterController.js';
import { SubscriptionRegistry } from '../src/session/handlers/clusterSubscribe.js';
import { createForgetNodeHandler } from '../src/session/handlers/commissioning.js';

const ID = '00000000-0000-4000-8000-000000000009';
const signal = new AbortController().signal;

const forgetCommand = {
  commandKind: 'matter.node.forget',
  correlationId: ID,
  payloadJson: JSON.stringify({ correlationId: ID, nodeId: '4660' }),
} as never;

describe('matter.node.forget', () => {
  it('answers unknown_node for a node the controller does not hold', async () => {
    const node = { peers: [], env: { get: () => undefined } };
    const controller = createMatterController({ node: node as never, log: () => {} }, new SubscriptionRegistry());

    const response = await createForgetNodeHandler(() => controller)(forgetCommand, signal);

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('unknown_node');
  });

  it('answers not_ready while there is no controller yet', async () => {
    const response = await createForgetNodeHandler(() => undefined)(forgetCommand, signal);

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('not_ready');
  });
});
