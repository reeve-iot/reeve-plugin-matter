import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, parseExact } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  ROOT_ENDPOINT,
  type NodeActivity,
  deviceTypesIn,
  isReport,
  required,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const OVEN_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const MICROWAVE_OVEN_ENTRY = 'microwave-oven';

const MICROWAVE_OVEN_MODE = 0x005e;
const MICROWAVE_OVEN_CONTROL = 0x005f;
const OPERATIONAL_STATE = 0x0060;

const COOK_TIME = 0x0000;
const MAX_COOK_TIME = 0x0001;
const POWER_SETTING = 0x0002;
const MIN_POWER = 0x0003;
const MAX_POWER = 0x0004;
const POWER_STEP = 0x0005;
const FEATURE_MAP = 0xfffc;
const FEATURE_POWER_AS_NUMBER = 1 << 0;
const FEATURE_POWER_NUMBER_LIMITS = 1 << 2;
const SET_COOKING_PARAMETERS = 0x00;
const ADD_MORE_TIME = 0x01;
const DEFAULT_COOK_TIME = 30;

const SUPPORTED_MODES = 0x0000;
const CURRENT_MODE = 0x0001;
const MODE_TAG_NORMAL = 0x4000;
const MODE_TAG_DEFROST = 0x4001;

const OPERATIONAL_STATE_ATTRIBUTE = 0x0004;
const PAUSE = 0x00;
const STOP = 0x01;
const START = 0x02;
const RESUME = 0x03;
const STATE_STOPPED = 0x00;
const STATE_RUNNING = 0x01;
const STATE_PAUSED = 0x02;
const ERROR_NO_ERROR = 0x00;
const ERROR_COMMAND_INVALID_IN_STATE = 0x03;

const COOK_MODE = '0';
const COOK_TIME_FIELD = '1';
const POWER_SETTING_FIELD = '2';
const START_AFTER_SETTING = '4';
const TIME_TO_ADD = '0';
const MODE_OPTION_MODE = '1';
const MODE_OPTION_TAGS = '2';
const MODE_TAG_VALUE = '1';
const COMMAND_RESPONSE_STATE = '0';
const ERROR_STATE_ID = '0';

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

type Fields = Record<string, unknown>;

async function read(clusterId: number, attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, OVEN_ENDPOINT, clusterId, [attributeId]), attributeId);
}

async function control(attributeId: number): Promise<number> {
  return Number(await read(MICROWAVE_OVEN_CONTROL, attributeId));
}

const report = (clusterId: number, attributeId: number, value: unknown) =>
  isReport(OVEN_ENDPOINT, clusterId, attributeId, JSON.stringify(value));

const stateReport = (state: number) => report(OPERATIONAL_STATE, OPERATIONAL_STATE_ATTRIBUTE, state);

async function invoke(clusterId: number, commandId: number, fields: Fields = {}) {
  return rig.invoke(commissioned.nodeId, OVEN_ENDPOINT, clusterId, commandId, fields);
}

async function setCookingParameters(fields: Fields): Promise<void> {
  const result = await invoke(MICROWAVE_OVEN_CONTROL, SET_COOKING_PARAMETERS, fields);
  expect(result.success, result.errorMessage).toBe(true);
}

async function expectRefused(commandId: number, fields: Fields, status: RegExp): Promise<void> {
  const before = await rig.read(commissioned.nodeId, OVEN_ENDPOINT, MICROWAVE_OVEN_CONTROL, [COOK_TIME, POWER_SETTING]);
  const result = await invoke(MICROWAVE_OVEN_CONTROL, commandId, fields);
  expect(result.success).toBe(false);
  expect(result.errorMessage).toMatch(status);
  expect(await rig.read(commissioned.nodeId, OVEN_ENDPOINT, MICROWAVE_OVEN_CONTROL, [COOK_TIME, POWER_SETTING]))
    .toEqual(before);
}

async function operationalCommand(commandId: number): Promise<number> {
  const result = await invoke(OPERATIONAL_STATE, commandId);
  expect(result.success, result.errorMessage).toBe(true);
  const { responseJson } = parseExact(result.payloadJson!) as { responseJson: string };
  const response = parseExact(responseJson) as Fields;
  return Number((response[COMMAND_RESPONSE_STATE] as Fields)[ERROR_STATE_ID]);
}

