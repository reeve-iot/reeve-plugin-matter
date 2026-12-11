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
  partsIn,
  required,
  scalarAttributesOf,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const CLOSURE_ENDPOINT = 1;
const PANEL_ENDPOINTS = [2, 3];
const PANEL_ENDPOINT = 2;

const ROOT_NODE_ENTRY = 'root-node';
const CLOSURE_ENTRY = 'closure';

const IDENTIFY = 0x0003;
const CLOSURE_CONTROL = 0x0104;
const CLOSURE_DIMENSION = 0x0105;

const SDK_UNREADABLE_CLUSTERS = new Map<number, readonly number[]>([[CLOSURE_ENDPOINT, [IDENTIFY]]]);

const MAIN_STATE = 0x0001;
const OVERALL_CURRENT_STATE = 0x0003;
const OVERALL_TARGET_STATE = 0x0004;
const MOVEMENT_COMPLETED = 0x01;
const SECURE_STATE_CHANGED = 0x03;
const STOP = 0x00;
const MOVE_TO = 0x01;
const CALIBRATE = 0x02;

const CURRENT_STATE = 0x0000;
const TARGET_STATE = 0x0001;
const RESOLUTION = 0x0002;
const STEP_VALUE = 0x0003;
const LIMIT_RANGE = 0x0006;
const SET_TARGET = 0x00;
const STEP = 0x01;

const STOPPED = 0;
const MOVING = 1;
const CALIBRATING = 4;
const MOVE_TO_FULLY_CLOSED = 0;
const MOVE_TO_FULLY_OPEN = 1;
const MOVE_TO_PEDESTRIAN_POSITION = 2;
const FULLY_CLOSED = 0;
const FULLY_OPENED = 1;
const PARTIALLY_OPENED = 2;
const DECREASE = 0;
const PERCENT_100THS_MAX = 10_000;

const POSITION = '0';
const LATCH = '1';
const SECURE_STATE = '3';
const SECURE_VALUE = '0';
const LIMIT_MIN = '0';
const DIRECTION = '0';
const NUMBER_OF_STEPS = '1';

const TIMED_MS = 5_000;

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

type Fields = Record<string, unknown>;

const reportOf = (endpointId: number, clusterId: number, attributeId: number, accept: (value: unknown) => boolean) =>
  (frame: EmittedFrame): boolean =>
    frame.dataKind === REPORT
    && frame.payload['endpointId'] === endpointId
    && frame.payload['clusterId'] === clusterId
    && frame.payload['attributeId'] === attributeId
    && accept(parseExact(frame.payload['valueJson'] as string));

const mainStateIs = (state: number) => reportOf(CLOSURE_ENDPOINT, CLOSURE_CONTROL, MAIN_STATE, value => value === state);

const after = (frame: EmittedFrame): number => rig.frames.indexOf(frame) + 1;

async function controlValue(attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, CLOSURE_ENDPOINT, CLOSURE_CONTROL, [attributeId]), attributeId);
}

async function panelValue(attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, PANEL_ENDPOINT, CLOSURE_DIMENSION, [attributeId]), attributeId);
}

async function moveTo(fields: Fields) {
  return rig.invoke(commissioned.nodeId, CLOSURE_ENDPOINT, CLOSURE_CONTROL, MOVE_TO, fields, TIMED_MS);
}

function refusal(result: { success: boolean; errorMessage?: string }): string | undefined {
  expect(result.success).toBe(false);
  return result.errorMessage;
}

async function movedThroughToStopped(mark: number, what: string): Promise<number> {
  const moving = await rig.waitForFrame(mainStateIs(MOVING), `MainState Moving for ${what}`, mark);
  const stopped = await rig.waitForFrame(mainStateIs(STOPPED), `MainState Stopped after ${what}`, after(moving));
  return after(stopped);
}

async function panelSettledAt(position: number, mark: number, what: string): Promise<void> {
  const reached = await rig.waitForFrame(
    reportOf(PANEL_ENDPOINT, CLOSURE_DIMENSION, CURRENT_STATE, value => (value as Fields)[POSITION] === position),
    `the panel at ${position} after ${what}`, mark,
  );
  if (await controlValue(MAIN_STATE) !== STOPPED) {
    await rig.waitForFrame(mainStateIs(STOPPED), `MainState Stopped after ${what}`, after(reached));
  }
}

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'closure-app' });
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
  capture?.writeIfRequested('closure-app', [ROOT_NODE_ENTRY, CLOSURE_ENTRY]);
}, 120_000);

