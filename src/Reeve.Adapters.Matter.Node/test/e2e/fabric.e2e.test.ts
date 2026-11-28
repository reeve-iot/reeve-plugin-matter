import { Environment, ServerNode, Seconds, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import { createFabricResetHandler } from '../../src/session/handlers/fabric.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { fabricCount } from './fabricCount.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.fabric;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

async function controllerOnly() {
  const controllerEnv = new Environment('ctrl', Environment.default);
  controllerEnv.vars.set('storage.path', scratch('ctrl'));
  const controllerNode = await createControllerNode({
    environment: controllerEnv,
    port: CONTROLLER_PORT,
    log: () => {},
  });
  await controllerNode.start();
  teardown.push({ what: 'the controller node', close: () => controllerNode.close() });
  return { controllerNode, controller: new MatterController({ node: controllerNode, log: () => {} }) };
}

async function withCommissionedDevice() {
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const discriminator = nextDiscriminator(SLOT);
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'fab-dut',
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

  const { controllerNode, controller } = await controllerOnly();
  await controllerNode.peers.commission({
    passcode: PASSCODE,
    longDiscriminator: discriminator,
    timeout: Seconds(60),
  });
  return { controllerNode, controller };
}

const frame = (kind: string, payload: string) => ({
  commandKind: kind,
  correlationId: 'frame-id',
  payloadJson: payload,
});
const signal = () => new AbortController().signal;

describe('fabric.reset, over a real commissioning', () => {
  let rig: Awaited<ReturnType<typeof withCommissionedDevice>>;

  beforeEach(async () => {
    rig = await withCommissionedDevice();
  });

  it('reset actually removes the fabric and its peers', async () => {
    const { controllerNode, controller } = rig;
    expect(fabricCount(controller)).toBe(1);
    expect([...controllerNode.peers]).toHaveLength(1);

    const reset = createFabricResetHandler(() => controller);
    const response = await reset(
      frame('matter.fabric.reset', JSON.stringify({ correlationId: 'fr-1' })),
      signal(),
    );

    expect(response.success).toBe(true);
    expect(response.correlationId).toBe('fr-1');
    expect(fabricCount(controller)).toBe(0);
    expect([...controllerNode.peers]).toHaveLength(0);
  });
});

describe('fabric.reset, with nothing commissioned', () => {
  it('does not report a reset as successful when the controller is not ready', async () => {
    const reset = createFabricResetHandler(() => undefined);
    const response = await reset(
      frame('matter.fabric.reset', JSON.stringify({ correlationId: 'fr-2' })),
      signal(),
    );

    expect(response.success).toBe(false);
    expect(response.errorMessage).toMatch(/not ready/i);
  });
});