async function moveTo(commandId: number, state: number, what: string): Promise<void> {
  const mark = rig.frames.length;
  expect(await operationalCommand(commandId)).toBe(ERROR_NO_ERROR);
  await rig.waitForFrame(stateReport(state), what, mark);
}

async function settleStopped(): Promise<void> {
  if (Number(await read(OPERATIONAL_STATE, OPERATIONAL_STATE_ATTRIBUTE)) !== STATE_STOPPED) {
    await moveTo(STOP, STATE_STOPPED, 'OperationalState Stopped');
  }
}

async function modeTagged(tag: number): Promise<number> {
  const modes = (await read(MICROWAVE_OVEN_MODE, SUPPORTED_MODES)) as Fields[];
  const tagged = modes.find(mode => (mode[MODE_OPTION_TAGS] as Fields[]).some(entry => entry[MODE_TAG_VALUE] === tag));
  expect(tagged, `a microwave oven mode tagged ${tag}`).toBeDefined();
  return Number(tagged![MODE_OPTION_MODE]);
}

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'chip-microwave-oven-app' });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device.qrPayload);
  capture = new NodeCapture(rig, commissioned.nodeId);
  activity = await capture.activity();
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
});

beforeEach(async ({ onTestFailed }) => {
  onTestFailed(() => capture.noteFailure());
  await settleStopped();
});

afterAll(async () => {
  await closeAll(teardown);
  capture?.writeIfRequested('chip-microwave-oven-app', [ROOT_NODE_ENTRY, MICROWAVE_OVEN_ENTRY]);
}, 120_000);

