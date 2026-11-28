import { Environment, ServerNode, Seconds, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.nodeReachability;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

async function commissionedPair() {
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const discriminator = nextDiscriminator(SLOT);
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'reach-dut',
    network: { port: DUT_PORT },
    commissioning: { passcode: PASSCODE, discriminator },
    basicInformation: {
      vendorId: VendorId(0xfff1),
      vendorName: 'Probe',
      productId: 0x8000,
      productName: 'Probe Light',
    },
  });
  await dut.add(OnOffLightDevice, { id: 'light' });
  await dut.start();
  teardown.push({ what: 'the DUT node', close: () => dut.close() });

  const controllerEnv = new Environment('ctrl', Environment.default);
  controllerEnv.vars.set('storage.path', scratch('ctrl'));
  const controllerNode = await createControllerNode({
    environment: controllerEnv,
    port: CONTROLLER_PORT,
    log: () => {},
  });
  await controllerNode.start();
  teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

  const peer = await controllerNode.peers.commission({
    passcode: PASSCODE,
    longDiscriminator: discriminator,
    timeout: Seconds(60),
  });

  return {
    nodeId: BigInt(peer.peerAddress!.nodeId),
    controller: new MatterController({ node: controllerNode, log: () => {} }),
  };
}

describe('node reachability, over a real commissioning', () => {
  let rig: Awaited<ReturnType<typeof commissionedPair>>;

  beforeEach(async () => {
    rig = await commissionedPair();
  });

  it('reports the commissioned peer with at least one address matter.js can reach it at', async () => {
    const { nodeId, controller } = rig;
    const payload = controller.nodeReachability('2026-08-15T09:00:00.000Z');

    const entry = payload.nodes.find(node => node.nodeId === nodeId);
    expect(entry, 'the commissioned peer must appear in the snapshot').toBeDefined();
    expect(entry!.addressCount).toBeGreaterThan(0);
    expect(entry!.timeOfflineMs).toBe(0);
    expect(payload.timestamp).toBe('2026-08-15T09:00:00.000Z');

    expect(controller.holdsNoRoute(nodeId)).toBe(false);
  });
});

describe('node reachability, with nothing commissioned', () => {
  it('says nothing at all about a node that was never commissioned', async () => {
    const controllerEnv = new Environment('ctrl-empty', Environment.default);
    controllerEnv.vars.set('storage.path', scratch('ctrl-empty'));
    const controllerNode = await createControllerNode({
      environment: controllerEnv,
      port: CONTROLLER_PORT,
      log: () => {},
    });
    await controllerNode.start();
    teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

    const controller = new MatterController({ node: controllerNode, log: () => {} });

    expect(controller.nodeReachability('ts').nodes).toEqual([]);
    expect(controller.holdsNoRoute(1311768467294899326n)).toBeUndefined();
  });
});
