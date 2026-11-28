import { Environment, ServerNode, VendorId } from '@matter/main';
import { WebRtcTransportProviderClient } from '@matter/node/behaviors/web-rtc-transport-provider';
import { CameraDevice } from '@matter/node/devices/camera';
import { afterEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import {
  fabricExposesWebRtcProvider,
  watchForWebRtcProvider,
} from '../../src/matter/inboundSessions.js';
import { createCommissionHandler } from '../../src/session/handlers/commissioning.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { PROBE_CAMERA_STREAM_MANAGEMENT } from './probeCamera.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

async function cameraRig() {
  const discriminator = nextDiscriminator(E2E_DISCRIMINATOR_SLOTS.inboundPostureCamera);
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('camera-dut'));
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'camera-dut',
    network: { port: 0 },
    commissioning: { passcode: PASSCODE, discriminator },
    basicInformation: {
      vendorId: VendorId(0xfff1),
      vendorName: 'Probe',
      productId: 0x8000,
      productName: 'Probe Camera',
    },
  });
  await dut.add(CameraDevice, {
    id: 'camera',
    cameraAvStreamManagement: PROBE_CAMERA_STREAM_MANAGEMENT,
  });
  await dut.start();
  teardown.push({ what: 'the camera DUT', close: () => dut.close() });

  const pairingCode = String(
    (dut.state as { commissioning: { pairingCodes: { manualPairingCode: string } } }).commissioning
      .pairingCodes.manualPairingCode,
  );

  const controllerEnv = new Environment('ctrl', Environment.default);
  controllerEnv.vars.set('storage.path', scratch('camera-ctrl'));
  const controllerNode = await createControllerNode({
    environment: controllerEnv,
    port: 0,
    log: () => {},
  });
  await controllerNode.start();
  teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

  return {
    controllerNode,
    controller: new MatterController({ node: controllerNode, log: () => {} }),
    pairingCode,
  };
}

describe('the fabric predicate behind the inbound listener, against a real camera', () => {
  it('reads false before the camera joins and true after it does', async () => {
    const { controllerNode, controller, pairingCode } = await cameraRig();

    expect(
      fabricExposesWebRtcProvider(controllerNode.peers),
      'an empty fabric must not ask for a listener',
    ).toBe(false);

    const commission = createCommissionHandler(() => controller);
    const response = await commission(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({
          correlationId: 'posture-1',
          setupPayload: pairingCode,
          timeoutSeconds: 60,
        }),
      },
      new AbortController().signal,
    );
    expect(response.success, response.errorMessage).toBe(true);

    expect(fabricExposesWebRtcProvider(controllerNode.peers)).toBe(true);
  }, 120_000);

  it('reports the camera through the arrivals collection, with the real behaviour type', async () => {
    const { controllerNode, controller, pairingCode } = await cameraRig();
    let found = 0;

    const dispose = watchForWebRtcProvider(
      controllerNode.peers,
      WebRtcTransportProviderClient,
      () => {},
      () => {
        found += 1;
      },
    );

    const commission = createCommissionHandler(() => controller);
    const response = await commission(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({
          correlationId: 'posture-2',
          setupPayload: pairingCode,
          timeoutSeconds: 60,
        }),
      },
      new AbortController().signal,
    );
    expect(response.success, response.errorMessage).toBe(true);
    dispose();

    expect(found).toBeGreaterThanOrEqual(1);
    expect(found).toBeGreaterThan(1);
  }, 120_000);
});