describe('the SDK microwave oven app, through the adapter handlers', () => {
  it('is a Microwave Oven with its mandatory clusters (Device Library, Microwave Oven)', async () => {
    const oven = await capture.descriptorOf(OVEN_ENDPOINT);
    expect(deviceTypesIn(oven)).toContain(specDeviceType('MicrowaveOven').id);
    expect(serversIn(oven)).toEqual(expect.arrayContaining(required('MicrowaveOven', 'serverCluster', activity)));
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(MICROWAVE_OVEN_ENTRY, await capture.tree(OVEN_ENDPOINT));
  });

  it('answers a read of every attribute its clusters list (Core: Global Elements, AttributeList)', async () => {
    expect(await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT))).toEqual([]);
  });

  it('takes a cook time and a power setting within its limits (Microwave Oven Control: SetCookingParameters)', async () => {
    expect(await control(FEATURE_MAP) & (FEATURE_POWER_AS_NUMBER | FEATURE_POWER_NUMBER_LIMITS))
      .toBe(FEATURE_POWER_AS_NUMBER | FEATURE_POWER_NUMBER_LIMITS);
    const power = await control(MIN_POWER) + await control(POWER_STEP);
    const cookTime = DEFAULT_COOK_TIME * 2;

    const mark = rig.frames.length;
    await setCookingParameters({ [COOK_TIME_FIELD]: cookTime, [POWER_SETTING_FIELD]: power });
    await rig.waitForFrame(report(MICROWAVE_OVEN_CONTROL, COOK_TIME, cookTime), `CookTime ${cookTime}`, mark);
    await rig.waitForFrame(report(MICROWAVE_OVEN_CONTROL, POWER_SETTING, power), `PowerSetting ${power}`, mark);
  });

  it('refuses a power off its step, a power above its maximum and a zero cook time with CONSTRAINT_ERROR (Microwave Oven Control: SetCookingParameters)', async () => {
    const minimum = await control(MIN_POWER);
    const step = await control(POWER_STEP);
    expect(step).toBeGreaterThan(1);
    await expectRefused(SET_COOKING_PARAMETERS, { [POWER_SETTING_FIELD]: minimum + 1 }, /CONSTRAINT_ERROR/);
    await expectRefused(SET_COOKING_PARAMETERS, { [POWER_SETTING_FIELD]: await control(MAX_POWER) + step }, /CONSTRAINT_ERROR/);
    await expectRefused(SET_COOKING_PARAMETERS, { [COOK_TIME_FIELD]: 0 }, /CONSTRAINT_ERROR/);
  });

  it('sets the cook mode and falls back to the default cook time and full power for the fields left out (Microwave Oven Control: SetCookingParameters)', async () => {
    const defrost = await modeTagged(MODE_TAG_DEFROST);
    const maximum = await control(MAX_POWER);
    await setCookingParameters({ [COOK_TIME_FIELD]: DEFAULT_COOK_TIME + 1, [POWER_SETTING_FIELD]: await control(MIN_POWER) });

    const mark = rig.frames.length;
    await setCookingParameters({ [COOK_MODE]: defrost });
    await rig.waitForFrame(report(MICROWAVE_OVEN_MODE, CURRENT_MODE, defrost), 'the Defrost mode', mark);
    await rig.waitForFrame(report(MICROWAVE_OVEN_CONTROL, COOK_TIME, DEFAULT_COOK_TIME), 'the default cook time', mark);
    await rig.waitForFrame(report(MICROWAVE_OVEN_CONTROL, POWER_SETTING, maximum), 'full power', mark);

    const back = rig.frames.length;
    await setCookingParameters({});
    const normal = await modeTagged(MODE_TAG_NORMAL);
    await rig.waitForFrame(report(MICROWAVE_OVEN_MODE, CURRENT_MODE, normal), 'the Normal mode', back);
  });

  it('refuses a cook mode it does not list with CONSTRAINT_ERROR (Microwave Oven Control: SetCookingParameters)', async () => {
    const modes = (await read(MICROWAVE_OVEN_MODE, SUPPORTED_MODES)) as Fields[];
    const unsupported = Math.max(...modes.map(mode => Number(mode[MODE_OPTION_MODE]))) + 1;
    await expectRefused(SET_COOKING_PARAMETERS, { [COOK_MODE]: unsupported }, /CONSTRAINT_ERROR/);
  });

  it('adds time on AddMoreTime and refuses to pass the maximum cook time (Microwave Oven Control: AddMoreTime)', async () => {
    const before = await control(COOK_TIME);
    const mark = rig.frames.length;
    const result = await invoke(MICROWAVE_OVEN_CONTROL, ADD_MORE_TIME, { [TIME_TO_ADD]: DEFAULT_COOK_TIME });
    expect(result.success, result.errorMessage).toBe(true);
    await rig.waitForFrame(report(MICROWAVE_OVEN_CONTROL, COOK_TIME, before + DEFAULT_COOK_TIME), 'the longer cook time', mark);

    await expectRefused(ADD_MORE_TIME, { [TIME_TO_ADD]: await control(MAX_COOK_TIME) }, /CONSTRAINT_ERROR/);
  });

  it('runs, pauses, resumes and stops, refusing new cooking parameters while it runs (Operational State, Microwave Oven Control)', async () => {
    await moveTo(START, STATE_RUNNING, 'OperationalState Running');
    await expectRefused(SET_COOKING_PARAMETERS, { [COOK_TIME_FIELD]: DEFAULT_COOK_TIME }, /INVALID_IN_STATE/);
    await moveTo(PAUSE, STATE_PAUSED, 'OperationalState Paused');
    await moveTo(RESUME, STATE_RUNNING, 'OperationalState Running');
    await moveTo(STOP, STATE_STOPPED, 'OperationalState Stopped');
  });

  it('answers CommandInvalidInState to Pause while stopped (Operational State: Pause)', async () => {
    expect(await operationalCommand(PAUSE)).toBe(ERROR_COMMAND_INVALID_IN_STATE);
    expect(Number(await read(OPERATIONAL_STATE, OPERATIONAL_STATE_ATTRIBUTE))).toBe(STATE_STOPPED);
  });

  it('starts cooking on StartAfterSetting (Microwave Oven Control: SetCookingParameters)', async () => {
    const mark = rig.frames.length;
    await setCookingParameters({ [COOK_TIME_FIELD]: DEFAULT_COOK_TIME, [START_AFTER_SETTING]: true });
    await rig.waitForFrame(stateReport(STATE_RUNNING), 'OperationalState Running', mark);
  });
});