describe('the SDK closure app, through the adapter handlers', () => {
  it('is a Closure composed of Closure Panels (Device Library: Closure, Closure Panel)', async () => {
    const tree = await capture.tree(CLOSURE_ENDPOINT);
    const closure = tree.get(CLOSURE_ENDPOINT)!;
    expect(deviceTypesIn(closure)).toContain(specDeviceType('Closure').id);
    expect(serversIn(closure)).toEqual(expect.arrayContaining(required('Closure', 'serverCluster', activity)));
    expect(partsIn(closure)).toEqual(expect.arrayContaining(PANEL_ENDPOINTS));
    for (const endpointId of PANEL_ENDPOINTS) {
      const panel = tree.get(endpointId)!;
      expect(deviceTypesIn(panel)).toContain(specDeviceType('ClosurePanel').id);
      expect(serversIn(panel)).toEqual(expect.arrayContaining(required('ClosurePanel', 'serverCluster', activity)));
    }
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(CLOSURE_ENTRY, tree);
  });

  it('answers a read of every attribute its clusters list, but for the SDK deviations (Core: Global Elements, AttributeList)', async () => {
    const expected = await scalarAttributesOf(rig, commissioned.nodeId, SDK_UNREADABLE_CLUSTERS);
    const unreadable = await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT));
    expect(unreadable.sort(), 'the attributes the SDK example lists but fails to read; drop what the SDK fixes')
      .toEqual(expected.sort());
  });

  it('refuses a MoveTo outside a timed interaction, without fields, or to an unknown position (Closure Control: MoveTo)', async () => {
    const untimed = await rig.invoke(
      commissioned.nodeId, CLOSURE_ENDPOINT, CLOSURE_CONTROL, MOVE_TO, { [POSITION]: MOVE_TO_FULLY_OPEN },
    );
    expect(refusal(untimed)).toMatch(/NEEDS_TIMED_INTERACTION/);
    expect(refusal(await moveTo({}))).toMatch(/INVALID_COMMAND/);
    expect(refusal(await moveTo({ [POSITION]: 9 }))).toMatch(/CONSTRAINT_ERROR/);
  });

  it('refuses to move while latched unless the same MoveTo unlatches (Closure Control: MoveTo, Latch)', async () => {
    expect((await controlValue(OVERALL_CURRENT_STATE) as Fields)[LATCH]).toBe(true);
    expect(refusal(await moveTo({ [POSITION]: MOVE_TO_FULLY_OPEN }))).toMatch(/INVALID_IN_STATE/);
    expect(refusal(await rig.invoke(
      commissioned.nodeId, PANEL_ENDPOINT, CLOSURE_DIMENSION, SET_TARGET, { [POSITION]: 5_000 }, TIMED_MS,
    ))).toMatch(/INVALID_IN_STATE/);
    expect(await controlValue(MAIN_STATE)).toBe(STOPPED);
  });

  it('opens and unlatches through Moving to Stopped, reporting the new state and its events (Closure Control: MoveTo, MainState, OverallCurrentState, SecureStateChanged, MovementCompleted)', async () => {
    const mark = rig.frames.length;
    const result = await moveTo({ [POSITION]: MOVE_TO_FULLY_OPEN, [LATCH]: false });
    expect(result.success, result.errorMessage).toBe(true);
    await rig.waitForFrame(reportOf(CLOSURE_ENDPOINT, CLOSURE_CONTROL, OVERALL_TARGET_STATE, value =>
      (value as Fields)[POSITION] === MOVE_TO_FULLY_OPEN && (value as Fields)[LATCH] === false), 'OverallTargetState open, unlatched', mark);
    await movedThroughToStopped(mark, 'the opening');
    const current = await controlValue(OVERALL_CURRENT_STATE) as Fields;
    expect(current[POSITION]).toBe(FULLY_OPENED);
    expect(current[LATCH]).toBe(false);
    expect(current[SECURE_STATE]).toBe(false);
    const secure = await rig.waitForFrame(isEvent(CLOSURE_ENDPOINT, CLOSURE_CONTROL, SECURE_STATE_CHANGED), 'SecureStateChanged', mark);
    expect(eventFields(secure)[SECURE_VALUE]).toBe(false);
    await rig.waitForFrame(isEvent(CLOSURE_ENDPOINT, CLOSURE_CONTROL, MOVEMENT_COMPLETED), 'MovementCompleted', mark);
  });

  it('stops a movement part way, leaving the closure partially opened (Closure Control: Stop)', async () => {
    const mark = rig.frames.length;
    const result = await moveTo({ [POSITION]: MOVE_TO_PEDESTRIAN_POSITION });
    expect(result.success, result.errorMessage).toBe(true);
    const moving = await rig.waitForFrame(mainStateIs(MOVING), 'MainState Moving', mark);
    const stop = await rig.invoke(commissioned.nodeId, CLOSURE_ENDPOINT, CLOSURE_CONTROL, STOP, {});
    expect(stop.success, stop.errorMessage).toBe(true);
    await rig.waitForFrame(mainStateIs(STOPPED), 'MainState Stopped', after(moving));
    expect((await controlValue(OVERALL_CURRENT_STATE) as Fields)[POSITION]).toBe(PARTIALLY_OPENED);
  });

  it('moves a panel to a target rounded to its resolution and refuses one past 100% (Closure Dimension: SetTarget, Resolution)', async () => {
    const resolution = Number(await panelValue(RESOLUTION));
    const requested = 5_000 + resolution / 2;
    const mark = rig.frames.length;
    const result = await rig.invoke(
      commissioned.nodeId, PANEL_ENDPOINT, CLOSURE_DIMENSION, SET_TARGET, { [POSITION]: requested }, TIMED_MS,
    );
    expect(result.success, result.errorMessage).toBe(true);
    const target = Number((await panelValue(TARGET_STATE) as Fields)[POSITION]);
    expect(target % resolution).toBe(0);
    expect(Math.abs(target - requested)).toBeLessThanOrEqual(resolution / 2);
    await panelSettledAt(target, mark, 'SetTarget');

    expect(refusal(await rig.invoke(
      commissioned.nodeId, PANEL_ENDPOINT, CLOSURE_DIMENSION, SET_TARGET, { [POSITION]: PERCENT_100THS_MAX + 1 }, TIMED_MS,
    ))).toMatch(/CONSTRAINT_ERROR/);
  });

  it('steps a panel by its step value, stops at its limit, and refuses zero steps (Closure Dimension: Step, StepValue, LimitRange)', async () => {
    const stepValue = Number(await panelValue(STEP_VALUE));
    const limit = Number((await panelValue(LIMIT_RANGE) as Fields)[LIMIT_MIN]);
    const start = Number((await panelValue(CURRENT_STATE) as Fields)[POSITION]);
    const step = (steps: number) => rig.invoke(
      commissioned.nodeId, PANEL_ENDPOINT, CLOSURE_DIMENSION, STEP, { [DIRECTION]: DECREASE, [NUMBER_OF_STEPS]: steps }, TIMED_MS,
    );

    let mark = rig.frames.length;
    let result = await step(2);
    expect(result.success, result.errorMessage).toBe(true);
    await panelSettledAt(start - 2 * stepValue, mark, 'two steps down');

    mark = rig.frames.length;
    result = await step(PERCENT_100THS_MAX);
    expect(result.success, result.errorMessage).toBe(true);
    await panelSettledAt(limit, mark, 'stepping past the limit');

    expect(refusal(await step(0))).toMatch(/CONSTRAINT_ERROR/);
  });

  it('closes and latches, securing the closure (Closure Control: MoveTo, SecureState, SecureStateChanged)', async () => {
    const mark = rig.frames.length;
    const result = await moveTo({ [POSITION]: MOVE_TO_FULLY_CLOSED, [LATCH]: true });
    expect(result.success, result.errorMessage).toBe(true);
    await movedThroughToStopped(mark, 'the closing');
    const current = await controlValue(OVERALL_CURRENT_STATE) as Fields;
    expect(current[POSITION]).toBe(FULLY_CLOSED);
    expect(current[LATCH]).toBe(true);
    expect(current[SECURE_STATE]).toBe(true);
    const secure = await rig.waitForFrame(isEvent(CLOSURE_ENDPOINT, CLOSURE_CONTROL, SECURE_STATE_CHANGED), 'SecureStateChanged', mark);
    expect(eventFields(secure)[SECURE_VALUE]).toBe(true);
  });

  it('calibrates from Stopped through Calibrating back to Stopped (Closure Control: Calibrate)', async () => {
    const untimed = await rig.invoke(commissioned.nodeId, CLOSURE_ENDPOINT, CLOSURE_CONTROL, CALIBRATE, {});
    expect(refusal(untimed)).toMatch(/NEEDS_TIMED_INTERACTION/);
    const mark = rig.frames.length;
    const result = await rig.invoke(commissioned.nodeId, CLOSURE_ENDPOINT, CLOSURE_CONTROL, CALIBRATE, {}, TIMED_MS);
    expect(result.success, result.errorMessage).toBe(true);
    const calibrating = await rig.waitForFrame(mainStateIs(CALIBRATING), 'MainState Calibrating', mark);
    await rig.waitForFrame(mainStateIs(STOPPED), 'MainState Stopped after calibration', after(calibrating));
  });
});
