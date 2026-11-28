import { Environment, ServerNode, VendorId } from '@matter/main';
import { CameraDevice } from '@matter/node/devices/camera';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { BootstrapEnvVars, loadConfig, type AdapterConfig } from '../../src/config.js';
import { run, type RunHandle } from '../../src/main.js';
import { MatterCommandKind } from '../../src/protocol/matterSessionFrames.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { MockGateway } from './MockGateway.js';
import { PROBE_CAMERA_STREAM_MANAGEMENT } from './probeCamera.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const teardown: Closeable[] = [];
let gateway: MockGateway;
let handle: RunHandle | undefined;

beforeEach(async () => {
  gateway = await MockGateway.start();
});

afterEach(async () => {
  await handle?.stop();
  handle = undefined;
  await closeAll(teardown);
  await gateway.stop();
}, 150_000);

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

function configFor(gw: MockGateway): AdapterConfig {
  return loadConfig({
    [BootstrapEnvVars.GatewayUrl]: gw.url('inst-posture'),
    [BootstrapEnvVars.WorkloadToken]: 'rwt_e2e',
    [BootstrapEnvVars.InstanceId]: 'inst-posture',
    Matter__ControllerPort: '0',
    Matter__HealthIntervalMs: '1000',
  });
}

async function cameraDut() {
  const discriminator = nextDiscriminator(E2E_DISCRIMINATOR_SLOTS.inboundPostureBootstrap);
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('posture-dut'));
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'posture-dut',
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
  return String(
    (dut.state as { commissioning: { pairingCodes: { manualPairingCode: string } } }).commissioning
      .pairingCodes.manualPairingCode,
  );
}

describe('the inbound-posture wiring inside the adapter bootstrap', () => {
  it('asks to come back with the listener open once a camera joins the fabric', async () => {
    const postures: { accepting: boolean }[] = [];
    const pairingCode = await cameraDut();

    handle = run(configFor(gateway), {
      onInboundPostureChanged: posture => void postures.push(posture),
    });
    await handle.storageReady;

    expect(postures, 'an empty fabric must not ask for a listener').toEqual([]);

    gateway.sendCommand({
      commandKind: MatterCommandKind.Commission,
      correlationId: 'posture-commission',
      payloadJson: JSON.stringify({
        correlationId: 'posture-commission',
        setupPayload: pairingCode,
        timeoutSeconds: 60,
      }),
    });
    await gateway.waitFor(
      'the commissioning to answer',
      () => gateway.commandResponses.some(r => r.correlationId === 'posture-commission'),
      90_000,
    );
    const response = gateway.commandResponses.find(r => r.correlationId === 'posture-commission')!;
    expect(response.success, response.errorMessage).toBe(true);

    await gateway.waitFor('the posture hook to fire', () => postures.length > 0, 30_000);

    expect(postures).toEqual([{ accepting: true }]);
  }, 180_000);
});
