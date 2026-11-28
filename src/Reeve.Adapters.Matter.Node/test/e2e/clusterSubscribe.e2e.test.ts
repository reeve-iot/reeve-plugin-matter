import { Environment, ServerNode, Seconds, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { SessionProtocol } from '@reeve-iot/workload-client';
import { afterAll, afterEach, beforeEach, describe, expect, it } from 'vitest';

import { serializeDataEnvelope } from '../../src/session/dataEnvelopeJson.js';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import {
  SubscriptionRegistry,
  createClusterSubscribeHandler,
} from '../../src/session/handlers/clusterSubscribe.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.clusterSubscribe;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const ON_OFF = 0x06;
const LIGHT_ENDPOINT = 1;

const teardown: Closeable[] = [];

afterAll(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

interface EmittedFrame {
  readonly dataKind: string;
  readonly payload: Record<string, unknown>;
  readonly json: string;
}

function rawField(json: string, name: string): string | undefined {
  return new RegExp(`"${name}":(-?\\d+)`).exec(json)?.[1];
}

async function commissionedPair() {
  const discriminator = nextDiscriminator(SLOT);
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'sub-dut',
    network: { port: DUT_PORT },
    commissioning: { passcode: PASSCODE, discriminator },
    basicInformation: {
      vendorId: VendorId(0xfff1),
      vendorName: 'Probe',
      productId: 0x8000,
      productName: 'Probe Light',
    },
  });
  const light = await dut.add(OnOffLightDevice, { id: 'light' });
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

  return { light, controllerNode, nodeId: BigInt(peer.peerAddress!.nodeId) };
}

function sink(controllerNode: Awaited<ReturnType<typeof commissionedPair>>['controllerNode']) {
  const frames: EmittedFrame[] = [];
  const registry = new SubscriptionRegistry();

  const handler = createClusterSubscribeHandler(
    {
      getController: () => new MatterController({ node: controllerNode, log: () => {} }),
      emitData: async (payload, dataKind) => {
        frames.push({
          dataKind,
          payload: payload as Record<string, unknown>,
          json: new TextDecoder().decode(serializeDataEnvelope(SessionProtocol.createData(payload, dataKind))),
        });
        return true;
      },
      log: () => {},
    },
    registry,
  );

  return { frames, handler, registry };
}

async function waitFor(predicate: () => boolean, what: string, timeoutMs = 15_000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    if (predicate()) return;
    await new Promise(resolve => setTimeout(resolve, 25));
  }
  throw new Error(`timed out waiting for ${what}`);
}

