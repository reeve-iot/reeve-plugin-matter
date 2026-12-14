import { runInNewContext } from 'node:vm';
import { setFlagsFromString } from 'node:v8';
import { FabricManager } from '@matter/protocol';
import { describe, expect, it, vi } from 'vitest';

import type { EventMarkStore } from '../src/matter/eventMarks.js';
import { createMatterController } from '../src/matter/MatterController.js';
import { SubscriptionRegistry } from '../src/session/handlers/clusterSubscribe.js';

setFlagsFromString('--expose-gc');
const collect = runInNewContext('gc') as () => void;

const NODE_ID = 0x0102030405060708n;
const OTHER_NODE_ID = 9n;

class FakeObservable<T> {
  readonly listeners = new Set<(value: T) => void>();
  on(listener: (value: T) => void): void {
    this.listeners.add(listener);
  }
  off(listener: (value: T) => void): void {
    this.listeners.delete(listener);
  }
  emit(value: T): void {
    for (const listener of [...this.listeners]) listener(value);
  }
}

interface FakePeer {
  peerAddress: { nodeId: bigint };
  behaviors: { has: () => boolean };
  eventsOf: () => { checkedIn: FakeObservable<{ counter: number }> };
  decommission: () => Promise<void>;
  delete: () => Promise<void>;
  readonly ballast: Uint8Array;
}

interface PeerBehaviour {
  readonly decommission?: () => Promise<void>;
  readonly delete?: () => Promise<void>;
}

const MARK = 7n;

function harness() {
  const installed = new FakeObservable<unknown>();
  const deleted = new FakeObservable<unknown>();
  const checkedIn = new FakeObservable<{ counter: number }>();
  const peers: FakePeer[] = [];
  const fabrics = { length: 1, clear: vi.fn(async () => undefined) };
  const node = {
    peers: Object.assign(peers, { clusterInstalled: () => installed, deleted }),
    env: { get: (key: unknown) => (key === FabricManager ? fabrics : undefined) },
  };
  const registry = new SubscriptionRegistry();
  const closedNodes = new Set<bigint>();
  const markValues = new Map<bigint, bigint>([[NODE_ID, MARK], [OTHER_NODE_ID, MARK]]);
  const marks: EventMarkStore = {
    get: id => markValues.get(id),
    set: (id, mark) => markValues.set(id, mark),
    delete: id => markValues.delete(id),
  };

  const drop = (peer: FakePeer): void => {
    const index = peers.indexOf(peer);
    if (index < 0) return;
    peers.splice(index, 1);
    deleted.emit(peer);
  };

  const addPeer = (nodeId: bigint, behaviour: PeerBehaviour = {}): FakePeer => {
    const peer: FakePeer = {
      peerAddress: { nodeId },
      behaviors: { has: () => true },
      eventsOf: () => ({ checkedIn }),
      decommission: behaviour.decommission ?? (async () => drop(peer)),
      delete: behaviour.delete ?? (async () => drop(peer)),
      ballast: new Uint8Array(1024 * 1024),
    };
    peers.push(peer);
    return peer;
  };

  const subscribe = async (peer: FakePeer): Promise<{ closed: () => boolean }> => {
    const nodeId = peer.peerAddress.nodeId;
    const key = SubscriptionRegistry.keyFor(nodeId, 1, 6);
    let closed = false;
    await registry.replace(nodeId, key, { close: async () => { closed = peer.ballast.length > 0; closedNodes.add(nodeId); }, live: () => true }, registry.reserve(nodeId, key));
    return { closed: () => closed };
  };

  const controller = createMatterController({ node: node as never, log: () => {}, eventMarks: marks }, registry);
  controller.watchIcdCheckIns(() => {});
  return { controller, registry, peers, installed, deleted, checkedIn, addPeer, subscribe, drop, closedNodes, marks, markValues, fabrics, node };
}

async function isCollected(ref: WeakRef<object>): Promise<boolean> {
  for (let round = 0; round < 20; round++) {
    await new Promise(resolve => setImmediate(resolve));
    collect();
    if (ref.deref() === undefined) return true;
  }
  return false;
}

