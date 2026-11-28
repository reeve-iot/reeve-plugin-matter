import { describe, expect, it, vi } from 'vitest';
import type { ServerNode } from '@matter/main';

import { closeControllerStorage, startControllerNode } from '../src/matter/controllerLifecycle.js';

describe('controller lifecycle ordering', () => {
  it('narrows stored peers before starting the node', async () => {
    const order: string[] = [];
    const node = { start: async () => { order.push('start'); } } as unknown as ServerNode;
    const narrowPeers = vi.fn(async () => { order.push('narrow'); });

    await startControllerNode(node, narrowPeers);

    expect(narrowPeers).toHaveBeenCalledWith(node);
    expect(order).toEqual(['narrow', 'start']);
  });

  it('closes the store before the manager and DCL service flush', async () => {
    const order: string[] = [];
    const close = (name: string) => async () => { order.push(name); };

    await closeControllerStorage(close('store'), close('manager'), close('DCL'));

    expect(order).toEqual(['store', 'manager', 'DCL']);
  });
});