describe('cluster.subscribe, over a real commissioning', () => {
  let commissioned: Awaited<ReturnType<typeof commissionedPair>> | undefined;
  let rig: Awaited<ReturnType<typeof commissionedPair>> & ReturnType<typeof sink>;

  beforeEach(async () => {
    commissioned ??= await commissionedPair();
    await commissioned.light.set({ onOff: { onOff: false } });
    rig = { ...commissioned, ...sink(commissioned.controllerNode) };
  });

  afterEach(async () => {
    await rig.registry.closeAll();
  });

  it('acknowledges with a real subscriptionId and then pushes reports as DATA frames', async () => {
    const { light, nodeId, frames, handler } = rig;

    const ack = await handler(
      {
        commandKind: 'matter.cluster.subscribe',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"sub-1","nodeId":${nodeId},"endpointId":${LIGHT_ENDPOINT},"clusterId":${ON_OFF},"minIntervalFloorSeconds":1,"maxIntervalCeilingSeconds":10}`,
      },
      new AbortController().signal,
    );

    expect(ack.success).toBe(true);
    expect(ack.correlationId).toBe('sub-1');

    const ackPayload = JSON.parse(ack.payloadJson!) as { subscriptionId: number };
    expect(typeof ackPayload.subscriptionId).toBe('number');
    expect(ackPayload.subscriptionId).not.toBe(0);

    const before = frames.length;
    await light.set({ onOff: { onOff: true } });

    await waitFor(
      () =>
        frames
          .slice(before)
          .some(f => f.payload['attributeId'] === 0 && f.payload['valueJson'] === 'true'),
      'a subscription report carrying the new value',
    );

    const report = frames.slice(before).find(f => f.payload['attributeId'] === 0)!;
    expect(report.dataKind).toBe('matterClusterSubscribeEvent');
    expect(report.payload['correlationId']).toBe('sub-1');
    expect(report.payload['subscriptionId']).toBe(ackPayload.subscriptionId);
    expect(report.payload['clusterId']).toBe(ON_OFF);
    expect(report.payload['endpointId']).toBe(LIGHT_ENDPOINT);
    expect(typeof report.payload['timestamp']).toBe('string');
    expect(rawField(report.json, 'nodeId')).toBe(String(nodeId));
    expect(report.json).not.toContain(`"nodeId":"`);
  });

  it('stamps a monotonic seq across reports so a gap is detectable', async () => {
    const { light, nodeId, frames, handler } = rig;

    await handler(
      {
        commandKind: 'matter.cluster.subscribe',
        correlationId: 'sub-2',
        payloadJson: `{"correlationId":"sub-2","nodeId":${nodeId},"endpointId":${LIGHT_ENDPOINT},"clusterId":${ON_OFF},"minIntervalFloorSeconds":1,"maxIntervalCeilingSeconds":10}`,
      },
      new AbortController().signal,
    );

    for (const value of [true, false, true, false]) {
      const before = frames.length;
      await light.set({ onOff: { onOff: value } });
      await waitFor(() => frames.length > before, `a report after setting onOff=${value}`).catch(
        () => undefined,
      );
    }

    const seqs = frames.map(f => rawField(f.json, 'seq')).filter((s): s is string => s !== undefined);
    expect(seqs.length).toBeGreaterThanOrEqual(2);
    for (let i = 1; i < seqs.length; i++) {
      expect(BigInt(seqs[i]!) > BigInt(seqs[i - 1]!)).toBe(true);
    }
    expect(seqs[0]).toBe('1');
  });

  it('serves the WILDCARD subscribe the plugin actually sends', async () => {
    const { light, nodeId, frames, handler } = rig;

    const ack = await handler(
      {
        commandKind: 'matter.cluster.subscribe',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"sub-wild","nodeId":${nodeId},"endpointId":65535,"clusterId":4294967295,"minIntervalFloorSeconds":1,"maxIntervalCeilingSeconds":10}`,
      },
      new AbortController().signal,
    );
    expect(ack.success, ack.errorMessage).toBe(true);

    const before = frames.length;
    await light.set({ onOff: { onOff: true } });
    await waitFor(
      () =>
        frames.slice(before).some(f => f.payload['clusterId'] === ON_OFF && f.payload['valueJson'] === 'true'),
      'a change report from the wildcard subscription',
    );

    const report = frames.slice(before).find(f => f.payload['clusterId'] === ON_OFF)!;
    expect(report.payload['endpointId']).toBe(LIGHT_ENDPOINT);
    expect(rawField(report.json, 'nodeId')).toBe(String(nodeId));
  });

  it('replaces a subscription for the same scope rather than stacking a second one', async () => {
    const { nodeId, handler, registry } = rig;

    const subscribe = (correlationId: string) =>
      handler(
        {
          commandKind: 'matter.cluster.subscribe',
          correlationId: 'frame-id',
          payloadJson: `{"correlationId":"${correlationId}","nodeId":${nodeId},"endpointId":${LIGHT_ENDPOINT},"clusterId":${ON_OFF},"minIntervalFloorSeconds":1,"maxIntervalCeilingSeconds":10}`,
        },
        new AbortController().signal,
      );

    const first = await subscribe('sub-a');
    expect(first.success).toBe(true);
    expect(registry.size).toBe(1);

    const second = await subscribe('sub-b');
    expect(second.success).toBe(true);
    expect(registry.size).toBe(1);

    const firstId = (JSON.parse(first.payloadJson!) as { subscriptionId: number }).subscriptionId;
    const secondId = (JSON.parse(second.payloadJson!) as { subscriptionId: number }).subscriptionId;
    expect(secondId).not.toBe(firstId);
  });

  it('answers unknown_node with subscriptionId zero rather than throwing', async () => {
    const { handler } = rig;

    const response = await handler(
      {
        commandKind: 'matter.cluster.subscribe',
        correlationId: 'frame-id',
        payloadJson: `{"correlationId":"sub-3","nodeId":1311768467294899326,"endpointId":1,"clusterId":6}`,
      },
      new AbortController().signal,
    );

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('unknown_node');
    const payload = JSON.parse(response.payloadJson!) as { subscriptionId: number };
    expect(payload.subscriptionId).toBe(0);
  });

  it('closes live subscriptions on shutdown', async () => {
    const { nodeId, handler, registry } = rig;

    await handler(
      {
        commandKind: 'matter.cluster.subscribe',
        correlationId: 'sub-4',
        payloadJson: `{"correlationId":"sub-4","nodeId":${nodeId},"endpointId":${LIGHT_ENDPOINT},"clusterId":${ON_OFF}}`,
      },
      new AbortController().signal,
    );

    expect(registry.size).toBe(1);
    await registry.closeAll();
    expect(registry.size).toBe(0);
  });

  it('pushes a DATA frame for an IDLE device within its negotiated interval, which is what stamps push-freshness', async () => {
    const { nodeId, frames, handler } = rig;

    const ack = await handler(
      {
        commandKind: 'matter.cluster.subscribe',
        correlationId: 'keepalive',
        payloadJson: `{"correlationId":"keepalive","nodeId":${nodeId},"endpointId":${LIGHT_ENDPOINT},"clusterId":${ON_OFF},"minIntervalFloorSeconds":1,"maxIntervalCeilingSeconds":3}`,
      },
      new AbortController().signal,
    );
    expect(ack.success).toBe(true);

    const before = frames.length;

    await waitFor(
      () => frames.length > before,
      'a keep-alive DATA frame from an idle device within its negotiated send interval',
      30_000,
    );

    const keepAlive = frames[before]!;
    expect(keepAlive.dataKind).toBe('matterSubscriptionKeepAlive');
    expect(keepAlive.payload['correlationId']).toBe('keepalive');
    expect(rawField(keepAlive.json, 'nodeId')).toBe(String(nodeId));
  });
});
