import type { ServerNode } from '@matter/main';
import { describe, expect, it, vi } from 'vitest';

import { narrowStoredPeerSubscriptions } from '../src/matter/controllerNode.js';
import { MatterController } from '../src/matter/MatterController.js';

describe('MatterController tells its owner when the fabric composition changed', () => {
  it('reports a device that joined', async () => {
    let reports = 0;
    const controller = new MatterController({ node: fakeNode(() => Promise.resolve(fakePeer())), log: () => {}, onFabricChanged: () => { reports += 1; } });
    await controller.commission(PAIRING_CODE, 60);
    expect(reports).toBe(1);
  });

  it('does not report a device that failed to join', async () => {
    let reports = 0;
    const controller = new MatterController({ node: fakeNode(() => Promise.reject(new Error('no device in pairing mode'))), log: () => {}, onFabricChanged: () => { reports += 1; } });
    await expect(controller.commission(PAIRING_CODE, 60)).rejects.toThrow();
    expect(reports).toBe(0);
  });

  it('commissions successfully even when the report faults', async () => {
    const controller = new MatterController({ node: fakeNode(() => Promise.resolve(fakePeer())), log: () => {}, onFabricChanged: () => { throw new Error('report fault'); } });
    await expect(controller.commission(PAIRING_CODE, 60)).resolves.toMatchObject({ vendorId: 0xfff1 });
  });
});

const PAIRING_CODE = '34970112332';

function fakeNode(commission: (options?: unknown) => Promise<unknown>): ServerNode {
  return {
    peers: {
      commission,
      *[Symbol.iterator]() {
      },
    },
  } as unknown as ServerNode;
}

function fakePeer() {
  return {
    peerAddress: { fabricIndex: 1, nodeId: 0x0102030405060708n },
    state: { commissioning: { vendorId: 0xfff1, productId: 0x8000, deviceType: 0x000f } },
  };
}

