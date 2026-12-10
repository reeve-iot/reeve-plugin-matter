import { Environment, ServerNode, Seconds, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import { createOpenCommissioningWindowHandler } from '../../src/session/handlers/openCommissioningWindow.js';
import { createRevokeCommissioningWindowHandler } from '../../src/session/handlers/revokeCommissioningWindow.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.openCommissioningWindow;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

const signal = () => new AbortController().signal;

async function commissionedPair() {
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const discriminator = nextDiscriminator(SLOT);
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'ocw-dut',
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
    discriminator,
    nodeId: BigInt(peer.peerAddress!.nodeId),
    controller: new MatterController({ node: controllerNode, log: () => {} }),
  };
}

describe('open commissioning window, against a real device', () => {
  let rig: Awaited<ReturnType<typeof commissionedPair>>;

  beforeEach(async () => {
    rig = await commissionedPair();
  });

  it('opens a window and returns codes a SECOND controller can commission with', async () => {
    const { discriminator, nodeId, controller } = rig;
    const handler = createOpenCommissioningWindowHandler(() => controller);

    const response = await handler(
      {
        commandKind: 'matter.commissioning.open-window',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"ocw-1","nodeId":${nodeId},"timeoutSeconds":300}`,
      },
      signal(),
    );

    expect(response.success, response.errorMessage).toBe(true);
    expect(response.correlationId).toBe('ocw-1');

    const payload = JSON.parse(response.payloadJson!) as {
      manualCode: string;
      qrCode: string;
      discriminator: number;
    };
    expect(payload.manualCode.length).toBeGreaterThan(0);
    expect(payload.qrCode.startsWith('MT:')).toBe(true);
    expect(payload.discriminator).not.toBe(discriminator);

    const secondEnv = new Environment('ctrl2', Environment.default);
    secondEnv.vars.set('storage.path', scratch('ctrl2'));
    const second = await ServerNode.create({
      environment: secondEnv,
      id: 'other-ecosystem',
      network: { port: CONTROLLER_PORT },
      basicInformation: {
        vendorId: VendorId(0xfff2),
        vendorName: 'Other',
        productId: 1,
        productName: 'Other Controller',
      },
    });
    await second.start();
    teardown.push({ what: 'the second controller', close: () => second.close() });

    const joined = await second.peers.commission({
      pairingCode: payload.manualCode,
      timeout: Seconds(60),
    } as never);

    expect(joined.peerAddress).toBeDefined();

    const fabrics = await controller.readCluster(nodeId, 0, 0x003e, [0x0001]);
    const entries = fabrics.values.get(0x0001) as Record<string, unknown>[];
    expect(entries).toHaveLength(2);
    const indices = entries.map(entry => entry['254']).sort();
    expect(indices).toEqual([1, 2]);
    expect(entries.map(entry => entry['5'])).toContain('Reeve');
  });

  it('opens a window whose QR payload the adapter can commission from', async () => {
    const { nodeId, controller } = rig;
    const response = await createOpenCommissioningWindowHandler(() => controller)(
      {
        commandKind: 'matter.commissioning.open-window',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"ocw-qr","nodeId":${nodeId},"timeoutSeconds":300}`,
      },
      signal(),
    );
    expect(response.success, response.errorMessage).toBe(true);
    const { qrCode } = JSON.parse(response.payloadJson!) as { qrCode: string };

    const secondEnv = new Environment('ctrl2', Environment.default);
    secondEnv.vars.set('storage.path', scratch('ctrl2'));
    const secondNode = await ServerNode.create({
      environment: secondEnv,
      id: 'other-ecosystem',
      network: { port: CONTROLLER_PORT },
      basicInformation: { vendorId: VendorId(0xfff2), vendorName: 'Other', productId: 1, productName: 'Other' },
    });
    await secondNode.start();
    teardown.push({ what: 'the second controller', close: () => secondNode.close() });

    const joined = await new MatterController({ node: secondNode, log: () => {} }).commission(qrCode, 60);

    expect(joined.vendorId).toBe(0xfff1);
    expect(joined.productId).toBe(0x8000);
  });

  it('names BUSY while a window is open, and opens again once the window is revoked', async () => {
    const { nodeId, controller } = rig;
    const open = createOpenCommissioningWindowHandler(() => controller);
    const revoke = createRevokeCommissioningWindowHandler(() => controller);

    const first = await open(
      {
        commandKind: 'matter.commissioning.open-window',
        correlationId: 'frame-a',
        payloadJson: `{"correlationId":"ocw-a","nodeId":${nodeId},"timeoutSeconds":300}`,
      },
      signal(),
    );
    expect(first.success, first.errorMessage).toBe(true);

    const second = await open(
      {
        commandKind: 'matter.commissioning.open-window',
        correlationId: 'frame-b',
        payloadJson: `{"correlationId":"ocw-b","nodeId":${nodeId},"timeoutSeconds":300}`,
      },
      signal(),
    );
    expect(second.success).toBe(false);
    expect(second.errorMessage).toContain('BUSY');
    expect((JSON.parse(second.payloadJson!) as { refusal?: string }).refusal).toBe('BUSY');
    expect(second.payloadJson ?? '').not.toContain('MT:');

    const closed = await revoke(
      {
        commandKind: 'matter.commissioning.revoke-window',
        correlationId: 'frame-c',
        payloadJson: `{"correlationId":"rev-a","nodeId":${nodeId}}`,
      },
      signal(),
    );
    expect(closed.success, closed.errorMessage).toBe(true);

    const third = await open(
      {
        commandKind: 'matter.commissioning.open-window',
        correlationId: 'frame-d',
        payloadJson: `{"correlationId":"ocw-c","nodeId":${nodeId},"timeoutSeconds":300}`,
      },
      signal(),
    );
    expect(third.success, third.errorMessage).toBe(true);
    expect((JSON.parse(third.payloadJson!) as { manualCode: string }).manualCode.length).toBeGreaterThan(0);
  });
});

describe('open commissioning window, against a node that is not there', () => {
  it('answers a failure, without codes, for a node that is not commissioned', async () => {
    const controllerEnv = new Environment('ctrl-empty', Environment.default);
    controllerEnv.vars.set('storage.path', scratch('ctrl-empty'));
    const controllerNode = await createControllerNode({
      environment: controllerEnv,
      port: CONTROLLER_PORT,
      log: () => {},
    });
    await controllerNode.start();
    teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

    const handler = createOpenCommissioningWindowHandler(
      () => new MatterController({ node: controllerNode, log: () => {} }),
    );
    const response = await handler(
      {
        commandKind: 'matter.commissioning.open-window',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"ocw-2","nodeId":1311768467294899326}`,
      },
      signal(),
    );

    expect(response.success).toBe(false);
    expect(response.errorMessage).toMatch(/not a commissioned peer/i);
    expect(response.payloadJson ?? '').not.toContain('MT:');
  });
});
