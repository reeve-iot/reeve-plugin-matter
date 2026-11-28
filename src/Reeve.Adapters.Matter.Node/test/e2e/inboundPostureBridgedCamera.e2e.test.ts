import { Environment, ServerNode, VendorId } from '@matter/main';
import { BridgedDeviceBasicInformationServer } from '@matter/node/behaviors/bridged-device-basic-information';
import { CameraDevice } from '@matter/node/devices/camera';
import { AggregatorEndpoint } from '@matter/node/endpoints/aggregator';
import { afterEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import { fabricExposesWebRtcProvider } from '../../src/matter/inboundSessions.js';
import { createCommissionHandler } from '../../src/session/handlers/commissioning.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { PROBE_CAMERA_STREAM_MANAGEMENT } from './probeCamera.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;
const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
}, 150_000);

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

function directChildrenExposeWebRtcProvider(nodes: Iterable<unknown>): boolean {
  for (const node of nodes) {
    const parts = (node as { parts?: Iterable<{ state?: Record<string, unknown> }> }).parts;
    if (parts === undefined) continue;
    for (const part of parts) {
      const descriptor = part.state?.['descriptor'] as { serverList?: readonly number[] } | undefined;
      if (!Array.isArray(descriptor?.serverList)) continue;
      if (descriptor.serverList.some(entry => Number(entry) === WEB_RTC_TRANSPORT_PROVIDER)) return true;
    }
  }
  return false;
}

function countDirectChildren(nodes: Iterable<unknown>): number {
  let seen = 0;
  for (const node of nodes) {
    const parts = (node as { parts?: Iterable<unknown> }).parts;
    if (parts === undefined) continue;
    for (const _ of parts) seen += 1;
  }
  return seen;
}

describe('a camera the fabric reaches through a bridge', () => {
  it('is seen by the predicate, and is out of reach of a walk one level deep', async () => {
    const discriminator = nextDiscriminator(E2E_DISCRIMINATOR_SLOTS.inboundPostureBridgedCamera);
    const dutEnv = new Environment('dut', Environment.default);
    dutEnv.vars.set('storage.path', scratch('bridge-dut'));
    const dut = await ServerNode.create({
      environment: dutEnv,
      id: 'bridge-dut',
      network: { port: 0 },
      commissioning: { passcode: PASSCODE, discriminator },
      basicInformation: {
        vendorId: VendorId(0xfff1),
        vendorName: 'Probe',
        productId: 0x8000,
        productName: 'Probe Bridge',
      },
    });
    const aggregator = await dut.add(AggregatorEndpoint, { id: 'aggregator' });
    await aggregator.add(CameraDevice.with(BridgedDeviceBasicInformationServer), {
      id: 'bridged-camera',
      bridgedDeviceBasicInformation: { nodeLabel: 'Bridged Camera', reachable: true },
      cameraAvStreamManagement: PROBE_CAMERA_STREAM_MANAGEMENT,
    });
    await dut.start();
    teardown.push({ what: 'the bridge DUT', close: () => dut.close() });

    const pairingCode = String(
      (dut.state as { commissioning: { pairingCodes: { manualPairingCode: string } } }).commissioning
        .pairingCodes.manualPairingCode,
    );

    const controllerEnv = new Environment('ctrl', Environment.default);
    controllerEnv.vars.set('storage.path', scratch('bridge-ctrl'));
    const controllerNode = await createControllerNode({
      environment: controllerEnv,
      port: 0,
      log: () => {},
    });
    await controllerNode.start();
    teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

    const controller = new MatterController({ node: controllerNode, log: () => {} });
    expect(fabricExposesWebRtcProvider(controllerNode.peers)).toBe(false);

    const commission = createCommissionHandler(() => controller);
    const response = await commission(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({
          correlationId: 'bridged-posture',
          setupPayload: pairingCode,
          timeoutSeconds: 60,
        }),
      },
      new AbortController().signal,
    );
    expect(response.success, response.errorMessage).toBe(true);

    expect(fabricExposesWebRtcProvider(controllerNode.peers)).toBe(true);
    expect(countDirectChildren(controllerNode.peers)).toBeGreaterThan(0);
    expect(directChildrenExposeWebRtcProvider(controllerNode.peers)).toBe(false);
  }, 120_000);
});
