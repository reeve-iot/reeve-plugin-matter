import { Environment, IcdClient, ServerNode, Seconds, VendorId } from '@matter/main';
import { IcdManagementServer } from '@matter/main/behaviors/icd-management';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { SessionProtocol } from '@reeve-iot/workload-client';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { MatterController, type IcdCheckIn } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import { buildIcdCheckinPayload } from '../../src/protocol/icdCheckinPayload.js';
import { serializeDataEnvelope } from '../../src/session/dataEnvelopeJson.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.icdCheckin;

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

async function harness() {
  const discriminator = nextDiscriminator(SLOT);
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'icd-dut',
    network: { port: 0 },
    commissioning: { passcode: PASSCODE, discriminator },
    basicInformation: {
      vendorId: VendorId(0xfff1),
      vendorName: 'Probe',
      productId: 0x8000,
      productName: 'Probe ICD',
    },
  });
  dut.behaviors.require(IcdManagementServer);
  await dut.add(OnOffLightDevice, { id: 'light' });
  await dut.start();
  teardown.push({ what: 'the DUT node', close: () => dut.close() });

  const controllerEnv = new Environment('ctrl', Environment.default);
  controllerEnv.vars.set('storage.path', scratch('ctrl'));
  const controllerNode = await createControllerNode({
    environment: controllerEnv,
    port: 0,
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
    controllerNode,
    peer,
    nodeId: BigInt(peer.peerAddress!.nodeId),
    controller: new MatterController({ node: controllerNode, log: () => {} }),
  };
}

async function waitFor(predicate: () => boolean, what: string, timeoutMs = 15_000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    if (predicate()) return;
    await new Promise(resolve => setTimeout(resolve, 25));
  }
  throw new Error(`timed out waiting for ${what}`);
}

describe('ICD check-ins, over a real commissioning', () => {
  let rig: Awaited<ReturnType<typeof harness>>;

  beforeEach(async () => {
    rig = await harness();
  });

  it('matter.js installs IcdClient on a peer that advertises IcdManagement', async () => {
    const { peer } = rig;
    await waitFor(() => peer.behaviors.has(IcdClient), 'IcdClient to be installed on the peer');

    const events = peer.eventsOf(IcdClient) as { checkedIn?: { on: unknown } };
    expect(typeof events.checkedIn?.on).toBe('function');
  });

  it('reports a check-in from the real peer, carrying its real node id', async () => {
    const { peer, nodeId, controller } = rig;
    await waitFor(() => peer.behaviors.has(IcdClient), 'IcdClient to be installed on the peer');

    const seen: IcdCheckIn[] = [];
    const stop = controller.watchIcdCheckIns(checkIn => seen.push(checkIn));
    teardown.push({ what: 'the check-in listener', close: async () => stop() });

    const events = peer.eventsOf(IcdClient) as {
      checkedIn: { emit: (checkIn: { counter: number; activeModeThreshold: number }) => void };
    };
    events.checkedIn.emit({ counter: 4242, activeModeThreshold: 300 });

    await waitFor(() => seen.length > 0, 'a check-in to reach the controller listener');
    expect(seen[0]).toEqual({ nodeId, icdCounter: 4242 });

    const json = new TextDecoder().decode(
      serializeDataEnvelope(
        SessionProtocol.createData(
          buildIcdCheckinPayload({ ...seen[0]!, subscriptionReestablishing: false }, new Date().toISOString()),
          'matterIcdCheckin',
        ),
      ),
    );
    expect(json).toContain(`"nodeId":${nodeId}`);
    expect(json).not.toContain('"nodeId":"');
    expect(json).toContain('"icdCounter":4242');
  });

  it('stops reporting once the watch is disposed', async () => {
    const { peer, controller } = rig;
    await waitFor(() => peer.behaviors.has(IcdClient), 'IcdClient to be installed on the peer');

    const seen: IcdCheckIn[] = [];
    const stop = controller.watchIcdCheckIns(checkIn => seen.push(checkIn));
    const events = peer.eventsOf(IcdClient) as {
      checkedIn: { emit: (checkIn: { counter: number; activeModeThreshold: number }) => void };
    };

    events.checkedIn.emit({ counter: 1, activeModeThreshold: 300 });
    await waitFor(() => seen.length === 1, 'the first check-in');

    stop();
    events.checkedIn.emit({ counter: 2, activeModeThreshold: 300 });
    await new Promise(resolve => setTimeout(resolve, 250));

    expect(seen).toHaveLength(1);
  });
});
