import { describe, expect, it } from 'vitest';

import { MatterController, type IcdCheckIn } from '../src/matter/MatterController.js';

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
  peerAddress: { nodeId: bigint } | undefined;
  behaviors: { has: () => boolean };
  eventsOf: () => { checkedIn: FakeObservable<{ counter: number }> };
  checkedIn: FakeObservable<{ counter: number }>;
}

function peer(nodeId: bigint | undefined, options: { icd?: boolean; throwsOnEvents?: boolean } = {}): FakePeer {
  const checkedIn = new FakeObservable<{ counter: number }>();
  return {
    peerAddress: nodeId === undefined ? undefined : { nodeId },
    behaviors: { has: () => options.icd !== false },
    eventsOf: () => {
      if (options.throwsOnEvents === true) throw new Error('behaviour is not initialised');
      return { checkedIn };
    },
    checkedIn,
  };
}

function controllerOver(peers: FakePeer[]): {
  controller: MatterController;
  installed: FakeObservable<unknown>;
  deleted: FakeObservable<unknown>;
  peers: FakePeer[];
  logs: string[];
} {
  const installed = new FakeObservable<unknown>();
  const deleted = new FakeObservable<unknown>();
  const logs: string[] = [];
  const node = {
    peers: Object.assign(peers, { clusterInstalled: () => installed, deleted }),
  };
  return {
    controller: new MatterController({
      node: node as never,
      log: (level, message) => logs.push(`${level}: ${message}`),
    }),
    installed,
    deleted,
    peers,
    logs,
  };
}

describe('watchIcdCheckIns', () => {
  it('reports a check-in from a peer that already existed at start-up', async () => {
    const existing = peer(0x1122334455667788n);
    const { controller } = controllerOver([existing]);
    const seen: IcdCheckIn[] = [];

    const stop = controller.watchIcdCheckIns(checkIn => seen.push(checkIn));
    existing.checkedIn.emit({ counter: 42 });

    expect(seen).toEqual([{ nodeId: 0x1122334455667788n, icdCounter: 42 }]);
    stop();
  });

  it('picks up a peer that arrives later', async () => {
    const { controller, installed, peers } = controllerOver([]);
    const seen: IcdCheckIn[] = [];
    controller.watchIcdCheckIns(checkIn => seen.push(checkIn));

    const arriving = peer(7n);
    peers.push(arriving);
    installed.emit(arriving);
    arriving.checkedIn.emit({ counter: 1 });

    expect(seen).toEqual([{ nodeId: 7n, icdCounter: 1 }]);
  });

  it('does not attach twice to the same peer', async () => {
    const existing = peer(7n);
    const { controller, installed } = controllerOver([existing]);
    const seen: IcdCheckIn[] = [];
    controller.watchIcdCheckIns(checkIn => seen.push(checkIn));

    installed.emit(existing);
    installed.emit(existing);
    existing.checkedIn.emit({ counter: 3 });

    expect(seen).toHaveLength(1);
  });

  it('ignores an endpoint that is not a peer, and a peer without the ICD behaviour', async () => {
    const notAPeer = peer(undefined);
    const notAnIcd = peer(9n, { icd: false });
    const { controller, installed } = controllerOver([notAnIcd]);
    const seen: IcdCheckIn[] = [];
    controller.watchIcdCheckIns(checkIn => seen.push(checkIn));

    installed.emit(notAPeer);
    notAPeer.checkedIn.emit({ counter: 1 });
    notAnIcd.checkedIn.emit({ counter: 1 });

    expect(seen).toEqual([]);
  });

  it('survives a peer whose behaviour cannot be read', async () => {
    const broken = peer(9n, { throwsOnEvents: true });
    const healthy = peer(10n);
    const { controller, logs } = controllerOver([broken, healthy]);
    const seen: IcdCheckIn[] = [];

    controller.watchIcdCheckIns(checkIn => seen.push(checkIn));
    healthy.checkedIn.emit({ counter: 5 });

    expect(seen).toEqual([{ nodeId: 10n, icdCounter: 5 }]);
    expect(logs.join()).toMatch(/warn:.*ICD check-ins/);
  });

  it('detaches everything, so a check-in after shutdown reports nothing', async () => {
    const existing = peer(7n);
    const { controller, installed } = controllerOver([existing]);
    const seen: IcdCheckIn[] = [];

    const stop = controller.watchIcdCheckIns(checkIn => seen.push(checkIn));
    stop();

    existing.checkedIn.emit({ counter: 1 });
    installed.emit(peer(8n));

    expect(seen).toEqual([]);
    expect(existing.checkedIn.listeners.size).toBe(0);
    expect(installed.listeners.size).toBe(0);
  });

  it('detaches one decommissioned peer while keeping the global watcher alive', async () => {
    const removed = peer(7n);
    const retained = peer(8n);
    const { controller, installed, peers } = controllerOver([removed, retained]);
    const seen: IcdCheckIn[] = [];
    const stop = controller.watchIcdCheckIns(checkIn => seen.push(checkIn));

    await controller.forgetNode(7n);
    peers.splice(peers.indexOf(removed), 1);
    removed.checkedIn.emit({ counter: 1 });
    retained.checkedIn.emit({ counter: 2 });
    installed.emit(removed);

    expect(removed.checkedIn.listeners.size).toBe(0);
    expect(seen).toEqual([{ nodeId: 8n, icdCounter: 2 }]);
    stop();
  });

  it('forgets a peer removed by matter.js and releases its ICD listener', async () => {
    const removed = peer(7n);
    const retained = peer(8n);
    const { controller, deleted } = controllerOver([removed, retained]);
    const seen: IcdCheckIn[] = [];
    controller.watchIcdCheckIns(checkIn => seen.push(checkIn));

    deleted.emit(removed);
    removed.checkedIn.emit({ counter: 1 });
    retained.checkedIn.emit({ counter: 2 });

    expect(removed.checkedIn.listeners.size).toBe(0);
    expect(seen).toEqual([{ nodeId: 8n, icdCounter: 2 }]);
  });
});