describe('a removed peer is collectable', () => {
  it('after decommission, while the controller and its ICD watcher stay alive', async () => {
    const h = harness();
    const ref = await (async () => {
      const peer = h.addPeer(NODE_ID);
      h.installed.emit(peer);
      await h.subscribe(peer);
      expect(h.checkedIn.listeners.size).toBe(1);
      return new WeakRef(peer);
    })();

    await h.controller.decommission(NODE_ID);

    expect(h.checkedIn.listeners.size).toBe(0);
    expect(await isCollected(ref)).toBe(true);
    expect(h.registry.size).toBe(0);
  });

  it('after matter.js removes the peer itself', async () => {
    const h = harness();
    const ref = await (async () => {
      const peer = h.addPeer(NODE_ID);
      h.installed.emit(peer);
      await h.subscribe(peer);
      h.peers.splice(0, 1);
      h.deleted.emit(peer);
      return new WeakRef(peer);
    })();

    expect(await isCollected(ref)).toBe(true);
    expect(h.checkedIn.listeners.size).toBe(0);
    expect(h.registry.size).toBe(0);
  });
});

describe('the controller main.ts builds forgets a removed node in the subscription registry', () => {
  it('closes only that node’s subscriptions after a decommission', async () => {
    const h = harness();
    const removed = await h.subscribe(h.addPeer(NODE_ID));
    const kept = await h.subscribe(h.addPeer(OTHER_NODE_ID));

    await h.controller.decommission(NODE_ID);

    expect(removed.closed()).toBe(true);
    expect(kept.closed()).toBe(false);
    expect(h.registry.size).toBe(1);
  });

  it('closes only that node’s subscriptions when the node is forgotten, without asking the device to remove the fabric', async () => {
    const h = harness();
    const decommission = vi.fn(async () => undefined);
    const removed = await h.subscribe(h.addPeer(NODE_ID, { decommission }));
    const kept = await h.subscribe(h.addPeer(OTHER_NODE_ID));

    await h.controller.forget(NODE_ID);

    expect(decommission).not.toHaveBeenCalled();
    expect(removed.closed()).toBe(true);
    expect(kept.closed()).toBe(false);
    expect(h.peers.map(peer => peer.peerAddress.nodeId)).toEqual([OTHER_NODE_ID]);
    expect(h.registry.size).toBe(1);
  });

  it('refuses to forget a node it does not hold', async () => {
    const h = harness();

    await expect(h.controller.forget(NODE_ID)).rejects.toThrow();
  });

  it('closes every subscription on a fabric reset', async () => {
    const { FabricManager } = await import('@matter/protocol');
    const h = harness();
    const first = await h.subscribe(h.addPeer(NODE_ID));
    const second = await h.subscribe(h.addPeer(OTHER_NODE_ID));
    const fabrics = { length: 1, clear: vi.fn(async () => undefined) };
    const node = { peers: h.peers, env: { get: (key: unknown) => (key === FabricManager ? fabrics : undefined) } };
    const controller = createMatterController({ node: node as never, log: () => {} }, h.registry);

    await controller.resetFabric();

    expect(first.closed()).toBe(true);
    expect(second.closed()).toBe(true);
    expect(h.registry.size).toBe(0);
  });

  it('closes a node’s subscriptions when matter.js removes the peer', async () => {
    const h = harness();
    const peer = h.addPeer(NODE_ID);
    const subscription = await h.subscribe(peer);

    h.peers.splice(0, 1);
    h.deleted.emit(peer);
    await new Promise(resolve => setImmediate(resolve));

    expect(subscription.closed()).toBe(true);
  });
});

