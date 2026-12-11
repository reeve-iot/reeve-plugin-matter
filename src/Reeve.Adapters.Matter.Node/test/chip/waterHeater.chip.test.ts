import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, type EmittedFrame, parseExact } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  REPORT,
  ROOT_ENDPOINT,
  type NodeActivity,
  deviceTypesIn,
  eventFields,
  isEvent,
  isReport,
  required,
  scalarAttributesOf,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const HEATER_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const WATER_HEATER_ENTRY = 'water-heater';

const GENERAL_DIAGNOSTICS = 0x0033;
const TEST_EVENT_TRIGGERS_ENABLED = 0x0008;
const TEST_EVENT_TRIGGER = 0x00;
const ENABLE_KEY = '00112233445566778899aabbccddeeff';

const TRIGGER_BASIC_INSTALLATION = 0x0094_0000_0000_0000n;
const TRIGGER_WATER_AT_61C = 0x0094_0000_0000_0003n;
const TRIGGER_DRAW_OFF_HOT_WATER = 0x0094_0000_0000_0007n;

const THERMOSTAT = 0x0201;
const WATER_HEATER_MANAGEMENT = 0x0094;
const WATER_HEATER_MODE = 0x009e;

const SDK_UNREADABLE_CLUSTERS = new Map<number, readonly number[]>([[HEATER_ENDPOINT, [THERMOSTAT]]]);

const HEATER_TYPES = 0x0000;
const HEAT_DEMAND = 0x0001;
const TANK_VOLUME = 0x0002;
const TANK_PERCENTAGE = 0x0004;
const BOOST_STATE = 0x0005;
const FEATURE_MAP = 0xfffc;
const FEATURE_ENERGY_MANAGEMENT = 1 << 0;
const FEATURE_TANK_PERCENT = 1 << 1;
const BOOST = 0x00;
const CANCEL_BOOST = 0x01;
const BOOST_STARTED = 0x00;
const BOOST_ENDED = 0x01;
const BOOST_STATE_INACTIVE = 0;
const BOOST_STATE_ACTIVE = 1;
const BOOST_SECONDS = 600;
const FULL_TANK_PERCENT = 100;

const SUPPORTED_MODES = 0x0000;
const CURRENT_MODE = 0x0001;
const CHANGE_TO_MODE = 0x00;
const MODE_TAG_OFF = 0x4000;
const MODE_TAG_MANUAL = 0x4001;
const MODE_STATUS_SUCCESS = 0x00;
const MODE_STATUS_UNSUPPORTED_MODE = 0x01;

const MODE_OPTION_MODE = '1';
const MODE_OPTION_TAGS = '2';
const MODE_TAG_VALUE = '1';
const STATUS = '0';
const BOOST_INFO = '0';
const BOOST_INFO_DURATION = '0';

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

type Fields = Record<string, unknown>;

async function read(clusterId: number, attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, HEATER_ENDPOINT, clusterId, [attributeId]), attributeId);
}

async function management(attributeId: number): Promise<number> {
  return Number(await read(WATER_HEATER_MANAGEMENT, attributeId));
}

const managementReport = (attributeId: number, value: unknown) =>
  isReport(HEATER_ENDPOINT, WATER_HEATER_MANAGEMENT, attributeId, JSON.stringify(value));

const managementValue = (attributeId: number, accept: (value: number) => boolean) => (frame: EmittedFrame): boolean =>
  frame.dataKind === REPORT
  && frame.payload['endpointId'] === HEATER_ENDPOINT
  && frame.payload['clusterId'] === WATER_HEATER_MANAGEMENT
  && frame.payload['attributeId'] === attributeId
  && accept(Number(parseExact(frame.payload['valueJson'] as string)));

async function invoke(clusterId: number, commandId: number, fields: Fields = {}): Promise<Fields> {
  const result = await rig.invoke(commissioned.nodeId, HEATER_ENDPOINT, clusterId, commandId, fields);
  expect(result.success, result.errorMessage).toBe(true);
  const { responseJson } = parseExact(result.payloadJson!) as { responseJson?: string };
  return responseJson === undefined ? {} : (parseExact(responseJson) as Fields);
}

async function trigger(eventTrigger: bigint): Promise<void> {
  const result = await rig.invoke(
    commissioned.nodeId, ROOT_ENDPOINT, GENERAL_DIAGNOSTICS, TEST_EVENT_TRIGGER, { '0': ENABLE_KEY, '1': eventTrigger },
  );
  expect(result.success, result.errorMessage).toBe(true);
}

async function modeTagged(tag: number): Promise<number> {
  const modes = (await read(WATER_HEATER_MODE, SUPPORTED_MODES)) as Fields[];
  const tagged = modes.find(mode => (mode[MODE_OPTION_TAGS] as Fields[]).some(entry => entry[MODE_TAG_VALUE] === tag));
  expect(tagged, `a water heater mode tagged ${tag}`).toBeDefined();
  return Number(tagged![MODE_OPTION_MODE]);
}

async function settleInMode(tag: number): Promise<void> {
  const mode = await modeTagged(tag);
  if (await read(WATER_HEATER_MODE, CURRENT_MODE) === mode) return;
  const mark = rig.frames.length;
  expect((await invoke(WATER_HEATER_MODE, CHANGE_TO_MODE, { '0': mode }))[STATUS]).toBe(MODE_STATUS_SUCCESS);
  await rig.waitForFrame(
    isReport(HEATER_ENDPOINT, WATER_HEATER_MODE, CURRENT_MODE, JSON.stringify(mode)), `water heater mode ${mode}`, mark,
  );
}

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'matter-water-heater-app', args: ['--enable-key', ENABLE_KEY] });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device.qrPayload);
  capture = new NodeCapture(rig, commissioned.nodeId);
  activity = await capture.activity();
  expect(valueOf(await rig.read(commissioned.nodeId, ROOT_ENDPOINT, GENERAL_DIAGNOSTICS, [TEST_EVENT_TRIGGERS_ENABLED]),
    TEST_EVENT_TRIGGERS_ENABLED)).toBe(true);
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
});

