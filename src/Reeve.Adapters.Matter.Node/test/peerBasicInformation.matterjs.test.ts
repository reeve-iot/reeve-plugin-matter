import '@matter/nodejs';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setFlagsFromString } from 'node:v8';
import { runInNewContext } from 'node:vm';

import { ClientNode, ControllerBehavior, Environment, StorageService } from '@matter/main';
import { NodeId } from '@matter/main/types';
import { FabricAuthority, PeerSet } from '@matter/protocol';
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { createControllerNode } from '../src/matter/controllerNode.js';

const NODE_ID = 0x0102030405060708n;
const READS = 200;

let directory: string;
let environment: Environment;
let node: { close(): Promise<void> } | undefined;
let run = 0;

beforeAll(async () => {
  directory = await mkdtemp(join(tmpdir(), 'reeve-peer-basic-information-'));
});

beforeEach(() => {
  run += 1;
  environment = new Environment(`peer-basic-information-${run}`, Environment.default);
  environment.root.vars.set('storage.path', directory);
  environment.vars.set('storage.path', directory);
});

afterEach(async () => {
  await node?.close().catch(() => undefined);
  node = undefined;
  await Promise.resolve(environment.close(StorageService)).catch(() => undefined);
});

afterAll(async () => {
  await rm(directory, { recursive: true, force: true });
});

async function collectGarbage(): Promise<void> {
  setFlagsFromString('--expose-gc');
  const gc = runInNewContext('gc') as () => void;
  for (let i = 0; i < 3; i++) {
    await new Promise(resolve => setTimeout(resolve, 0));
    gc();
  }
}

async function startPeer() {
  const server = await createControllerNode({ environment, port: 0, log: () => undefined });
  node = server;
  await server.start();
  const authority = await server.env.load(FabricAuthority);
  const fabric = await authority.defaultFabric(await server.act(async agent => {
    await agent.load(ControllerBehavior);
    return agent.get(ControllerBehavior).fabricAuthorityConfig;
  }));
  const address = { fabricIndex: fabric.fabricIndex, nodeId: NodeId(NODE_ID) };
  const client = new ClientNode({
    id: `peer-basic-information-${run}`,
    owner: server,
    commissioning: { peerAddress: address, addresses: [{ type: 'udp', ip: '127.0.0.1', port: 5540 }] },
  } as never);
  client.construction.start();
  await client.construction;

  const peer = server.env.get(PeerSet).get(address);
  expect(peer, 'the controller registered the peer').toBeDefined();
  peer!.protocol = server.protocol;
  expect(peer!.basicInformation, 'the stand-in answers BasicInformation').toBeDefined();
  return { server, peer: peer! };
}

describe('Peer.limits against a real peer', () => {
  it('does not retain one state reference per read', async () => {
    const { peer } = await startPeer();

    const seen: WeakRef<object>[] = [];
    for (let i = 0; i < READS; i++) {
      seen.push(new WeakRef(peer.basicInformation as object));
      void peer.limits;
    }
    await collectGarbage();

    const alive = new Set(seen.map(reference => reference.deref()).filter(state => state !== undefined)).size;
    expect(alive, `${alive} distinct states of ${READS} reads are still referenced`).toBeLessThanOrEqual(1);
  });

  it('still reads the current BasicInformation after the peer reports a change', async () => {
    const { server, peer } = await startPeer();
    expect(peer.basicInformation?.nodeLabel).not.toBe('after');
    expect(peer.limits.caseSessionsPerFabric).not.toBe(9);

    await server.set({
      basicInformation: { nodeLabel: 'after', capabilityMinima: { caseSessionsPerFabric: 9, subscriptionsPerFabric: 9 } },
    });

    expect(peer.basicInformation?.nodeLabel).toBe('after');
    expect(peer.limits.caseSessionsPerFabric).toBe(9);
  });
});
