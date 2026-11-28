import { Environment, NetworkClient, ServerNode, Seconds, VendorId } from '@matter/main';
import { ContactSensorDevice } from '@matter/main/devices/contact-sensor';
import { BooleanStateServer } from '@matter/main/behaviors/boolean-state';
import { BooleanState } from '@matter/main/clusters/boolean-state';
import { SessionProtocol } from '@reeve-iot/workload-client';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import { serializeDataEnvelope } from '../../src/session/dataEnvelopeJson.js';
import {
  SubscriptionRegistry,
  createClusterSubscribeHandler,
} from '../../src/session/handlers/clusterSubscribe.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.clusterEvent;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const BOOLEAN_STATE = 0x0045;
const STATE_CHANGE_EVENT = 0x00;
const SENSOR_ENDPOINT = 1;

const teardown: Closeable[] = [];

afterEach(async () => {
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

async function harness() {
  const discriminator = nextDiscriminator(SLOT);
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'event-dut',
    network: { port: DUT_PORT },
    commissioning: { passcode: PASSCODE, discriminator },
    basicInformation: {
      vendorId: VendorId(0xfff1),
      vendorName: 'Probe',
      productId: 0x8000,
      productName: 'Probe Contact',
    },
  });

  const sensor = await dut.add(
    ContactSensorDevice.with(BooleanStateServer.with(BooleanState.Feature.ChangeEvent)),
    { id: 'sensor', booleanState: { stateValue: false } },
  );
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

  const frames: EmittedFrame[] = [];
  const registry = new SubscriptionRegistry();
  teardown.push({ what: 'the subscription registry', close: () => registry.closeAll() });

  const controller = new MatterController({ node: controllerNode, log: () => {} });

  const handler = createClusterSubscribeHandler(
    {
      getController: () => controller,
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

  return { sensor, controllerNode, nodeId: BigInt(peer.peerAddress!.nodeId), frames, handler };
}

function matterJsEventMark(node: ServerNode, nodeId: bigint): bigint {
  for (const peer of node.peers) {
    const address = peer.peerAddress;
    if (address !== undefined && BigInt(address.nodeId) === nodeId) {
      return BigInt(peer.stateOf(NetworkClient).maxEventNumber);
    }
  }
  return 0n;
}

async function waitFor(predicate: () => boolean, what: string, timeoutMs = 15_000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    if (predicate()) return;
    await new Promise(resolve => setTimeout(resolve, 25));
  }
  throw new Error(`timed out waiting for ${what}`);
}

const subscribeFrame = (nodeId: bigint, extra = '') => ({
  commandKind: 'matter.cluster.subscribe',
  correlationId: 'frame-id',
  payloadJson: `{"correlationId":"sub-ev","nodeId":${nodeId},"endpointId":${SENSOR_ENDPOINT},"clusterId":${BOOLEAN_STATE},"minIntervalFloorSeconds":1,"maxIntervalCeilingSeconds":10${extra}}`,
});

const eventFrames = (frames: EmittedFrame[]): EmittedFrame[] =>
  frames.filter(f => f.dataKind === 'matterClusterEvent');

describe('cluster events, over a real commissioning', () => {
  let rig: Awaited<ReturnType<typeof harness>>;

  beforeEach(async () => {
    rig = await harness();
  });

  it('pushes a real device event as a matterClusterEvent DATA frame', async () => {
    const { sensor, nodeId, frames, handler } = rig;

    const ack = await handler(subscribeFrame(nodeId), new AbortController().signal);
    expect(ack.success).toBe(true);

    await sensor.set({ booleanState: { stateValue: true } });

    await waitFor(() => eventFrames(frames).length > 0, 'a cluster event frame');

    const event = eventFrames(frames)[0]!;
    expect(event.payload['clusterId']).toBe(BOOLEAN_STATE);
    expect(event.payload['eventId']).toBe(STATE_CHANGE_EVENT);
    expect(event.payload['endpointId']).toBe(SENSOR_ENDPOINT);

    expect(event.payload['correlationId']).toBe('00000000-0000-0000-0000-000000000000');
    expect('subscriptionId' in event.payload).toBe(false);

    expect(JSON.parse(String(event.payload['payloadJson']))).toEqual({ '0': true });

    expect(rawField(event.json, 'nodeId')).toBe(String(nodeId));
    expect(event.json).not.toContain('"nodeId":"');
    expect(Number(rawField(event.json, 'eventNumber'))).toBeGreaterThanOrEqual(0);
    expect(event.json).not.toContain('"eventNumber":"');

    expect(event.payload['priority']).toBe(1);
    expect(typeof event.payload['timestamp']).toBe('string');
  });

  it('▶ a re-subscribe does NOT replay the device’s stored event log', async () => {
    const { sensor, nodeId, frames, handler } = rig;

    await handler(subscribeFrame(nodeId), new AbortController().signal);
    for (const value of [true, false, true]) {
      await sensor.set({ booleanState: { stateValue: value } });
    }
    await waitFor(() => eventFrames(frames).length >= 3, 'three live events');
    const beforeResubscribe = eventFrames(frames).length;

    await handler(
      { ...subscribeFrame(nodeId), payloadJson: subscribeFrame(nodeId).payloadJson.replace('sub-ev', 'sub-ev2') },
      new AbortController().signal,
    );
    await new Promise(resolve => setTimeout(resolve, 2_000));

    const replayed = eventFrames(frames).length - beforeResubscribe;
    expect(
      replayed,
      `a re-subscribe replayed ${replayed} stored events; the plugin cannot distinguish those from live ones`,
    ).toBe(0);
  });

  it('sends NO events when the request switched them off', async () => {
    const { sensor, nodeId, frames, handler } = rig;

    const ack = await handler(subscribeFrame(nodeId, ',"includeEvents":false'), new AbortController().signal);
    expect(ack.success).toBe(true);

    await sensor.set({ booleanState: { stateValue: true } });

    await waitFor(
      () => frames.some(f => f.dataKind === 'matterClusterSubscribeEvent'),
      'the attribute report, which must still arrive',
    );
    await new Promise(resolve => setTimeout(resolve, 1_500));
    expect(eventFrames(frames)).toHaveLength(0);
  });

  it('delivers an event that matter.js had already drained before the subscribe', async () => {
    const { sensor, controllerNode, nodeId, frames, handler } = rig;

    const markBefore = matterJsEventMark(controllerNode, nodeId);

    await sensor.set({ booleanState: { stateValue: true } });

    await waitFor(
      () => matterJsEventMark(controllerNode, nodeId) > markBefore,
      "matter.js's own subscription to drain the StateChange event",
    );

    const ack = await handler(subscribeFrame(nodeId), new AbortController().signal);
    expect(ack.success).toBe(true);

    await waitFor(
      () => eventFrames(frames).length > 0,
      'the buffered event to reach the plugin (the adapter must not inherit a floor it did not earn)',
    );

    const event = eventFrames(frames)[0]!;
    expect(event.payload['clusterId']).toBe(BOOLEAN_STATE);
    expect(event.payload['eventId']).toBe(STATE_CHANGE_EVENT);
  });
});
