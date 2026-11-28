import { Environment, ServerNode, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { QrPairingCodeCodec } from '@matter/main/types';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import {
  createCommissionByAddressHandler,
  createCommissionHandler,
  createDecommissionHandler,
  createDiscoverHandler,
} from '../../src/session/handlers/commissioning.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { fabricCount } from './fabricCount.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const WRONG_PASSCODE = 12345679;
const SLOT = E2E_DISCRIMINATOR_SLOTS.commissioning;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

let pairingCode = '';
let qrCode = '';

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

function nodeIdOf(payloadJson: string | undefined): bigint {
  const match = /"nodeId":(\d+)/.exec(payloadJson ?? '');
  if (match === null) {
    throw new Error(`no nodeId in payload: ${payloadJson}`);
  }
  return BigInt(match[1]!);
}

const BY_ADDRESS_PORT = 5789;

async function byAddressHarness() {
  const discriminator = nextDiscriminator(E2E_DISCRIMINATOR_SLOTS.commissioningByAddress);
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('addr-dut'));
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'addr-dut',
    network: { port: BY_ADDRESS_PORT },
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
  controllerEnv.vars.set('storage.path', scratch('addr-ctrl'));
  const controllerNode = await createControllerNode({
    environment: controllerEnv,
    port: CONTROLLER_PORT,
    log: () => {},
  });
  await controllerNode.start();
  teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

  return { controller: new MatterController({ node: controllerNode, log: () => {} }), discriminator };
}

async function harness(discriminator: number = nextDiscriminator(SLOT)) {
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'comm-dut',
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
  qrCode = String(
    (dut.state as { commissioning: { pairingCodes: { qrPairingCode: string } } }).commissioning.pairingCodes
      .qrPairingCode,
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

  const controller = new MatterController({ node: controllerNode, log: () => {} });
  return { dut, controllerNode, controller, discriminator };
}

const signal = () => new AbortController().signal;

function qrFor(discriminator: number, passcode: number): string {
  return QrPairingCodeCodec.encode([
    {
      version: 0,
      vendorId: 0xfff1,
      productId: 0x8000,
      flowType: 0,
      discriminator,
      passcode,
      discoveryCapabilities: { onIpNetwork: true },
    },
  ] as never);
}

describe('commissioning, against a real device', () => {
  let rig: Awaited<ReturnType<typeof harness>>;

  beforeEach(async () => {
    rig = await harness();
  });

  it('commissions from a pairing code, then decommissions', async () => {
    const { controller } = rig;

    const commission = createCommissionHandler(() => controller);
    const response = await commission(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({
          correlationId: 'comm-1',
          setupPayload: pairingCode,
          timeoutSeconds: 60,
        }),
      },
      signal(),
    );

    expect(response.success, response.errorMessage).toBe(true);
    expect(response.correlationId).toBe('comm-1');

    const payload = JSON.parse(response.payloadJson!) as {
      vendorId: number;
      productId: number;
    };
    expect(payload.vendorId).toBe(0xfff1);
    expect(payload.productId).toBe(0x8000);

    expect(response.payloadJson).not.toContain(pairingCode);
    expect(response.errorMessage ?? '').not.toContain(pairingCode);

    const decommission = createDecommissionHandler(() => controller);
    const removed = await decommission(
      {
        commandKind: 'matter.decommission',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"dec-1","nodeId":${nodeIdOf(response.payloadJson)}}`,
      },
      signal(),
    );

    expect(removed.success, removed.errorMessage).toBe(true);
    const removedPayload = JSON.parse(removed.payloadJson!) as { confirmed: boolean; initiated: boolean };
    expect(removedPayload.confirmed).toBe(true);
    expect(removedPayload.initiated).toBe(true);
  });

  it('commissions from a QR payload', async () => {
    const { controller } = rig;
    expect(qrCode.startsWith('MT:')).toBe(true);

    const commission = createCommissionHandler(() => controller);
    const response = await commission(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({ correlationId: 'comm-qr', setupPayload: qrCode, timeoutSeconds: 60 }),
      },
      signal(),
    );

    expect(response.success, response.errorMessage).toBe(true);
    const payload = JSON.parse(response.payloadJson!) as { vendorId: number; productId: number };
    expect(payload.vendorId).toBe(0xfff1);
    expect(payload.productId).toBe(0x8000);
    expect(response.payloadJson).not.toContain(qrCode);

    const removed = await createDecommissionHandler(() => controller)(
      {
        commandKind: 'matter.decommission',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"dec-qr","nodeId":${nodeIdOf(response.payloadJson)}}`,
      },
      signal(),
    );
    expect(removed.success, removed.errorMessage).toBe(true);
  }, 90_000);

  it('discovers the commissionable device and reports its advertised identity', async () => {
    const { controller, discriminator } = rig;

    const discover = createDiscoverHandler(() => controller);

    let response!: Awaited<ReturnType<typeof discover>>;
    let payload!: { devices: { discriminator: number; vendorId: number; instanceName: string }[] };
    for (let sweep = 0; sweep < 4; sweep++) {
      response = await discover(
        {
          commandKind: 'matter.discover',
          correlationId: 'disc-1',
          payloadJson: `{"correlationId":"disc-1","timeoutSeconds":10}`,
        },
        signal(),
      );
      expect(response.success, response.errorMessage).toBe(true);
      payload = JSON.parse(response.payloadJson!) as typeof payload;
      if (payload.devices.some(device => device.discriminator === discriminator)) break;
    }

    expect(response.correlationId).toBe('disc-1');

    const mine = payload.devices.find(device => device.discriminator === discriminator);
    expect(mine, `discriminator ${discriminator} not among ${payload.devices.length} devices`).toBeDefined();
    expect(mine!.vendorId).toBe(0xfff1);
    expect(mine!.instanceName.length).toBeGreaterThan(0);
  });

  it('fails a bad pairing code without echoing it', async () => {
    const { controller } = rig;

    const wrong = '11111111111';
    const commission = createCommissionHandler(() => controller);
    const response = await commission(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({ correlationId: 'comm-2', setupPayload: wrong, timeoutSeconds: 3 }),
      },
      signal(),
    );

    expect(response.success).toBe(false);
    expect(response.correlationId).toBe('comm-2');
    expect(response.errorMessage ?? '').not.toContain(wrong);
    expect(response.payloadJson ?? '').not.toContain(wrong);
  });

  it('answers wrong_passcode for the right device with the wrong code, without echoing the code', async () => {
    const { controller, discriminator } = rig;
    const wrong = qrFor(discriminator, WRONG_PASSCODE);

    const response = await createCommissionHandler(() => controller)(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({ correlationId: 'comm-pin', setupPayload: wrong, timeoutSeconds: 10 }),
      },
      signal(),
    );

    expect(response.errorCode, response.errorMessage).toBe('wrong_passcode');
    expect(response.payloadJson ?? '').not.toContain(String(WRONG_PASSCODE));
    expect(response.errorMessage ?? '').not.toContain(String(WRONG_PASSCODE));
  });

  it('answers device_not_found when no device advertises the code', async () => {
    const { controller } = rig;
    const nobody = qrFor(nextDiscriminator(SLOT), PASSCODE);

    const response = await createCommissionHandler(() => controller)(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({ correlationId: 'comm-none', setupPayload: nobody, timeoutSeconds: 3 }),
      },
      signal(),
    );

    expect(response.errorCode, response.errorMessage).toBe('device_not_found');
  });

  it('reports remove_pending when the device is unreachable, instead of a clean success', async () => {
    const { dut, controllerNode, controller } = rig;

    const commission = createCommissionHandler(() => controller);
    const commissioned = await commission(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({
          correlationId: 'comm-3',
          setupPayload: pairingCode,
          timeoutSeconds: 60,
        }),
      },
      signal(),
    );
    expect(commissioned.success, commissioned.errorMessage).toBe(true);
    const nodeId = nodeIdOf(commissioned.payloadJson);

    await dut.close();

    const decommission = createDecommissionHandler(() => controller);
    const response = await decommission(
      {
        commandKind: 'matter.decommission',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"dec-3","nodeId":${nodeId}}`,
      },
      signal(),
    );

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('remove_pending');
    const payload = JSON.parse(response.payloadJson!) as {
      confirmed: boolean;
      initiated: boolean;
      errorMessage?: string;
    };
    expect(payload.confirmed).toBe(false);
    expect(payload.initiated).toBe(false);
    expect(payload.errorMessage).toMatch(/factory reset/i);
    const stillPresent = [...controllerNode.peers].some(
      peer => peer.peerAddress !== undefined && BigInt(peer.peerAddress.nodeId) === BigInt(nodeId),
    );
    expect(stillPresent).toBe(false);
  }, 90_000);

  it('answers unknown_node when decommissioning something that was never commissioned', async () => {
    const { controller } = rig;

    const decommission = createDecommissionHandler(() => controller);
    const response = await decommission(
      {
        commandKind: 'matter.decommission',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"dec-2","nodeId":1311768467294899326}`,
      },
      signal(),
    );

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('unknown_node');
    expect(response.payloadJson).toContain('"nodeId":1311768467294899326');
  });
});

