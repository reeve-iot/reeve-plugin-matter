import { ControllerBehavior, Environment, ServerNode, Seconds, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { afterEach, describe, expect, it } from 'vitest';

import {
  REEVE_ADMIN_NODE_ID,
  REEVE_ADMIN_VENDOR_ID,
  REEVE_FABRIC_ID,
  REEVE_FABRIC_LABEL,
  assertControllerIdentity,
  createControllerNode,
  readControllerFabrics,
  summariseFabrics,
} from '../../src/matter/controllerNode.js';
import { MatterController } from '../../src/matter/MatterController.js';

import { E2E_DISCRIMINATOR_SLOTS, suiteDiscriminator } from './discriminators.js';
import { fabricCount } from './fabricCount.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const DISCRIMINATOR = suiteDiscriminator(E2E_DISCRIMINATOR_SLOTS.controllerIdentity);
const RESTORE_DISCRIMINATOR = suiteDiscriminator(E2E_DISCRIMINATOR_SLOTS.controllerIdentityRestore);
const FRESH_DISCRIMINATOR = suiteDiscriminator(E2E_DISCRIMINATOR_SLOTS.controllerIdentityFresh);
const NODEID_DISCRIMINATOR = suiteDiscriminator(E2E_DISCRIMINATOR_SLOTS.controllerIdentityNodeId);
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

describe('controller identity, over a real commissioning', () => {
  it('pins adminNodeId, vendorId, fabricId and label into the FABRIC, not just into the behavior state', async () => {
    const dutEnv = new Environment('dut', Environment.default);
    dutEnv.vars.set('storage.path', scratch('dut'));
    const dut = await ServerNode.create({
      environment: dutEnv,
      id: 'identity-dut',
      network: { port: DUT_PORT },
      commissioning: { passcode: PASSCODE, discriminator: DISCRIMINATOR },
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
    const controller = await createControllerNode({
      environment: controllerEnv,
      port: CONTROLLER_PORT,
      log: () => {},
    });
    await controller.start();
    teardown.push({ what: 'the controller node', close: () => controller.close() });

    expect(await readControllerFabrics(controller)).toEqual([]);
    expect(() => assertControllerIdentity([], () => {})).not.toThrow();

    await controller.peers.commission({
      passcode: PASSCODE,
      longDiscriminator: DISCRIMINATOR,
      timeout: Seconds(60),
    });

    const fabrics = await readControllerFabrics(controller);
    expect(fabrics).toHaveLength(1);
    expect(fabrics[0]!.rootNodeId).toBe(REEVE_ADMIN_NODE_ID);
    expect(fabrics[0]!.rootVendorId).toBe(REEVE_ADMIN_VENDOR_ID);
    expect(fabrics[0]!.fabricId).toBe(REEVE_FABRIC_ID);
    expect(fabrics[0]!.label).toBe(REEVE_FABRIC_LABEL);

    expect(() => assertControllerIdentity(fabrics, () => {})).not.toThrow();
  }, 90_000);

  it('identifies a fabric by globalId — restored keeps it, a fresh store does not', async () => {
    const store = scratch('restore-ctrl');

    const makeDut = async (name: string, discriminator: number): Promise<void> => {
      const env = new Environment(name, Environment.default);
      env.vars.set('storage.path', scratch(name));
      const dut = await ServerNode.create({
        environment: env,
        id: name,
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
    };

    const openController = async (name: string, path: string): Promise<ServerNode> => {
      const env = new Environment(name, Environment.default);
      env.vars.set('storage.path', path);
      const node = await createControllerNode({ environment: env, port: CONTROLLER_PORT, log: () => {} });
      await node.start();
      return node;
    };

    await makeDut('restore-dut', RESTORE_DISCRIMINATOR);

    const first = await openController('restore-ctrl-a', store);
    teardown.push({ what: 'the first controller', close: () => first.close() });
    await first.peers.commission({
      passcode: PASSCODE,
      longDiscriminator: RESTORE_DISCRIMINATOR,
      timeout: Seconds(60),
    });
    const before = (await readControllerFabrics(first))[0]!;
    expect(before.globalId).toMatch(/^[0-9a-f]{16}$/);
    expect([...first.peers]).toHaveLength(1);

    await first.close();

    const again = await openController('restore-ctrl-b', store);
    teardown.push({ what: 'the restored controller', close: () => again.close() });
    const restored = (await readControllerFabrics(again))[0]!;
    expect(restored.globalId).toBe(before.globalId);
    expect(restored.operationalNodeId).toBe(before.operationalNodeId);
    expect([...again.peers]).toHaveLength(1);
    await again.close();

    await makeDut('fresh-dut', FRESH_DISCRIMINATOR);
    const fresh = await openController('fresh-ctrl', scratch('fresh-ctrl'));
    teardown.push({ what: 'the fresh controller', close: () => fresh.close() });
    await fresh.peers.commission({
      passcode: PASSCODE,
      longDiscriminator: FRESH_DISCRIMINATOR,
      timeout: Seconds(60),
    });
    const other = (await readControllerFabrics(fresh))[0]!;

    expect(other.rootNodeId).toBe(before.rootNodeId);
    expect(other.rootVendorId).toBe(before.rootVendorId);
    expect(other.fabricId).toBe(before.fabricId);
    expect(other.operationalNodeId).toBe(before.operationalNodeId);
    expect(other.operationalNodeId).toBe(REEVE_ADMIN_NODE_ID);
    expect(other.globalId).not.toBe(before.globalId);
    expect(summariseFabrics([other])).toEqual({ globalId: other.globalId, fabrics: 1 });
  }, 180_000);

  it('counts commissioned peers only — a commissionable entry is not a device on the fabric', async () => {
    const store = scratch('peercount-ctrl');
    const env = new Environment('peercount', Environment.default);
    env.vars.set('storage.path', store);
    const node = await createControllerNode({ environment: env, port: CONTROLLER_PORT, log: () => {} });
    await node.start();
    teardown.push({ what: 'the controller node', close: () => node.close() });
    const controller = new MatterController({ node, log: () => {}, attestationMode: 'test' });

    expect(controller.peerCount()).toBe(0);

    await node.peers.forDescriptor({
      addresses: [{ type: 'udp', ip: '127.0.0.1', port: 55555 }],
    } as never);

    expect([...node.peers].length).toBeGreaterThan(0);
    expect(fabricCount(controller)).toBe(0);
    expect(controller.peerCount()).toBe(0);
  }, 60_000);

  it('leaves no peer behind when commissioning fails', async () => {
    const store = scratch('failed-commission');
    const env = new Environment('failed-commission', Environment.default);
    env.vars.set('storage.path', store);
    const node = await createControllerNode({ environment: env, port: CONTROLLER_PORT, log: () => {} });
    await node.start();
    teardown.push({ what: 'the controller node', close: () => node.close() });
    const controller = new MatterController({ node, log: () => {}, attestationMode: 'test' });

    await expect(
      controller.commissionByAddress('127.0.0.1', 55555, PASSCODE, undefined, 5),
    ).rejects.toThrow();

    expect([...node.peers]).toHaveLength(0);
    expect(controller.peerCount()).toBe(0);
  }, 60_000);
});

describe('assertControllerIdentity', () => {
  const good = {
    rootNodeId: REEVE_ADMIN_NODE_ID,
    rootVendorId: REEVE_ADMIN_VENDOR_ID,
    fabricId: REEVE_FABRIC_ID,
    label: REEVE_FABRIC_LABEL,
    globalId: '0123456789abcdef',
    operationalNodeId: 42n,
  };

  it('throws on a fabric built with a different admin node id', () => {
    expect(() =>
      assertControllerIdentity([{ ...good, rootNodeId: 18364758544493064720n }], () => {}),
    ).toThrow(/rootNodeId/);
  });

  it('throws on a different vendor id or fabric id', () => {
    expect(() => assertControllerIdentity([{ ...good, rootVendorId: 0x1234 }], () => {})).toThrow();
    expect(() => assertControllerIdentity([{ ...good, fabricId: 1n }], () => {})).toThrow();
  });

  it('carries its own name, which is how the boot path knows not to retry it', () => {
    let thrown: Error | undefined;
    try {
      assertControllerIdentity([{ ...good, fabricId: 1n }], () => {});
    } catch (error) {
      thrown = error as Error;
    }
    expect(thrown?.name).toBe('ControllerIdentityError');
  });

  it('names both the expectation and what it found, because the fix is a wipe', () => {
    let message = '';
    try {
      assertControllerIdentity([{ ...good, rootNodeId: 999n }], () => {});
    } catch (error) {
      message = (error as Error).message;
    }
    expect(message).toContain('999');
    expect(message).toContain(String(REEVE_ADMIN_NODE_ID));
    expect(message).toMatch(/wiped|re-paired/i);
  });

  it('accepts an empty fabric list — a first boot has no fabric yet', () => {
    expect(() => assertControllerIdentity([], () => {})).not.toThrow();
  });
});

describe('peer node id assignment', () => {
  it('is configured random, so there is no sequence head for a restart to rewind', async () => {
    const env = new Environment('nodeid-state', Environment.default);
    env.vars.set('storage.path', scratch('nodeid-state-ctrl'));
    const node = await createControllerNode({ environment: env, port: CONTROLLER_PORT, log: () => {} });
    await node.start();
    teardown.push({ what: 'the controller node', close: () => node.close() });

    expect(node.stateOf(ControllerBehavior).nodeIdAssignment).toBe('random');
    expect(node.stateOf(ControllerBehavior).nextNodeId).toBeUndefined();
  }, 60_000);

  it('gives a real commissioning an id no sequence could have produced', async () => {
    const dutEnv = new Environment('nodeid-dut', Environment.default);
    dutEnv.vars.set('storage.path', scratch('nodeid-dut'));
    const dut = await ServerNode.create({
      environment: dutEnv,
      id: 'nodeid-dut',
      network: { port: DUT_PORT },
      commissioning: { passcode: PASSCODE, discriminator: NODEID_DISCRIMINATOR },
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

    const env = new Environment('nodeid-ctrl', Environment.default);
    env.vars.set('storage.path', scratch('nodeid-ctrl'));
    const node = await createControllerNode({ environment: env, port: CONTROLLER_PORT, log: () => {} });
    await node.start();
    teardown.push({ what: 'the controller node', close: () => node.close() });

    const pairingCode = String(
      (dut.state as { commissioning: { pairingCodes: { manualPairingCode: string } } }).commissioning
        .pairingCodes.manualPairingCode,
    );
    const { nodeId } = await new MatterController({ node, log: () => {} }).commission(pairingCode, 60);

    expect(nodeId).not.toBe(1n);
    expect(nodeId).toBeGreaterThan(0xffff_ffffn);
    expect(nodeId).toBeLessThanOrEqual(0xffff_ffef_ffff_ffffn);
  }, 90_000);
});