describe('what each way a peer can go away releases and keeps', () => {
  const closeController = async (h: ReturnType<typeof harness>): Promise<void> => {
    await h.controller.releasePeers();
    for (const peer of [...h.peers]) h.drop(peer);
  };

  const triggers: readonly {
    readonly name: string;
    readonly run: (h: ReturnType<typeof harness>) => Promise<void>;
    readonly peerBehaviour?: PeerBehaviour;
    readonly released: boolean;
    readonly marksKept: boolean;
  }[] = [
    { name: 'decommission succeeds', run: h => h.controller.decommission(NODE_ID).then(() => undefined), released: true, marksKept: false },
    {
      name: 'decommission and the local delete both fail',
      peerBehaviour: { decommission: async () => { throw new Error('unreachable'); }, delete: async () => { throw new Error('store failure'); } },
      run: h => h.controller.decommission(NODE_ID).then(() => undefined, () => undefined),
      released: false,
      marksKept: true,
    },
    {
      name: 'decommission cannot reach the device but removes it locally',
      peerBehaviour: { decommission: async () => { throw new Error('unreachable'); } },
      run: h => h.controller.decommission(NODE_ID).then(() => undefined),
      released: true,
      marksKept: false,
    },
    { name: 'the fabric is reset', run: h => h.controller.resetFabric().then(() => undefined), released: true, marksKept: false },
    { name: 'matter.js removes the peer', run: async h => h.drop(h.peers[0]!), released: true, marksKept: true },
    { name: 'the controller shuts down and closes its peers', run: closeController, released: true, marksKept: true },
    { name: 'startup fails and the half-built controller is cleaned up', run: closeController, released: true, marksKept: true },
  ];

  it.each(triggers)('$name', async ({ run, peerBehaviour, released, marksKept }) => {
    const h = harness();
    const ref = await (async () => {
      const peer = h.addPeer(NODE_ID, peerBehaviour);
      h.installed.emit(peer);
      await h.subscribe(peer);
      return new WeakRef(peer);
    })();
    expect(h.checkedIn.listeners.size).toBe(1);

    await run(h);
    await new Promise(resolve => setImmediate(resolve));

    expect(h.closedNodes.has(NODE_ID), 'subscriptions closed').toBe(released);
    expect(h.registry.size, 'registry entries').toBe(released ? 0 : 1);
    expect(h.checkedIn.listeners.size, 'ICD listeners').toBe(released ? 0 : 1);
    expect(h.markValues.get(NODE_ID), 'durable event mark').toBe(marksKept ? MARK : undefined);
    if (released) {
      expect(await isCollected(ref), 'peer collectable').toBe(true);
    }
  });

  it('leaves the other nodes of the fabric alone when one node is decommissioned', async () => {
    const h = harness();
    h.installed.emit(h.addPeer(NODE_ID));
    const bystander = h.addPeer(OTHER_NODE_ID);
    h.installed.emit(bystander);
    await h.subscribe(bystander);

    await h.controller.decommission(NODE_ID);

    expect(h.markValues.get(OTHER_NODE_ID)).toBe(MARK);
    expect(h.closedNodes.has(OTHER_NODE_ID)).toBe(false);
    expect(h.checkedIn.listeners.size).toBe(1);
  });
});

describe('a peer whose address matter.js clears before it reports the deletion', () => {
  const dropWithoutAddress = (h: ReturnType<typeof harness>, peer: FakePeer): void => {
    (peer as { peerAddress: unknown }).peerAddress = undefined;
    h.drop(peer);
  };

  it('is still released when it was only ever resolved through peerFor', async () => {
    const h = harness();
    const peer = h.addPeer(NODE_ID);
    await h.subscribe(peer);
    expect(h.controller.peerFor(NODE_ID)).toBe(peer);

    dropWithoutAddress(h, peer);
    await new Promise(resolve => setImmediate(resolve));

    expect(h.closedNodes.has(NODE_ID)).toBe(true);
    expect(h.markValues.get(NODE_ID), 'a removal keeps the durable mark').toBe(MARK);
  });

  it('is still released when it was only ever seen by the ICD check-in watcher', async () => {
    const h = harness();
    const peer = h.addPeer(NODE_ID);
    h.installed.emit(peer);
    expect(h.checkedIn.listeners.size).toBe(1);

    dropWithoutAddress(h, peer);

    expect(h.checkedIn.listeners.size).toBe(0);
  });
});

describe('a fabric reset whose delete of a peer fails', () => {
  it('still forgets that peer, because clearing the fabric removed it from the network', async () => {
    const h = harness();
    const peer = h.addPeer(NODE_ID, { delete: async () => { throw new Error('store failure'); } });
    h.installed.emit(peer);
    await h.subscribe(peer);

    await h.controller.resetFabric();

    expect(h.closedNodes.has(NODE_ID)).toBe(true);
    expect(h.checkedIn.listeners.size).toBe(0);
    expect(h.markValues.get(NODE_ID)).toBeUndefined();
  });
});
