import { Environment, ServerNode, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.commissioningAttestation;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

let pairingCode = '';

async function harness() {
  const discriminator = nextDiscriminator(SLOT);
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'attest-dut',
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

  pairingCode = String(
    (dut.state as { commissioning: { pairingCodes: { manualPairingCode: string } } }).commissioning
      .pairingCodes.manualPairingCode,
  );

  const controllerEnv = new Environment('ctrl', Environment.default);
  controllerEnv.vars.set('storage.path', scratch('ctrl'));
  const controllerNode = await createControllerNode({
    environment: controllerEnv,
    port: CONTROLLER_PORT,
    log: () => {},
  });
  await controllerNode.start();
  teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

  return { controllerNode };
}

describe('device attestation policy', () => {
  let rig: Awaited<ReturnType<typeof harness>>;

  beforeEach(async () => {
    rig = await harness();
  });

  it('REFUSES a development certificate in production mode', async () => {
    const { controllerNode } = rig;
    const strict = new MatterController({
      node: controllerNode,
      log: () => {},
      attestationMode: 'production',
    });

    await expect(strict.commission(pairingCode, 60)).rejects.toThrow(/attestation/i);

    expect([...controllerNode.peers].filter(peer => peer.peerAddress !== undefined)).toHaveLength(0);
  }, 90_000);
});