beforeEach(({ onTestFailed }) => {
  onTestFailed(() => capture.noteFailure());
});

afterAll(async () => {
  await closeAll(teardown);
  capture?.writeIfRequested('matter-water-heater-app', [ROOT_NODE_ENTRY, WATER_HEATER_ENTRY]);
}, 120_000);

describe('the SDK water heater app, through the adapter handlers', () => {
  it('is a Water Heater with its mandatory clusters, metering and energy management on the same endpoint (Device Library, Water Heater)', async () => {
    const heater = await capture.descriptorOf(HEATER_ENDPOINT);
    expect(deviceTypesIn(heater)).toEqual(expect.arrayContaining(
      ['WaterHeater', 'DeviceEnergyManagement', 'ElectricalSensor'].map(name => specDeviceType(name).id),
    ));
    expect(serversIn(heater)).toEqual(expect.arrayContaining(required('WaterHeater', 'serverCluster', activity)));
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(WATER_HEATER_ENTRY, await capture.tree(HEATER_ENDPOINT));
  });

  it('answers a read of every attribute its clusters list, but for the SDK deviations (Core: Global Elements, AttributeList)', async () => {
    const expected = await scalarAttributesOf(rig, commissioned.nodeId, SDK_UNREADABLE_CLUSTERS);
    const unreadable = await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT));
    expect(unreadable.sort(), 'the attributes the SDK example lists but fails to read; drop what the SDK fixes')
      .toEqual(expected.sort());
  });

  it('answers UnsupportedMode to a mode it does not list and switches to one it does (Mode Base: ChangeToMode)', async () => {
    const modes = (await read(WATER_HEATER_MODE, SUPPORTED_MODES)) as Fields[];
    const unsupported = Math.max(...modes.map(mode => Number(mode[MODE_OPTION_MODE]))) + 1;
    await settleInMode(MODE_TAG_OFF);

    expect((await invoke(WATER_HEATER_MODE, CHANGE_TO_MODE, { '0': unsupported }))[STATUS]).toBe(MODE_STATUS_UNSUPPORTED_MODE);
    expect(await read(WATER_HEATER_MODE, CURRENT_MODE)).toBe(await modeTagged(MODE_TAG_OFF));
    await settleInMode(MODE_TAG_MANUAL);
  });

  it('reports its tank and heats it after hot water is drawn off in Manual (Water Heater Management: TankVolume, TankPercentage, HeatDemand)', async () => {
    expect(await management(FEATURE_MAP) & (FEATURE_ENERGY_MANAGEMENT | FEATURE_TANK_PERCENT))
      .toBe(FEATURE_ENERGY_MANAGEMENT | FEATURE_TANK_PERCENT);
    await settleInMode(MODE_TAG_MANUAL);

    let mark = rig.frames.length;
    await trigger(TRIGGER_BASIC_INSTALLATION);
    await rig.waitForFrame(managementValue(TANK_VOLUME, volume => volume > 0), 'a non-zero TankVolume', mark);

    mark = rig.frames.length;
    await trigger(TRIGGER_WATER_AT_61C);
    await rig.waitForFrame(managementReport(TANK_PERCENTAGE, FULL_TANK_PERCENT), 'a full tank', mark);

    mark = rig.frames.length;
    await trigger(TRIGGER_DRAW_OFF_HOT_WATER);
    await rig.waitForFrame(
      managementValue(TANK_PERCENTAGE, percent => percent > 0 && percent < FULL_TANK_PERCENT),
      'a partly hot tank',
      mark,
    );
    const demand = await management(HEAT_DEMAND);
    expect(demand).not.toBe(0);
    expect(demand & ~await management(HEATER_TYPES), 'heat demand only from heaters the device has').toBe(0);
  });

  it('boosts on Boost and stops on CancelBoost, raising BoostStarted and BoostEnded (Water Heater Management: Boost, CancelBoost)', async () => {
    expect(await management(BOOST_STATE)).toBe(BOOST_STATE_INACTIVE);

    let mark = rig.frames.length;
    await invoke(WATER_HEATER_MANAGEMENT, BOOST, { [BOOST_INFO]: { [BOOST_INFO_DURATION]: BOOST_SECONDS } });
    await rig.waitForFrame(managementReport(BOOST_STATE, BOOST_STATE_ACTIVE), 'BoostState Active', mark);
    const started = eventFields(
      await rig.waitForFrame(isEvent(HEATER_ENDPOINT, WATER_HEATER_MANAGEMENT, BOOST_STARTED), 'a BoostStarted event', mark),
    );
    expect((started[BOOST_INFO] as Fields)[BOOST_INFO_DURATION]).toBe(BOOST_SECONDS);

    mark = rig.frames.length;
    await invoke(WATER_HEATER_MANAGEMENT, CANCEL_BOOST);
    await rig.waitForFrame(managementReport(BOOST_STATE, BOOST_STATE_INACTIVE), 'BoostState Inactive', mark);
    await rig.waitForFrame(isEvent(HEATER_ENDPOINT, WATER_HEATER_MANAGEMENT, BOOST_ENDED), 'a BoostEnded event', mark);
  });
});