describe('MatterController.commission', () => {
  it('primes the peer with a wildcard read, then narrows the matter.js subscription and turns it on', async () => {
    let options: Record<string, unknown> | undefined;
    const writes: Array<Record<string, unknown>> = [];
    const peer = {
      ...fakePeer(),
      setStateOf: async (_behavior: unknown, values: Record<string, unknown>) => {
        writes.push(values);
      },
    };
    const controller = new MatterController({
      node: fakeNode(async supplied => {
        options = supplied as Record<string, unknown>;
        return peer;
      }),
      log: () => {},
    });

    await controller.commission(PAIRING_CODE, 60);

    expect(options).toMatchObject({ autoSubscribe: false });
    expect(options).not.toHaveProperty('defaultSubscription');
    expect(writes).toHaveLength(2);
    expect(writes[0]).toMatchObject({
      defaultSubscription: {
        keepSubscriptions: true,
        attributes: expect.arrayContaining([
          { endpointId: 0, clusterId: 0x0028 },
          { endpointId: 0, clusterId: 0x0046 },
          { endpointId: 0, clusterId: 0x002a },
        ]),
        events: expect.arrayContaining([{ endpointId: 0, clusterId: 0x0028 }]),
      },
    });
    for (const attribute of (writes[0]!.defaultSubscription as { attributes: Array<Record<string, unknown>> }).attributes) {
      expect(attribute).toHaveProperty('endpointId');
      expect(attribute).toHaveProperty('clusterId');
    }
    expect(writes[1]).toEqual({ autoSubscribe: true });
  });

  it('still reports the commissioned peer when the subscription cannot be narrowed', async () => {
    const peer = {
      ...fakePeer(),
      setStateOf: async () => {
        throw new Error('store unavailable');
      },
    };
    const controller = new MatterController({ node: fakeNode(async () => peer), log: () => {} });

    await expect(controller.commission(PAIRING_CODE, 60)).resolves.toMatchObject({ vendorId: 0xfff1 });
  });

  it('narrows the matter.js subscription of every stored peer before the node starts', async () => {
    const writes: Array<Record<string, unknown>> = [];
    const stored = { peerAddress: { nodeId: 1n }, setStateOf: async (_b: unknown, v: Record<string, unknown>) => void writes.push(v) };
    const stub = { peerAddress: undefined, setStateOf: vi.fn() };
    const node = { peers: { *[Symbol.iterator]() { yield stored; yield stub; } } } as unknown as ServerNode;

    await narrowStoredPeerSubscriptions(node);

    expect(writes).toHaveLength(2);
    expect(writes[0]).toMatchObject({ defaultSubscription: { keepSubscriptions: true } });
    expect(writes[1]).toEqual({ autoSubscribe: true });
    expect(stub.setStateOf).not.toHaveBeenCalled();
  });

  it('continues narrowing stored peers when one peer fails', async () => {
    const failed = { peerAddress: { nodeId: 11n }, setStateOf: async () => { throw new Error('unavailable'); } };
    const next = { peerAddress: { nodeId: 12n }, setStateOf: vi.fn(async () => undefined) };
    const node = { peers: { *[Symbol.iterator]() { yield failed; yield next; } } } as unknown as ServerNode;
    const warning = vi.spyOn(console, 'warn').mockImplementation(() => undefined);

    await expect(narrowStoredPeerSubscriptions(node)).resolves.toBeUndefined();

    expect(next.setStateOf).toHaveBeenCalledTimes(2);
    expect(warning).toHaveBeenCalledWith(expect.any(String), expect.objectContaining({ peerId: '11' }));
    warning.mockRestore();
  });

  it('sends fabric removal to the commissioned peer', async () => {
    const peers: Record<string, unknown>[] = [];
    const decommission = vi.fn(async () => { peers.splice(0, 1); });
    const peer = { ...fakePeer(), id: 'peer', decommission, delete: vi.fn(async () => { peers.splice(0, 1); }) };
    peers.push(peer);
    const forgotten: bigint[] = [];
    const node = {
      peers: {
        [Symbol.iterator]: () => peers[Symbol.iterator]() as never,
      },
    } as unknown as ServerNode;
    const controller = new MatterController({ node, log: () => {}, onPeerReleased: id => { forgotten.push(id); } });

    await expect(controller.decommission(0x0102030405060708n)).resolves.toEqual({ confirmed: true });

    expect(decommission).toHaveBeenCalledOnce();
    expect(forgotten).toEqual([0x0102030405060708n]);
  });

  it('keeps state when both device and local decommission fail', async () => {
    const peer = { ...fakePeer(), decommission: async () => { throw new Error('unreachable'); }, delete: async () => { throw new Error('store failure'); } };
    const forgotten: bigint[] = [];
    const node = { peers: { *[Symbol.iterator]() { yield peer; } } } as unknown as ServerNode;
    const controller = new MatterController({ node, log: () => {}, onPeerReleased: id => { forgotten.push(id); } });

    await expect(controller.decommission(0x0102030405060708n)).rejects.toThrow('store failure');
    expect(forgotten).toEqual([]);
  });


  it('forgets each peer removed by a fabric reset', async () => {
    const { FabricManager } = await import('@matter/protocol');
    const peers: Record<string, unknown>[] = [];
    const peer = { ...fakePeer(), delete: async () => { peers.splice(0, 1); } };
    peers.push(peer);
    const fabrics = { length: 1, clear: vi.fn(async () => undefined) };
    const forgotten: bigint[] = [];
    const node = {
      peers: { [Symbol.iterator]: () => peers[Symbol.iterator]() as never },
      env: { get: (key: unknown) => key === FabricManager ? fabrics : undefined },
    } as unknown as ServerNode;
    const controller = new MatterController({ node, log: () => {}, onPeerReleased: id => { forgotten.push(id); } });

    await expect(controller.resetFabric()).resolves.toEqual({ peersRemoved: 1, fabricsRemoved: 1 });
    expect(forgotten).toEqual([0x0102030405060708n]);
    expect(fabrics.clear).toHaveBeenCalledOnce();
  });

  it('stops the BLE scan when the commissioning fails', async () => {
    const stops: number[] = [];
    const controller = new MatterController({
      node: fakeNode(() => Promise.reject(new Error('no device in pairing mode'))),
      log: () => {},
      stopBleScan: async () => {
        stops.push(1);
      },
    });

    await expect(controller.commission(PAIRING_CODE, 60)).rejects.toThrow('no device in pairing mode');

    expect(stops).toHaveLength(1);
  });

  it('reports the commissioning failure, not a failure to stop the scan', async () => {
    const controller = new MatterController({
      node: fakeNode(() => Promise.reject(new Error('no device in pairing mode'))),
      log: () => {},
      stopBleScan: () => Promise.reject(new Error('the radio is gone')),
    });

    await expect(controller.commission(PAIRING_CODE, 60)).rejects.toThrow('no device in pairing mode');
  });

  it('stops the BLE scan when the commissioning succeeds', async () => {
    const stops: number[] = [];
    const controller = new MatterController({
      node: fakeNode(() => Promise.resolve(fakePeer())),
      log: () => {},
      stopBleScan: async () => {
        stops.push(1);
      },
    });

    await controller.commission(PAIRING_CODE, 60);

    expect(stops).toHaveLength(1);
  });
});