describe('commissioning by address', () => {
  let rig: Awaited<ReturnType<typeof byAddressHarness>>;

  beforeEach(async () => {
    rig = await byAddressHarness();
  });

  it('commissions BY ADDRESS, without mDNS discovery', async () => {
    const { controller, discriminator } = rig;

    const byAddress = createCommissionByAddressHandler(() => controller);
    const response = await byAddress(
      {
        commandKind: 'matter.commission.by-address',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({
          correlationId: 'addr-1',
          ipAddress: '127.0.0.1',
          port: BY_ADDRESS_PORT,
          passcode: PASSCODE,
          discriminator,
          timeoutSeconds: 60,
        }),
      },
      signal(),
    );

    expect(response.success, response.errorMessage).toBe(true);
    expect(response.correlationId).toBe('addr-1');

    const payload = JSON.parse(response.payloadJson!) as {
      vendorId: number;
      productId: number;
      deviceTypeId: number;
    };
    expect(payload.vendorId).toBe(0xfff1);
    expect(payload.productId).toBe(0x8000);
    expect(payload.deviceTypeId).toBe(0x0100);
    expect(fabricCount(controller)).toBe(1);

    expect(response.payloadJson ?? '').not.toContain(String(PASSCODE));
    expect(response.errorMessage ?? '').not.toContain(String(PASSCODE));
  }, 90_000);

  it('answers wrong_passcode BY ADDRESS for the wrong code', async () => {
    const { controller, discriminator } = rig;

    const response = await createCommissionByAddressHandler(() => controller)(
      {
        commandKind: 'matter.commission.by-address',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({
          correlationId: 'addr-pin',
          ipAddress: '127.0.0.1',
          port: BY_ADDRESS_PORT,
          passcode: WRONG_PASSCODE,
          discriminator,
          timeoutSeconds: 10,
        }),
      },
      signal(),
    );

    expect(response.errorCode, response.errorMessage).toBe('wrong_passcode');
    expect(response.errorMessage ?? '').not.toContain(String(WRONG_PASSCODE));
  });

});
