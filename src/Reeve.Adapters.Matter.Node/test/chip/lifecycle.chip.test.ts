import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, wireJson, type Commissioned } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import { valueOf } from './nodeModel.js';

const PLUG_ENDPOINT = 1;
const ON_OFF = 0x0006;
const ON_OFF_ATTRIBUTE = 0x0000;
const TOGGLE = 0x02;
const OPERATIONAL_CREDENTIALS = 0x003e;
const ROOT_ENDPOINT = 0;
const FABRICS = 0x0001;
const CURRENT_FABRIC_INDEX = 0x0005;
const PEER_UNREACHABLE = 'peer_unreachable';
const RETURN_TIMEOUT_MS = 150_000;
const SCENARIO_TIMEOUT_MS = 360_000;

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let commissioned: Commissioned;

async function onOff(): Promise<boolean> {
  return valueOf(await rig.read(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, [ON_OFF_ATTRIBUTE]), ON_OFF_ATTRIBUTE) as boolean;
}

async function fabricOfController(): Promise<string> {
  const read = await rig.read(commissioned.nodeId, ROOT_ENDPOINT, OPERATIONAL_CREDENTIALS, [FABRICS, CURRENT_FABRIC_INDEX]);
  return wireJson({ fabrics: valueOf(read, FABRICS), index: valueOf(read, CURRENT_FABRIC_INDEX) });
}

const onOffReport = (value: boolean) => (frame: { dataKind: string; payload: Readonly<Record<string, unknown>> }): boolean =>
  frame.dataKind === 'matterClusterSubscribeEvent'
  && frame.payload['endpointId'] === PLUG_ENDPOINT
  && frame.payload['clusterId'] === ON_OFF
  && frame.payload['attributeId'] === ON_OFF_ATTRIBUTE
  && frame.payload['valueJson'] === String(value);

const BASIC_INFORMATION = 0x0028;
const START_UP = 0x00;

const deviceStartUp = (frame: { dataKind: string; payload: Readonly<Record<string, unknown>> }): boolean =>
  frame.dataKind === 'matterClusterEvent'
  && frame.payload['endpointId'] === ROOT_ENDPOINT
  && frame.payload['clusterId'] === BASIC_INFORMATION
  && frame.payload['eventId'] === START_UP;

const subscriptionEstablished = (frame: { dataKind: string }): boolean => frame.dataKind === 'matterSubscriptionEstablished';

function reachability() {
  const entry = rig.controller.nodeReachability(new Date().toISOString()).nodes
    .find(node => node.nodeId === commissioned.nodeId);
  expect(entry, 'the commissioned node in the reachability snapshot').toBeDefined();
  return entry!;
}


async function deviceSetsOnOff(target: boolean): Promise<void> {
  const mark = rig.frames.length;
  await device.pipe({ Name: 'SetOnOff', EndpointId: PLUG_ENDPOINT, OnOff: target });
  await rig.waitForFrame(onOffReport(target), `the report of OnOff ${target}`, mark);
}

beforeAll(async () => {
  device = await ChipDevice.start({
    app: 'all-devices-app',
    args: ['--device', `on-off-plug-in-unit:${PLUG_ENDPOINT}`],
    pipe: true,
  });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device);
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
});

afterAll(async () => {
  await closeAll(teardown);
}, 120_000);

describe('reachability across a container stop and restart, where only a sustained subscription reports itself live again', () => {
  it('lists the node as unreachable and refuses a command while the container is stopped, then serves the first operation once the adapter reports the subscription live again', async () => {
    expect(reachability().isReachable).toBe(true);

    await device.stop();
    const refused = await rig.invoke(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, TOGGLE);
    expect(refused.success).toBe(false);
    expect(refused.errorCode).toBe(PEER_UNREACHABLE);
    expect(reachability().isReachable).toBe(false);

    const mark = rig.frames.length;
    await device.start();
    await rig.waitForFrame(subscriptionEstablished, 'the adapter to report its subscription live again', mark, RETURN_TIMEOUT_MS);

    const before = await onOff();
    const toggled = await rig.invoke(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, TOGGLE);
    expect(toggled.success, toggled.errorMessage).toBe(true);
    expect(await onOff()).toBe(!before);
    expect(reachability().isReachable).toBe(true);
  }, SCENARIO_TIMEOUT_MS);
});

describe('restart with persisted KVS, where the device resumes the subscription the adapter still holds', () => {
  it('keeps the fabric and the OnOff value, delivers a device-side change without a new subscribe, and serves an operation', async () => {
    const persisted = !(await onOff());
    await deviceSetsOnOff(persisted);
    const fabricBefore = await fabricOfController();

    await device.stop('kill');
    const mark = rig.frames.length;
    await device.start();
    await rig.waitForFrame(deviceStartUp, 'the StartUp event of the restarted device through the adapter\'s subscription', mark, RETURN_TIMEOUT_MS);

    expect(await fabricOfController()).toBe(fabricBefore);
    expect(await onOff()).toBe(persisted);

    await deviceSetsOnOff(!persisted);

    const toggled = await rig.invoke(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, TOGGLE);
    expect(toggled.success, toggled.errorMessage).toBe(true);
    expect(await onOff()).toBe(persisted);
  }, SCENARIO_TIMEOUT_MS);
});
