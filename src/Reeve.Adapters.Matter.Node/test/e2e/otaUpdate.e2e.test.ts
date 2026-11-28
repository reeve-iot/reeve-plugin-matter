import { Crypto, Environment, ServerNode, Seconds, VendorId } from '@matter/main';
import { BasicInformationServer } from '@matter/main/behaviors/basic-information';
import { OtaSoftwareUpdateRequestorServer } from '@matter/main/behaviors/ota-software-update-requestor';
import { OtaSoftwareUpdateRequestor } from '@matter/main/clusters';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { DclBehavior } from '@matter/node/behaviors/system/dcl';
import { OtaImageWriter, type PersistedFileDesignator } from '@matter/protocol';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { createControllerNode } from '../../src/matter/controllerNode.js';
import { installOtaProvider, type OtaFacade } from '../../src/matter/softwareUpdate.js';
import {
  createOtaCancelHandler,
  createOtaStartHandler,
  createOtaStatusHandler,
} from '../../src/session/handlers/ota.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.otaUpdate;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const DUT_VENDOR_ID = 0xfff1;
const DUT_PRODUCT_ID = 0x8000;
const RUNNING_VERSION = 1;
const OFFERED_VERSION = 2;
const IMAGE_PAYLOAD_BYTES = 4 * 1024 * 1024;
const QUERY_INTERVAL = Seconds(2);

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

const applied: number[] = [];

class RecordingRequestorServer extends OtaSoftwareUpdateRequestorServer {
  override async announceOtaProvider(request: OtaSoftwareUpdateRequestor.AnnounceOtaProviderRequest) {
    return super.announceOtaProvider({
      ...request,
      announcementReason: OtaSoftwareUpdateRequestor.AnnouncementReason.SimpleAnnouncement,
    });
  }

  protected override async applyUpdate(
    newSoftwareVersion: number,
    _fileDesignator: PersistedFileDesignator,
  ): Promise<void> {
    applied.push(newSoftwareVersion);
    await this.endpoint.setStateOf(BasicInformationServer, {
      softwareVersion: newSoftwareVersion,
      softwareVersionString: `1.0.${newSoftwareVersion}`,
    });
  }
}

function frame(kind: string, payload: Record<string, unknown>) {
  return {
    commandKind: kind,
    correlationId: 'frame-correlation-id',
    payloadJson: JSON.stringify({ correlationId: `${kind}-1`, ...payload }),
  };
}

function signal(): AbortSignal {
  return new AbortController().signal;
}

function payloadOf(response: { payloadJson?: string }): Record<string, unknown> {
  return JSON.parse(response.payloadJson ?? '{}') as Record<string, unknown>;
}

async function commissionedPair() {
  applied.length = 0;

  const dutEnv = new Environment('ota-dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('ota-dut'));
  const discriminator = nextDiscriminator(SLOT);
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'ota-dut',
    network: { port: DUT_PORT },
    commissioning: { passcode: PASSCODE, discriminator },
    basicInformation: {
      vendorId: VendorId(DUT_VENDOR_ID),
      vendorName: 'Probe',
      productId: DUT_PRODUCT_ID,
      productName: 'Probe Updatable',
      softwareVersion: RUNNING_VERSION,
      softwareVersionString: `1.0.${RUNNING_VERSION}`,
    },
  });
  await dut.add(OnOffLightDevice, { id: 'light' });
  dut.behaviors.require(RecordingRequestorServer, { updateQueryInterval: QUERY_INTERVAL });
  await dut.start();
  teardown.push({ what: 'the DUT node', close: () => dut.close() });

  const controllerEnv = new Environment('ota-ctrl', Environment.default);
  controllerEnv.vars.set('storage.path', scratch('ota-ctrl'));
  const controllerNode = await createControllerNode({
    environment: controllerEnv,
    port: CONTROLLER_PORT,
    log: () => {},
  });
  const provider = await installOtaProvider({ node: controllerNode, checkPolicy: 'off', log: () => {} });
  await controllerNode.start();
  teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

  const peer = await controllerNode.peers.commission({
    passcode: PASSCODE,
    longDiscriminator: discriminator,
    timeout: Seconds(60),
  });

  await seedImage(controllerNode);

  return { provider, nodeId: BigInt(peer.peerAddress!.nodeId) };
}

