import '@matter/nodejs';
import { mkdir, mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { ClientNode, ControllerBehavior, Environment, StorageService } from '@matter/main';
import { FabricAuthority } from '@matter/protocol';
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';

import { createControllerNode } from '../src/matter/controllerNode.js';
import { MatterController } from '../src/matter/MatterController.js';
import { createEventMarkStore } from '../src/matter/eventMarks.js';

const NODE_ID = 0x0102030405060708n;
const MARK = 7n;

let directory: string;
let environment: Environment;
let node: { close(): Promise<void> } | undefined;
let run = 0;

beforeAll(async () => {
  directory = await mkdtemp(join(tmpdir(), 'reeve-peer-close-'));
});

afterAll(async () => {
  await rm(directory, { recursive: true, force: true });
});

beforeEach(async () => {
  run += 1;
  await mkdir(directory, { recursive: true });
  environment = new Environment(`peer-close-${run}`, Environment.default);
  environment.root.vars.set('storage.path', directory);
  environment.vars.set('storage.path', directory);
});

afterEach(async () => {
  await node?.close().catch(() => undefined);
  node = undefined;
  await Promise.resolve(environment.close(StorageService)).catch(() => undefined);
});

const settle = (): Promise<void> => new Promise(resolve => setTimeout(resolve, 150));

async function marksOnDisk(): Promise<Record<string, string>> {
  const file = join(directory, `marks-${run}`, 'reeve-event-marks.forwarded');
  return JSON.parse(JSON.parse(await readFile(file, 'utf8')) as string) as Record<string, string>;
}

async function startController() {
  const storage = await environment.get(StorageService).open(`marks-${run}`);
  const marks = await createEventMarkStore(storage, () => undefined);
  marks.set(NODE_ID, MARK);

  const server = await createControllerNode({ environment, port: 0, log: () => undefined });
  node = server;
  await server.start();
  const authority = await server.env.load(FabricAuthority);
  const fabric = await authority.defaultFabric(await server.act(async agent => {
    await agent.load(ControllerBehavior);
    return agent.get(ControllerBehavior).fabricAuthorityConfig;
  }));
  const peer = new ClientNode({
    id: `peer-${run}`,
    owner: server,
    commissioning: { peerAddress: { fabricIndex: fabric.fabricIndex, nodeId: NODE_ID } },
  } as never);
  peer.construction.start();
  await peer.construction;

  const released: bigint[] = [];
  const deleted: unknown[] = [];
  server.peers.deleted.on(removed => {
    if (removed === peer) deleted.push(removed);
  });
  const controller = new MatterController({
    node: server,
    log: () => undefined,
    eventMarks: marks,
    onPeerReleased: id => {
      released.push(id);
    },
    decommissionReachBudgetMs: 500,
  });
  expect(controller.peerCount()).toBe(1);
  return { server, peer, controller, released, deleted, marks, storage };
}

describe('a real matter.js peer that goes away', () => {
  it('closing the server node emits peers.deleted and releases the peer, yet the marks on disk survive', async () => {
    const { server, controller, released, deleted, marks, storage } = await startController();

    await controller.releasePeers();
    await server.close();
    await settle();
    await marks.close?.();
    await storage.close();

    expect(deleted, 'matter.js reports a closed peer as deleted').toHaveLength(1);
    expect(released).toContain(NODE_ID);
    expect(await marksOnDisk()).toEqual({ [String(NODE_ID)]: String(MARK) });
  });

  it('the deleted observer alone releases a closed peer and keeps the marks', async () => {
    const { server, released, deleted, marks, storage } = await startController();

    await server.close();
    await settle();
    await marks.close?.();
    await storage.close();

    expect(deleted).toHaveLength(1);
    expect(released).toContain(NODE_ID);
    expect(await marksOnDisk()).toEqual({ [String(NODE_ID)]: String(MARK) });
  });

  it('removing the peer emits the same event, although matter.js has cleared its address by then', async () => {
    const { server, peer, released, deleted, marks, storage } = await startController();

    await peer.delete();
    await settle();
    await server.close();
    await marks.close?.();
    await storage.close();

    expect(deleted).toHaveLength(1);
    expect(released).toContain(NODE_ID);
    expect(await marksOnDisk()).toEqual({ [String(NODE_ID)]: String(MARK) });
  });

  it('a fabric reset releases the peer and deletes its marks', async () => {
    const { server, controller, released, marks, storage } = await startController();

    await controller.resetFabric();
    await server.close();
    await marks.close?.();
    await storage.close();

    expect(released).toContain(NODE_ID);
    await vi.waitFor(async () => expect(await marksOnDisk()).toEqual({}));
  });

  it('a decommission of a device that cannot be reached removes it locally and deletes its marks', async () => {
    const { server, controller, released, marks, storage } = await startController();

    await expect(controller.decommission(NODE_ID)).resolves.toMatchObject({ confirmed: false });
    await server.close();
    await marks.close?.();
    await storage.close();

    expect(released).toContain(NODE_ID);
    await vi.waitFor(async () => expect(await marksOnDisk()).toEqual({}));
  });
});
