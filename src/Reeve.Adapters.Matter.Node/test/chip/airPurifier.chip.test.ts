import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, parseExact } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  REPORT,
  ROOT_ENDPOINT,
  type NodeActivity,
  deviceTypesIn,
  isReport,
  partsIn,
  required,
  scalarAttributesOf,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const PURIFIER_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const AIR_PURIFIER_ENTRY = 'air-purifier';

const COMPOSED_DEVICES = [
  { endpoint: 2, spec: 'AirQualitySensor' },
  { endpoint: 3, spec: 'TemperatureSensor' },
  { endpoint: 4, spec: 'HumiditySensor' },
  { endpoint: 5, spec: 'Thermostat' },
] as const;

const IDENTIFY = 0x0003;
const GROUPS = 0x0004;
const THERMOSTAT = 0x0201;
const FAN_CONTROL = 0x0202;
const HEPA_FILTER_MONITORING = 0x0071;

const SDK_MISSING_CLUSTERS = new Map<number, readonly number[]>([[5, [GROUPS]]]);

const SDK_UNREADABLE_CLUSTERS = new Map<number, readonly number[]>([
  [1, [IDENTIFY]],
  [2, [IDENTIFY]],
  [3, [IDENTIFY]],
  [4, [IDENTIFY]],
  [5, [IDENTIFY, THERMOSTAT]],
]);

const FAN_MODE = 0x0000;
const PERCENT_SETTING = 0x0002;
const PERCENT_CURRENT = 0x0003;
const SPEED_MAX = 0x0004;
const SPEED_SETTING = 0x0005;
const FEATURE_MAP = 0xfffc;
const STEP = 0x00;

const FEATURE_MULTI_SPEED = 1 << 0;
const FEATURE_AUTO = 1 << 1;
const FEATURE_STEP = 1 << 4;

const FAN_MODE_OFF = 0;
const FAN_MODE_HIGH = 3;
const FAN_MODE_AUTO = 5;
const STEP_INCREASE = 0;
const MAX_PERCENT = 100;
const TARGET_PERCENT = 30;

const CONDITION = 0x0000;
const LAST_CHANGED_TIME = 0x0004;
const RESET_CONDITION = 0x00;
const FEATURE_CONDITION = 1 << 0;
const FULL_CONDITION = 100;

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

async function read(clusterId: number, attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, PURIFIER_ENDPOINT, clusterId, [attributeId]), attributeId);
}

async function fan(attributeId: number): Promise<unknown> {
  return read(FAN_CONTROL, attributeId);
}

async function expectFanFeatures(features: number): Promise<void> {
  expect(Number(await fan(FEATURE_MAP)) & features).toBe(features);
}

const fanReport = (attributeId: number, value: unknown) =>
  isReport(PURIFIER_ENDPOINT, FAN_CONTROL, attributeId, JSON.stringify(value));

async function writeFan(attributeId: number, value: unknown, then: readonly [number, unknown][]): Promise<void> {
  const mark = rig.frames.length;
  const result = await rig.write(commissioned.nodeId, PURIFIER_ENDPOINT, FAN_CONTROL, attributeId, value);
  expect(result.success, result.errorMessage).toBe(true);
  for (const [reported, expected] of then) {
    await rig.waitForFrame(fanReport(reported, expected), `fan attribute ${reported} at ${JSON.stringify(expected)}`, mark);
  }
}

async function settleFanMode(mode: number): Promise<void> {
  if (await fan(FAN_MODE) !== mode) await writeFan(FAN_MODE, mode, [[FAN_MODE, mode]]);
}

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'chip-air-purifier-app' });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device.qrPayload);
  capture = new NodeCapture(rig, commissioned.nodeId);
  activity = await capture.activity();
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
});

beforeEach(({ onTestFailed }) => {
  onTestFailed(() => capture.noteFailure());
});

afterAll(async () => {
  await closeAll(teardown);
  capture?.writeIfRequested('chip-air-purifier-app', [ROOT_NODE_ENTRY, AIR_PURIFIER_ENTRY]);
}, 120_000);

