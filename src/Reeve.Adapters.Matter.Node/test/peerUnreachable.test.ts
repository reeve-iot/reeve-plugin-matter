import { AbortedError } from '@matter/general';
import { PeerUnreachableError } from '@matter/protocol';
import { describe, expect, it } from 'vitest';

import { MatterController } from '../src/matter/MatterController.js';
import { findPeerUnreachable } from '../src/matter/errors.js';
import type { OtaFacade } from '../src/matter/softwareUpdate.js';
import { safeMessage } from '../src/session/handlers/common.js';
import { createDecommissionHandler } from '../src/session/handlers/commissioning.js';
import { createOtaCheckHandler } from '../src/session/handlers/ota.js';
import { holdsNoRoute } from '../src/matter/nodeReachability.js';
import { createClusterInvokeHandler } from '../src/session/handlers/clusterInvoke.js';
import { createClusterReadHandler } from '../src/session/handlers/clusterRead.js';
import { SubscriptionRegistry, createClusterSubscribeHandler } from '../src/session/handlers/clusterSubscribe.js';
import { createClusterWriteHandler } from '../src/session/handlers/clusterWrite.js';

const ID = '00000000-0000-4000-8000-000000000009';
const NODE = '4660';
const signal = new AbortController().signal;

function unreachable(): Error {
  return new AbortedError('Operation aborted', { cause: new PeerUnreachableError(90_000 as never) });
}

function command(kind: string, extra: Record<string, unknown>) {
  const payload = { correlationId: ID, nodeId: NODE, endpointId: 1, clusterId: 6, ...extra };
  return { commandKind: kind, correlationId: ID, payloadJson: JSON.stringify(payload) } as never;
}

function failing(error: Error): MatterController {
  const reject = async (): Promise<never> => {
    throw error;
  };
  return {
    readCluster: reject,
    writeAttribute: reject,
    invokeCommand: reject,
    subscribeCluster: reject,
    holdsNoRoute: () => false,
  } as unknown as MatterController;
}

async function everyOp(error: Error) {
  const controller = failing(error);
  const get = () => controller;
  const subscribe = createClusterSubscribeHandler(
    { getController: get, emitData: async () => true, log: () => undefined },
    new SubscriptionRegistry(),
  );
  return {
    read: await createClusterReadHandler(get)(command('matter.cluster.read', {}), signal),
    write: await createClusterWriteHandler(get)(
      command('matter.cluster.write', { attributeId: 0, valueJson: 'true' }),
      signal,
    ),
    invoke: await createClusterInvokeHandler(get)(
      command('matter.cluster.invoke', { commandId: 1, commandJson: '{}' }),
      signal,
    ),
    subscribe: await subscribe(command('matter.cluster.subscribe', {}), signal),
  };
}

describe('findPeerUnreachable', () => {
  it('finds the cause under matter.js\'s abort wrapper, and through an aggregate', () => {
    expect(findPeerUnreachable(unreachable())).toBeInstanceOf(PeerUnreachableError);
    expect(findPeerUnreachable(new AggregateError([new Error('x'), unreachable()]))).toBeDefined();
  });

  it('finds nothing in an abort with another cause, or in a cycle', () => {
    expect(findPeerUnreachable(new AbortedError('Operation aborted'))).toBeUndefined();
    const loop = new Error('loop');
    (loop as { cause?: unknown }).cause = loop;
    expect(findPeerUnreachable(loop)).toBeUndefined();
  });
});

describe('an unreachable peer', () => {
  it('is peer_unreachable on read, write, invoke and subscribe, with the cause as the message', async () => {
    const responses = await everyOp(unreachable());
    for (const [op, response] of Object.entries(responses)) {
      expect(response.success, op).toBe(false);
      expect(response.errorCode, op).toBe('peer_unreachable');
      expect(response.errorMessage, op).toMatch(/unreachable/i);
      expect(response.errorMessage, op).not.toBe('Operation aborted');
    }
  });

  it('keeps the op\'s own code for an abort that is not an unreachable peer', async () => {
    const responses = await everyOp(new AbortedError('Operation aborted'));
    expect(responses.read.errorCode).toBe('read_failed');
    expect(responses.write.errorCode).toBe('write_failed');
    expect(responses.invoke.errorCode).toBe('invoke_failed');
    expect(responses.subscribe.errorCode).toBe('subscribe_failed');
  });
});

