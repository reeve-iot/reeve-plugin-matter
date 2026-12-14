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

describe('matter.node.forget with a controller', () => {
  const controllerOf = (forget: (nodeId: bigint) => Promise<void>) => ({ forget }) as never;

  it('answers success with the node id once the controller forgot it', async () => {
    const forgotten: bigint[] = [];
    const controller = controllerOf(async nodeId => void forgotten.push(nodeId));

    const response = await createForgetNodeHandler(() => controller)(forgetCommand, signal);

    expect(response.success).toBe(true);
    expect(forgotten).toEqual([4660n]);
    expect(JSON.parse(response.payloadJson!)).toMatchObject({ correlationId: ID, success: true, nodeId: 4660 });
  });

  it('answers forget_failed with the reason when the controller cannot forget the node', async () => {
    const controller = controllerOf(async () => {
      throw new Error('store failure');
    });

    const response = await createForgetNodeHandler(() => controller)(forgetCommand, signal);

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('forget_failed');
    expect(response.errorMessage).toContain('store failure');
  });

  it('refuses a payload without a node id and does not call the controller', async () => {
    let called = false;
    const controller = controllerOf(async () => {
      called = true;
    });
    const bad = { commandKind: 'matter.node.forget', correlationId: ID, payloadJson: JSON.stringify({ correlationId: ID }) } as never;

    const response = await createForgetNodeHandler(() => controller)(bad, signal);

    expect(response.success).toBe(false);
    expect(called).toBe(false);
  });
});
