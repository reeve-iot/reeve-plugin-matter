import { Environment, NetworkClient, Seconds, ServerNode, VendorId } from '@matter/main';
import { SwitchServer } from '@matter/main/behaviors/switch';
import { Switch } from '@matter/main/clusters/switch';
import { GenericSwitchDevice } from '@matter/main/devices/generic-switch';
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
const SLOT = E2E_DISCRIMINATOR_SLOTS.switchEvent;

const SWITCH_CLUSTER = 0x003b;
const INITIAL_PRESS = 0x01;
const SHORT_RELEASE = 0x03;
const MULTI_PRESS_COMPLETE = 0x06;

const WILDCARD_ENDPOINT = 0xffff;
const WILDCARD_CLUSTER = 0xffffffff;

const FIRST_BUTTON_ENDPOINT = 1;
const SECOND_BUTTON_ENDPOINT = 2;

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

const MomentaryButton = GenericSwitchDevice.with(
  SwitchServer.with(
    Switch.Feature.MomentarySwitch,
    Switch.Feature.MomentarySwitchRelease,
    Switch.Feature.MomentarySwitchMultiPress,
  ),
);

async function harness() {
  const discriminator = nextDiscriminator(SLOT);
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'switch-dut',
    network: { port: 0 },
    commissioning: { passcode: PASSCODE, discriminator },
    basicInformation: {
      vendorId: VendorId(0xfff1),
      vendorName: 'Probe',
      productId: 0x8001,
      productName: 'Probe Remote',
    },
  });

  const first = await dut.add(MomentaryButton, {
    id: 'button-one',
    switch: { numberOfPositions: 2, multiPressMax: 2 },
  });
  const second = await dut.add(MomentaryButton, {
    id: 'button-two',
    switch: { numberOfPositions: 2, multiPressMax: 2 },
  });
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

  return {
    first,
    second,
    controllerNode,
    nodeId: BigInt(peer.peerAddress!.nodeId),
    frames,
    handler,
  };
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

async function press(button: { set: (state: object) => Promise<void> }): Promise<void> {
  await button.set({ switch: { rawPosition: 1 } });
  await button.set({ switch: { rawPosition: 0 } });
}

const settle = (ms: number): Promise<void> => new Promise(resolve => setTimeout(resolve, ms));

function onceMultiPressComplete(button: { events: { switch: { multiPressComplete: unknown } } }): Promise<void> {
  const observable = button.events.switch.multiPressComplete as {
    on: (handler: () => void) => void;
    off: (handler: () => void) => void;
  };
  return new Promise(resolve => {
    const handler = (): void => {
      observable.off(handler);
      resolve();
    };
    observable.on(handler);
  });
}

const EVENTS_PER_PRESS = 3n;

async function waitFor(predicate: () => boolean, what: string, timeoutMs = 20_000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    if (predicate()) return;
    await new Promise(resolve => setTimeout(resolve, 25));
  }
  throw new Error(`timed out waiting for ${what}`);
}

const wildcardSubscribe = (nodeId: bigint) => ({
  commandKind: 'matter.cluster.subscribe',
  correlationId: 'frame-id',
  payloadJson:
    `{"correlationId":"sub-switch","nodeId":${nodeId},"endpointId":${WILDCARD_ENDPOINT},`
    + `"clusterId":${WILDCARD_CLUSTER},"minIntervalFloorSeconds":0,"maxIntervalCeilingSeconds":10}`,
});

const switchEvents = (frames: EmittedFrame[], endpointId?: number): EmittedFrame[] =>
  frames.filter(
    f =>
      f.dataKind === 'matterClusterEvent'
      && f.payload['clusterId'] === SWITCH_CLUSTER
      && (endpointId === undefined || f.payload['endpointId'] === endpointId),
  );

const eventIdsOn = (frames: EmittedFrame[], endpointId: number): number[] =>
  switchEvents(frames, endpointId).map(f => Number(f.payload['eventId']));