async function seedImage(controllerNode: ServerNode): Promise<void> {
  const crypto = controllerNode.env.get(Crypto);
  const { image } = await OtaImageWriter.create(crypto, {
    vendorId: DUT_VENDOR_ID,
    productId: DUT_PRODUCT_ID,
    softwareVersion: OFFERED_VERSION,
    softwareVersionString: `1.0.${OFFERED_VERSION}`,
    payload: new Uint8Array(IMAGE_PAYLOAD_BYTES),
  });

  const bytes = new Uint8Array(image as ArrayBufferLike);
  const stream = () =>
    new ReadableStream<Uint8Array>({
      start(controller) {
        controller.enqueue(bytes);
        controller.close();
      },
    });

  const service = await controllerNode.act(agent => agent.get(DclBehavior).otaUpdateService);
  const info = await service.updateInfoFromStream(stream(), 'https://example.invalid/probe.ota');
  await service.store(stream(), info, 'prod');
}

async function until(
  what: string,
  check: () => boolean | Promise<boolean>,
  { budgetMs = 60_000, pollMs = 250 } = {},
): Promise<void> {
  const deadline = Date.now() + budgetMs;
  while (Date.now() < deadline) {
    if (await check()) return;
    await new Promise(resolve => setTimeout(resolve, pollMs));
  }
  throw new Error(`timed out waiting for ${what}`);
}

async function statusOf(provider: OtaFacade, nodeId: bigint) {
  const response = await createOtaStatusHandler(() => provider)(
    frame('matter.ota.status', { nodeId: nodeId.toString() }),
    signal(),
  );
  return payloadOf(response);
}

describe('ota update, over a real commissioning and a real BDX transfer', () => {
  let rig: Awaited<ReturnType<typeof commissionedPair>>;

  beforeEach(async () => {
    rig = await commissionedPair();
  });

  it('transfers the image, the device validates and applies it, and the outcome reads done', async () => {
    const { provider, nodeId } = rig;

    const start = await createOtaStartHandler(() => provider)(
      frame('matter.ota.start', {
        nodeId: nodeId.toString(),
        targetSoftwareVersion: OFFERED_VERSION,
      }),
      signal(),
    );
    expect(start.success, start.errorMessage ?? '').toBe(true);

    await until('the device to apply the image', () => applied.length > 0);
    expect(applied).toEqual([OFFERED_VERSION]);

    await until('the outcome to be recorded', async () => {
      const outcomes = (await statusOf(provider, nodeId))['outcomes'] as Record<string, unknown>[];
      return outcomes.length > 0;
    });

    const payload = await statusOf(provider, nodeId);
    const outcome = (payload['outcomes'] as Record<string, unknown>[])[0];
    expect(outcome?.['outcome']).toBe('done');
    expect(payload['nodes'], 'a finished update leaves the queue').toEqual([]);
  }, 90_000);

  it('cancels a running transfer, and the outcome reads cancelled rather than failed', async () => {
    const { provider, nodeId } = rig;

    const start = await createOtaStartHandler(() => provider)(
      frame('matter.ota.start', {
        nodeId: nodeId.toString(),
        targetSoftwareVersion: OFFERED_VERSION,
      }),
      signal(),
    );
    expect(start.success, start.errorMessage ?? '').toBe(true);

    await until(
      'bytes to be moving over BDX',
      async () => {
        const nodes = (await statusOf(provider, nodeId))['nodes'] as Record<string, unknown>[];
        return Number(nodes[0]?.['transferredBytes'] ?? 0) > 0;
      },
      { pollMs: 50 },
    );

    const cancelled = await createOtaCancelHandler(() => provider)(
      frame('matter.ota.cancel', { nodeId: nodeId.toString() }),
      signal(),
    );

    expect(cancelled.success).toBe(true);
    expect(payloadOf(cancelled)['result']).toBe('cancelled');

    const payload = await statusOf(provider, nodeId);
    expect(payload['nodes'], 'the cancelled node leaves the queue').toEqual([]);
    const outcome = (payload['outcomes'] as Record<string, unknown>[])[0];
    expect(outcome?.['outcome']).toBe('cancelled');
  }, 90_000);
});