describe('the SDK air purifier app, through the adapter handlers', () => {
  it('is an Air Purifier composed of its sensors and thermostat, each with its mandatory clusters (Device Library, Air Purifier)', async () => {
    const purifier = await capture.descriptorOf(PURIFIER_ENDPOINT);
    expect(deviceTypesIn(purifier)).toContain(specDeviceType('AirPurifier').id);
    expect(serversIn(purifier)).toEqual(expect.arrayContaining(required('AirPurifier', 'serverCluster', activity)));
    expect(partsIn(purifier)).toEqual(expect.arrayContaining(COMPOSED_DEVICES.map(device => device.endpoint)));

    for (const { endpoint, spec } of COMPOSED_DEVICES) {
      const composed = await capture.descriptorOf(endpoint);
      expect(deviceTypesIn(composed)).toContain(specDeviceType(spec).id);
      const missing = SDK_MISSING_CLUSTERS.get(endpoint) ?? [];
      const requiredClusters = required(spec, 'serverCluster', activity);
      expect(serversIn(composed)).toEqual(expect.arrayContaining(requiredClusters.filter(id => !missing.includes(id))));
      for (const id of missing) {
        expect(requiredClusters).toContain(id);
        expect(serversIn(composed), `the SDK now serves cluster ${id} on endpoint ${endpoint}; drop the deviation`)
          .not.toContain(id);
      }
    }
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(AIR_PURIFIER_ENTRY, await capture.tree(PURIFIER_ENDPOINT));
  });

  it('answers a read of every attribute its clusters list, but for the SDK deviations (Core: Global Elements, AttributeList)', async () => {
    const expected = await scalarAttributesOf(rig, commissioned.nodeId, SDK_UNREADABLE_CLUSTERS);
    const unreadable = await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT));
    expect(unreadable.sort(), 'the attributes the SDK example lists but fails to read; drop what the SDK fixes')
      .toEqual(expected.sort());
  });

  it('runs at full speed in High and stops in Off (Fan Control: FanMode)', async () => {
    await expectFanFeatures(FEATURE_MULTI_SPEED);
    const speedMax = Number(await fan(SPEED_MAX));
    await settleFanMode(FAN_MODE_OFF);
    await writeFan(FAN_MODE, FAN_MODE_HIGH, [[PERCENT_SETTING, MAX_PERCENT], [SPEED_SETTING, speedMax]]);
    await writeFan(FAN_MODE, FAN_MODE_OFF, [[PERCENT_SETTING, 0], [SPEED_SETTING, 0]]);
  });

  it('derives the speed from a percent setting and the percent from a speed setting (Fan Control: PercentSetting, SpeedSetting)', async () => {
    await expectFanFeatures(FEATURE_MULTI_SPEED);
    const speedMax = Number(await fan(SPEED_MAX));
    await writeFan(PERCENT_SETTING, TARGET_PERCENT, [[SPEED_SETTING, Math.ceil(speedMax * TARGET_PERCENT / MAX_PERCENT)]]);
    const speed = Math.ceil(speedMax * TARGET_PERCENT / MAX_PERCENT) - 1;
    await writeFan(SPEED_SETTING, speed, [[PERCENT_SETTING, Math.floor(speed * MAX_PERCENT / speedMax)]]);
  });

  it('refuses a percent setting above 100 with CONSTRAINT_ERROR (Fan Control: PercentSetting)', async () => {
    const before = await fan(PERCENT_SETTING);
    const result = await rig.write(commissioned.nodeId, PURIFIER_ENDPOINT, FAN_CONTROL, PERCENT_SETTING, MAX_PERCENT + 1);
    expect(result.success).toBe(false);
    expect(result.errorMessage).toMatch(/CONSTRAINT_ERROR/);
    expect(await fan(PERCENT_SETTING)).toBe(before);
  });

  it('steps one speed up on Step (Fan Control: Step)', async () => {
    await expectFanFeatures(FEATURE_MULTI_SPEED | FEATURE_STEP);
    await writeFan(SPEED_SETTING, 1, [[SPEED_SETTING, 1]]);

    const mark = rig.frames.length;
    const result = await rig.invoke(commissioned.nodeId, PURIFIER_ENDPOINT, FAN_CONTROL, STEP, { '0': STEP_INCREASE });
    expect(result.success, result.errorMessage).toBe(true);
    await rig.waitForFrame(fanReport(SPEED_SETTING, 2), 'SpeedSetting 2', mark);
  });

  it('clears its settings in Auto and reports a PercentCurrent above 100, an SDK deviation (Fan Control: FanMode, PercentCurrent)', async () => {
    await expectFanFeatures(FEATURE_MULTI_SPEED | FEATURE_AUTO);
    await settleFanMode(FAN_MODE_OFF);
    await writeFan(FAN_MODE, FAN_MODE_AUTO, [[PERCENT_SETTING, null], [SPEED_SETTING, null]]);
    expect(Number(await fan(PERCENT_CURRENT)), 'the SDK now keeps PercentCurrent within 0..100 in Auto; assert the constraint')
      .toBeGreaterThan(MAX_PERCENT);
  });

  it('restores its HEPA filter condition on ResetCondition and stamps the change (Resource Monitoring: ResetCondition)', async () => {
    expect(Number(await read(HEPA_FILTER_MONITORING, FEATURE_MAP)) & FEATURE_CONDITION).toBe(FEATURE_CONDITION);
    const before = await read(HEPA_FILTER_MONITORING, LAST_CHANGED_TIME);

    const mark = rig.frames.length;
    const result = await rig.invoke(commissioned.nodeId, PURIFIER_ENDPOINT, HEPA_FILTER_MONITORING, RESET_CONDITION);
    expect(result.success, result.errorMessage).toBe(true);
    const stamped = await rig.waitForFrame(
      frame => frame.dataKind === REPORT
        && frame.payload['endpointId'] === PURIFIER_ENDPOINT
        && frame.payload['clusterId'] === HEPA_FILTER_MONITORING
        && frame.payload['attributeId'] === LAST_CHANGED_TIME,
      'a LastChangedTime report',
      mark,
    );
    expect(parseExact(stamped.payload['valueJson'] as string)).not.toEqual(before);
    expect(await read(HEPA_FILTER_MONITORING, CONDITION)).toBe(FULL_CONDITION);
  });
});