describe('MatterController.commission when the caller stops it', () => {
  function stoppableAttempt() {
    let stops = 0;
    let end!: (error: Error) => void;
    const settled = new Promise((_resolve, reject) => (end = reject));
    const attempt = Object.assign(settled, {
      stop: () => {
        stops += 1;
        end(new Error('No device could be commissioned'));
      },
    });
    return { attempt, stops: () => stops };
  }

  it('stops the discovery, so matter.js can drop a half-open session, and reports the failure', async () => {
    const { attempt, stops } = stoppableAttempt();
    const controller = new MatterController({ node: fakeNode(() => attempt), log: () => {} });
    const abort = new AbortController();

    const pending = controller.commission(PAIRING_CODE, 180, {}, {}, abort.signal);
    abort.abort();

    await expect(pending).rejects.toThrow('No device could be commissioned');
    expect(stops()).toBe(1);
  });

  it('does not start a pairing for a signal that is already aborted', async () => {
    let started = 0;
    const controller = new MatterController({
      node: fakeNode(() => {
        started += 1;
        return Promise.resolve(fakePeer());
      }),
      log: () => {},
    });

    await expect(controller.commission(PAIRING_CODE, 180, {}, {}, AbortSignal.abort())).rejects.toThrow();
    expect(started).toBe(0);
  });

  it('leaves a pairing alone once it has finished, however late the signal fires', async () => {
    const { attempt, stops } = stoppableAttempt();
    const done = Object.assign(Promise.resolve(fakePeer()), { stop: attempt.stop });
    const controller = new MatterController({ node: fakeNode(() => done), log: () => {} });
    const abort = new AbortController();

    await controller.commission(PAIRING_CODE, 180, {}, {}, abort.signal);
    abort.abort();

    expect(stops()).toBe(0);
  });
});

describe('MatterController.commissionByAddress when the caller stops it', () => {
  function nodeWithStub(commissioned: { aborts: number; passed: AbortSignal | undefined }) {
    const stub = {
      ...fakePeer(),
      commission: (options: { abort?: AbortSignal }) =>
        new Promise((_resolve, reject) => {
          commissioned.passed = options.abort;
          options.abort?.addEventListener('abort', () => {
            commissioned.aborts += 1;
            reject(new Error('aborted'));
          });
        }),
    };
    return { peers: { forDescriptor: async () => stub, *[Symbol.iterator]() {} } } as unknown as ServerNode;
  }

  it('hands the signal to matter.js, which aborts the attempt', async () => {
    const seen = { aborts: 0, passed: undefined as AbortSignal | undefined };
    const controller = new MatterController({ node: nodeWithStub(seen), log: () => {} });
    const abort = new AbortController();

    const pending = controller.commissionByAddress('192.0.2.7', 5540, 20202021, undefined, 60, abort.signal);
    await new Promise(resolve => setImmediate(resolve));
    abort.abort();

    await expect(pending).rejects.toThrow('aborted');
    expect(seen.aborts).toBe(1);
  });

  it('does not start for a signal that is already aborted', async () => {
    const seen = { aborts: 0, passed: undefined as AbortSignal | undefined };
    const controller = new MatterController({ node: nodeWithStub(seen), log: () => {} });

    await expect(controller.commissionByAddress('192.0.2.7', 5540, 20202021, undefined, 60, AbortSignal.abort())).rejects.toThrow();
    expect(seen.passed).toBeUndefined();
  });
});