describe('button presses, over a real commissioning', () => {
  let rig: Awaited<ReturnType<typeof harness>>;

  beforeEach(async () => {
    rig = await harness();
  });

  it('forwards a press on a Generic Switch endpoint as a matterClusterEvent frame', async () => {
    const { first, nodeId, frames, handler } = rig;

    const ack = await handler(wildcardSubscribe(nodeId), new AbortController().signal);
    expect(ack.success).toBe(true);

    await press(first);

    await waitFor(
      () => eventIdsOn(frames, FIRST_BUTTON_ENDPOINT).includes(INITIAL_PRESS),
      'an InitialPress frame from the first button',
    );

    await waitFor(
      () => {
        const ids = eventIdsOn(frames, FIRST_BUTTON_ENDPOINT);
        return ids.includes(SHORT_RELEASE) && ids.includes(MULTI_PRESS_COMPLETE);
      },
      'the ShortRelease and MultiPressComplete frames',
    );

    const complete = switchEvents(frames, FIRST_BUTTON_ENDPOINT)
      .find(f => Number(f.payload['eventId']) === MULTI_PRESS_COMPLETE)!;
    expect(complete.payload['correlationId']).toBe('00000000-0000-0000-0000-000000000000');
    const payload = JSON.parse(String(complete.payload['payloadJson'])) as Record<string, unknown>;
    expect(payload['1']).toBe(1);
  });

  it('attributes a press to the endpoint it happened on, with two switch endpoints on one node', async () => {
    const { second, nodeId, frames, handler } = rig;

    const ack = await handler(wildcardSubscribe(nodeId), new AbortController().signal);
    expect(ack.success).toBe(true);

    await press(second);

    await waitFor(
      () => eventIdsOn(frames, SECOND_BUTTON_ENDPOINT).includes(INITIAL_PRESS),
      'an InitialPress frame from the SECOND button',
    );

    expect(switchEvents(frames, FIRST_BUTTON_ENDPOINT)).toHaveLength(0);
  });

  it('delivers a press that matter.js had already drained before the adapter subscribed', async () => {
    const { first, controllerNode, nodeId, frames, handler } = rig;

    const markBefore = matterJsEventMark(controllerNode, nodeId);

    const pressComplete = onceMultiPressComplete(first);
    await press(first);
    await pressComplete;
    await waitFor(
      () => matterJsEventMark(controllerNode, nodeId) >= markBefore + EVENTS_PER_PRESS,
      'matter.js to decode all three events of the press',
      30_000,
    );
    const markAfterPress = matterJsEventMark(controllerNode, nodeId);

    expect(markAfterPress).toBeGreaterThanOrEqual(markBefore + EVENTS_PER_PRESS);
    expect(switchEvents(frames)).toHaveLength(0);

    expect((await handler(wildcardSubscribe(nodeId), new AbortController().signal)).success).toBe(true);

    await waitFor(
      () =>
        switchEvents(frames, FIRST_BUTTON_ENDPOINT).some(
          f =>
            Number(f.payload['eventId']) === MULTI_PRESS_COMPLETE
            && BigInt(String(f.payload['eventNumber'])) <= markAfterPress,
        ),
      'the already-drained press to reach the plugin from the device buffer',
    );
  });

  it('does not re-deliver a press after a resubscribe', async () => {
    const { first, nodeId, frames, handler } = rig;

    expect((await handler(wildcardSubscribe(nodeId), new AbortController().signal)).success).toBe(true);
    await press(first);
    await waitFor(
      () => eventIdsOn(frames, FIRST_BUTTON_ENDPOINT).includes(MULTI_PRESS_COMPLETE),
      'the first press to be forwarded',
    );

    const delivered = switchEvents(frames).length;
    const highest = switchEvents(frames)
      .map(f => BigInt(String(f.payload['eventNumber'])))
      .reduce((a, b) => (b > a ? b : a), 0n);

    expect((await handler(wildcardSubscribe(nodeId), new AbortController().signal)).success).toBe(true);

    await settle(2_000);

    const replayed = switchEvents(frames).filter(
      f => BigInt(String(f.payload['eventNumber'])) <= highest,
    );
    expect(replayed).toHaveLength(delivered);
  });
});