describe('holdsNoRoute', () => {
  const peer = (hasSession: boolean, addresses: number, isReachable: boolean) => ({
    hasSession,
    service: { addresses: { size: addresses }, status: { isReachable } },
  });

  it('is false for a node with a live session even when its mDNS cache has expired', () => {
    expect(holdsNoRoute(peer(true, 0, false))).toBe(false);
  });

  it('is false while an address is held or the service is reachable', () => {
    expect(holdsNoRoute(peer(false, 1, true))).toBe(false);
    expect(holdsNoRoute(peer(false, 0, true))).toBe(false);
  });

  it('is true with no session, no address and no reachable service', () => {
    expect(holdsNoRoute(peer(false, 0, false))).toBe(true);
  });
});

describe('a subscribe to a node matter.js has no route to', () => {
  async function subscribeWith(holdsNoRoute: boolean) {
    const warnings: string[] = [];
    let attempts = 0;
    const controller = {
      subscribeCluster: async (): Promise<never> => {
        attempts += 1;
        throw new Error('boom');
      },
      holdsNoRoute: () => holdsNoRoute,
    } as unknown as MatterController;
    const handler = createClusterSubscribeHandler(
      {
        getController: () => controller,
        emitData: async () => true,
        log: (level, message) => {
          if (level === 'warn') warnings.push(message);
        },
      },
      new SubscriptionRegistry(),
    );
    const response = await handler(command('matter.cluster.subscribe', {}), signal);
    return { response, attempts, warnings: warnings.filter(message => message.includes('no route')) };
  }

  it('is refused as peer_unreachable without asking matter.js, so it never holds the client loop', async () => {
    const { response, attempts, warnings } = await subscribeWith(true);
    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('peer_unreachable');
    expect(attempts).toBe(0);
    expect(warnings).toHaveLength(1);
  });

  it('is attempted for a node that has a route, even one that is not live yet', async () => {
    const { response, attempts, warnings } = await subscribeWith(false);
    expect(attempts).toBe(1);
    expect(response.errorCode).toBe('subscribe_failed');
    expect(warnings).toEqual([]);
  });
});

describe('the controller lookup behind the subscribe refusal', () => {
  function controllerOver(...peers: unknown[]): MatterController {
    const controller = Object.create(MatterController.prototype) as MatterController;
    Object.assign(controller, { node: { env: { get: () => peers } } });
    return controller;
  }
  const peer = (nodeId: bigint, hasSession: boolean, addresses: number) => ({
    address: { nodeId },
    hasSession,
    service: { addresses: { size: addresses }, status: { isReachable: false } },
  });

  it('answers for the peer asked about, and undefined for a node that is no peer', () => {
    const controller = controllerOver(peer(1n, true, 0), peer(2n, false, 0));
    expect(controller.holdsNoRoute(1n)).toBe(false);
    expect(controller.holdsNoRoute(2n)).toBe(true);
    expect(controller.holdsNoRoute(3n)).toBeUndefined();
  });
});

describe('safeMessage', () => {
  it('replaces a bare abort with the unreachable peer\'s text, and no other error\'s cause', () => {
    expect(safeMessage(unreachable(), 'x')).toMatch(/unreachable/i);
    const other = new Error('outer', { cause: new PeerUnreachableError(90_000 as never) });
    expect(safeMessage(other, 'x')).toBe('outer');
  });
});

describe('the other ops that talk to a node', () => {
  it('report decommissioning an unreachable peer as peer_unreachable', async () => {
    const controller = {
      decommission: async () => {
        throw unreachable();
      },
    } as unknown as MatterController;
    const response = await createDecommissionHandler(() => controller)(
      command('matter.commissioning.decommission', {}),
      signal,
    );
    expect(response.errorCode).toBe('peer_unreachable');
  });

  it('report an OTA check against an unreachable peer as peer_unreachable', async () => {
    const facade = {
      check: async () => {
        throw unreachable();
      },
    } as unknown as OtaFacade;
    const handler = createOtaCheckHandler(() => facade, {
      reachDcl: async () => true,
      freeImageBytes: async () => 1024 * 1024 * 1024,
      imagePath: () => '/var/lib/probe-images',
    });
    const response = await handler(command('matter.ota.check', { nodeId: 7 }), signal);
    expect(response.errorCode).toBe('peer_unreachable');
  });
});
