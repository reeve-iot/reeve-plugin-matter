import { PeerSet } from '@matter/main/protocol';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import { valueOf } from './nodeModel.js';

const PLUG_ENDPOINT = 1;
const ON_OFF = 0x0006;
const ON_OFF_ATTRIBUTE = 0x0000;
const PEER_UNREACHABLE = 'peer_unreachable';

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let commissioned: Commissioned;

async function onOff(): Promise<boolean> {
  return valueOf(await rig.read(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, [ON_OFF_ATTRIBUTE]), ON_OFF_ATTRIBUTE) as boolean;
}

const SESSION_TIMEOUT_MS = 90_000;

function peer() {
  for (const candidate of rig.node.env.get(PeerSet)) {
    if (candidate.address !== undefined && BigInt(candidate.address.nodeId) === commissioned.nodeId) return candidate;
  }
  throw new Error('the commissioned node is not a peer of the controller');
}

async function untilSessionReturns(): Promise<void> {
  const node = peer();
  if (node.hasSession) return;
  await new Promise<void>((resolve, reject) => {
    const timer = setTimeout(() => {
      node.sessions.added.off(onSession);
      reject(new Error(`no session to the node opened ${SESSION_TIMEOUT_MS} ms after the device started`));
    }, SESSION_TIMEOUT_MS);
    const onSession = (): void => {
      clearTimeout(timer);
      node.sessions.added.off(onSession);
      resolve();
    };
    node.sessions.added.on(onSession);
  });
}

async function onOffAfterRestart(): Promise<boolean> {
  try {
    return await onOff();
  } catch (error) {
    if (!/unreachable/.test(String(error))) throw error;
  }
  await untilSessionReturns();
  return onOff();
}

const onOffReport = (value: boolean) => (frame: { dataKind: string; payload: Readonly<Record<string, unknown>> }): boolean =>
  frame.dataKind === 'matterClusterSubscribeEvent'
  && frame.payload['endpointId'] === PLUG_ENDPOINT
  && frame.payload['clusterId'] === ON_OFF
  && frame.payload['attributeId'] === ON_OFF_ATTRIBUTE
  && frame.payload['valueJson'] === String(value);

function reachability() {
  const entry = rig.controller.nodeReachability(new Date().toISOString()).nodes
    .find(node => node.nodeId === commissioned.nodeId);
  expect(entry, 'the commissioned node in the reachability snapshot').toBeDefined();
  return entry!;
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

describe('an SDK on/off plug-in unit that stops and starts again with its stored fabric, through the adapter handlers', () => {
  it('reports a device-side change to the subscriber before the device stops', async () => {
    expect(reachability().isReachable).toBe(true);
    const target = !(await onOff());
    const mark = rig.frames.length;
    await device.pipe({ Name: 'SetOnOff', EndpointId: PLUG_ENDPOINT, OnOff: target });
    await rig.waitForFrame(onOffReport(target), `the report of OnOff ${target}`, mark);
  });

  it('refuses a command to a stopped device as unreachable and lists the node as not reachable', async () => {
    await device.stop();
    const result = await rig.invoke(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, 0x02);
    expect(result.success).toBe(false);
    expect(result.errorCode).toBe(PEER_UNREACHABLE);
    expect(reachability().isReachable).toBe(false);
  });

  it('answers reads again once the same device starts, from its stored fabric and without recommissioning', async () => {
    const logMark = device.log().length;
    await device.start();
    expect(typeof (await onOffAfterRestart())).toBe('boolean');
    expect(reachability().isReachable).toBe(true);
    expect(device.log().slice(logMark)).not.toMatch(/Commissioning complete|CommissioningComplete/);
  });

  it('delivers a device-side change made after the restart once the subscription is established again', async () => {
    const resubscribed = await rig.subscribeAll(commissioned.nodeId);
    expect(resubscribed.success, resubscribed.errorMessage).toBe(true);
    const target = !(await onOff());
    const mark = rig.frames.length;
    await device.pipe({ Name: 'SetOnOff', EndpointId: PLUG_ENDPOINT, OnOff: target });
    await rig.waitForFrame(onOffReport(target), `the report of OnOff ${target} after the restart`, mark);
    expect(await onOff()).toBe(target);
  });
});
