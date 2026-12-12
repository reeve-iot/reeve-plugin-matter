import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, type EmittedFrame } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import { EVENT, eventFields, isEvent, isReport, valueOf } from './nodeModel.js';

const ENABLE_KEY = '000102030405060708090a0b0c0d0e0f';

const LATCHING_ENDPOINT = 1;
const ACTION_SWITCH_ENDPOINT = 3;
const MOMENTARY_ENDPOINT = 4;
const SMOKE_CO_ENDPOINT = 1;
const ROOT_ENDPOINT = 0;

const SWITCH = 0x003b;
const NUMBER_OF_POSITIONS = 0x0000;
const CURRENT_POSITION = 0x0001;
const MULTI_PRESS_MAX = 0x0002;
const FEATURE_MAP = 0xfffc;

const FEATURE_LATCHING_SWITCH = 1 << 0;
const FEATURE_MOMENTARY_SWITCH = 1 << 1;
const FEATURE_MOMENTARY_SWITCH_RELEASE = 1 << 2;
const FEATURE_MOMENTARY_SWITCH_LONG_PRESS = 1 << 3;
const FEATURE_MOMENTARY_SWITCH_MULTI_PRESS = 1 << 4;
const FEATURE_ACTION_SWITCH = 1 << 5;

const SWITCH_LATCHED = 0x00;
const INITIAL_PRESS = 0x01;
const LONG_PRESS = 0x02;
const SHORT_RELEASE = 0x03;
const LONG_RELEASE = 0x04;
const MULTI_PRESS_ONGOING = 0x05;
const MULTI_PRESS_COMPLETE = 0x06;

const NEW_POSITION = '0';
const PREVIOUS_POSITION = '0';
const CURRENT_NUMBER_OF_PRESSES_COUNTED = '1';
const TOTAL_NUMBER_OF_PRESSES_COUNTED = '1';

const PRESSED_POSITION = 1;
const IDLE_POSITION = 0;
const LONG_PRESS_DELAY_MS = 300;
const LONG_PRESS_DURATION_MS = 700;
const PRESS_MS = 200;
const RELEASE_MS = 200;

const GENERAL_DIAGNOSTICS = 0x0033;
const TEST_EVENT_TRIGGERS_ENABLED = 0x0008;
const TEST_EVENT_TRIGGER = 0x00;
const TRIGGER_ENABLE_KEY = '0';
const TRIGGER_VALUE = '1';
const TRIGGER_CLASS = 0x005c000000000000n;
const FORCE_SMOKE_WARNING = TRIGGER_CLASS | 0x90n;
const FORCE_CO_WARNING = TRIGGER_CLASS | 0x91n;
const FORCE_SMOKE_CRITICAL = TRIGGER_CLASS | 0x9cn;
const CLEAR_SMOKE = TRIGGER_CLASS | 0xa0n;
const CLEAR_CO = TRIGGER_CLASS | 0xa1n;

const SMOKE_CO_ALARM = 0x005c;
const EXPRESSED_STATE = 0x0000;
const SMOKE_STATE = 0x0001;
const CO_STATE = 0x0002;
const SMOKE_ALARM_EVENT = 0x00;
const CO_ALARM_EVENT = 0x01;
const ALL_CLEAR_EVENT = 0x0a;
const ALARM_SEVERITY_LEVEL = '0';

const EXPRESSED_NORMAL = 0;
const EXPRESSED_SMOKE_ALARM = 1;
const EXPRESSED_CO_ALARM = 2;
const ALARM_NORMAL = 0;
const ALARM_WARNING = 1;
const ALARM_CRITICAL = 2;

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let commissioned: Commissioned;

interface SwitchEvent {
  readonly eventId: number;
  readonly fields: Record<string, unknown>;
}

async function attribute(endpointId: number, clusterId: number, attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, endpointId, clusterId, [attributeId]), attributeId);
}

const switchEventsSince = (endpointId: number, mark: number, last: EmittedFrame): SwitchEvent[] =>
  rig.frames
    .slice(mark, rig.frames.indexOf(last) + 1)
    .filter(frame => frame.dataKind === EVENT && frame.payload['endpointId'] === endpointId && frame.payload['clusterId'] === SWITCH)
    .map(frame => ({ eventId: frame.payload['eventId'] as number, fields: eventFields(frame) }));

const idsOf = (events: readonly SwitchEvent[]): number[] => events.map(event => event.eventId);

const positionReport = (endpointId: number, position: number) =>
  isReport(endpointId, SWITCH, CURRENT_POSITION, JSON.stringify(position));

async function trigger(eventTrigger: bigint): Promise<void> {
  const result = await rig.invoke(commissioned.nodeId, ROOT_ENDPOINT, GENERAL_DIAGNOSTICS, TEST_EVENT_TRIGGER, {
    [TRIGGER_ENABLE_KEY]: ENABLE_KEY,
    [TRIGGER_VALUE]: eventTrigger,
  });
  expect(result.success, result.errorMessage).toBe(true);
}

beforeAll(async () => {
  device = await ChipDevice.start({
    app: 'chip-all-clusters-app',
    args: ['--enable-key', ENABLE_KEY],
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

describe('the SDK all-clusters app switches, through the adapter handlers', () => {
  it('moves a latching switch between positions, a SwitchLatched event and a CurrentPosition report each (Application Cluster 1.13.5, 1.13.7)', async () => {
    const features = Number(await attribute(LATCHING_ENDPOINT, SWITCH, FEATURE_MAP));
    expect(features & FEATURE_LATCHING_SWITCH).toBe(FEATURE_LATCHING_SWITCH);
    expect(features & FEATURE_MOMENTARY_SWITCH).toBe(0);
    expect(Number(await attribute(LATCHING_ENDPOINT, SWITCH, NUMBER_OF_POSITIONS))).toBeGreaterThan(1);

    for (const position of [PRESSED_POSITION, IDLE_POSITION]) {
      const mark = rig.frames.length;
      await device.pipe({ Name: 'SimulateLatchPosition', EndpointId: LATCHING_ENDPOINT, PositionId: position });
      const latched = await rig.waitForFrame(
        isEvent(LATCHING_ENDPOINT, SWITCH, SWITCH_LATCHED), `a SwitchLatched event for position ${position}`, mark,
      );
      expect(eventFields(latched)[NEW_POSITION]).toBe(position);
      await rig.waitForFrame(positionReport(LATCHING_ENDPOINT, position), `CurrentPosition ${position}`, mark);
      expect(await attribute(LATCHING_ENDPOINT, SWITCH, CURRENT_POSITION)).toBe(position);
    }
  });

  it('reports a long press of a momentary switch as InitialPress, LongPress and LongRelease, the position pressed and then idle (Application Cluster 1.13.5, 1.13.7)', async () => {
    const features = Number(await attribute(MOMENTARY_ENDPOINT, SWITCH, FEATURE_MAP));
    expect(features & FEATURE_MOMENTARY_SWITCH).toBe(FEATURE_MOMENTARY_SWITCH);
    expect(features & FEATURE_MOMENTARY_SWITCH_LONG_PRESS).toBe(FEATURE_MOMENTARY_SWITCH_LONG_PRESS);

    const mark = rig.frames.length;
    await device.pipe({
      Name: 'SimulateLongPress',
      EndpointId: MOMENTARY_ENDPOINT,
      ButtonId: PRESSED_POSITION,
      LongPressDelayMillis: LONG_PRESS_DELAY_MS,
      LongPressDurationMillis: LONG_PRESS_DURATION_MS,
      FeatureMap: features,
    });
    const release = await rig.waitForFrame(
      isEvent(MOMENTARY_ENDPOINT, SWITCH, LONG_RELEASE), 'a LongRelease event', mark,
    );
    const events = switchEventsSince(MOMENTARY_ENDPOINT, mark, release);
    expect(idsOf(events)).toEqual([INITIAL_PRESS, LONG_PRESS, LONG_RELEASE]);
    expect(events[0]!.fields[NEW_POSITION]).toBe(PRESSED_POSITION);
    expect(events[1]!.fields[NEW_POSITION]).toBe(PRESSED_POSITION);
    expect(events[2]!.fields[PREVIOUS_POSITION]).toBe(PRESSED_POSITION);
    await rig.waitForFrame(positionReport(MOMENTARY_ENDPOINT, PRESSED_POSITION), 'CurrentPosition pressed', mark);
    await rig.waitForFrame(positionReport(MOMENTARY_ENDPOINT, IDLE_POSITION), 'CurrentPosition idle', mark);
    expect(await attribute(MOMENTARY_ENDPOINT, SWITCH, CURRENT_POSITION)).toBe(IDLE_POSITION);
  });

  it('reports a double press as InitialPress, MultiPressOngoing from the second press and ShortRelease for each, then MultiPressComplete with the count (Application Cluster 1.13.7)', async () => {
    const features = Number(await attribute(MOMENTARY_ENDPOINT, SWITCH, FEATURE_MAP));
    const required = FEATURE_MOMENTARY_SWITCH_RELEASE | FEATURE_MOMENTARY_SWITCH_MULTI_PRESS;
    expect(features & required).toBe(required);
    expect(features & FEATURE_ACTION_SWITCH).toBe(0);
    const presses = 2;
    expect(Number(await attribute(MOMENTARY_ENDPOINT, SWITCH, MULTI_PRESS_MAX))).toBeGreaterThanOrEqual(presses);

    const mark = rig.frames.length;
    await device.pipe({
      Name: 'SimulateMultiPress',
      EndpointId: MOMENTARY_ENDPOINT,
      ButtonId: PRESSED_POSITION,
      MultiPressPressedTimeMillis: PRESS_MS,
      MultiPressReleasedTimeMillis: RELEASE_MS,
      MultiPressNumPresses: presses,
      FeatureMap: features,
      MultiPressMax: Number(await attribute(MOMENTARY_ENDPOINT, SWITCH, MULTI_PRESS_MAX)),
    });
    const complete = await rig.waitForFrame(
      isEvent(MOMENTARY_ENDPOINT, SWITCH, MULTI_PRESS_COMPLETE), 'a MultiPressComplete event', mark,
    );
    const events = switchEventsSince(MOMENTARY_ENDPOINT, mark, complete);
    expect(idsOf(events)).toEqual([
      INITIAL_PRESS, SHORT_RELEASE, INITIAL_PRESS, MULTI_PRESS_ONGOING, SHORT_RELEASE, MULTI_PRESS_COMPLETE,
    ]);
    for (const index of [0, 2]) expect(events[index]!.fields[NEW_POSITION]).toBe(PRESSED_POSITION);
    for (const index of [1, 4]) expect(events[index]!.fields[PREVIOUS_POSITION]).toBe(PRESSED_POSITION);
    expect(events[3]!.fields[NEW_POSITION]).toBe(PRESSED_POSITION);
    expect(events[3]!.fields[CURRENT_NUMBER_OF_PRESSES_COUNTED]).toBe(presses);
    expect(events[5]!.fields[PREVIOUS_POSITION]).toBe(PRESSED_POSITION);
    expect(events[5]!.fields[TOTAL_NUMBER_OF_PRESSES_COUNTED]).toBe(presses);
  });

  it('reports a multi-press of an action switch as one InitialPress and a MultiPressComplete, a count of zero past MultiPressMax (Application Cluster 1.13.7)', async () => {
    const features = Number(await attribute(ACTION_SWITCH_ENDPOINT, SWITCH, FEATURE_MAP));
    const required = FEATURE_ACTION_SWITCH | FEATURE_MOMENTARY_SWITCH_MULTI_PRESS;
    expect(features & required).toBe(required);
    const max = Number(await attribute(ACTION_SWITCH_ENDPOINT, SWITCH, MULTI_PRESS_MAX));

    for (const [presses, counted] of [[2, 2], [max + 1, 0]] as const) {
      const mark = rig.frames.length;
      await device.pipe({
        Name: 'SimulateMultiPress',
        EndpointId: ACTION_SWITCH_ENDPOINT,
        ButtonId: PRESSED_POSITION,
        MultiPressPressedTimeMillis: PRESS_MS,
        MultiPressReleasedTimeMillis: RELEASE_MS,
        MultiPressNumPresses: presses,
        FeatureMap: features,
        MultiPressMax: max,
      });
      const complete = await rig.waitForFrame(
        isEvent(ACTION_SWITCH_ENDPOINT, SWITCH, MULTI_PRESS_COMPLETE), `a MultiPressComplete event for ${presses} presses`, mark,
      );
      const events = switchEventsSince(ACTION_SWITCH_ENDPOINT, mark, complete);
      expect(idsOf(events)).toEqual([INITIAL_PRESS, MULTI_PRESS_COMPLETE]);
      expect(events[0]!.fields[NEW_POSITION]).toBe(PRESSED_POSITION);
      expect(events[1]!.fields[PREVIOUS_POSITION]).toBe(PRESSED_POSITION);
      expect(events[1]!.fields[TOTAL_NUMBER_OF_PRESSES_COUNTED]).toBe(counted);
    }
  });
});

describe('the SDK all-clusters app smoke and CO alarm, driven by test event triggers, through the adapter handlers', () => {
  const state = (attributeId: number, value: number) =>
    isReport(SMOKE_CO_ENDPOINT, SMOKE_CO_ALARM, attributeId, JSON.stringify(value));

  it('has test event triggers enabled, as the trigger command needs (Core 11.12)', async () => {
    expect(await attribute(ROOT_ENDPOINT, GENERAL_DIAGNOSTICS, TEST_EVENT_TRIGGERS_ENABLED)).toBe(true);
    expect(await attribute(SMOKE_CO_ENDPOINT, SMOKE_CO_ALARM, EXPRESSED_STATE)).toBe(EXPRESSED_NORMAL);
  });

  it('raises a CO alarm event and the CO expressed state, then AllClear once cleared (Application Cluster 2.11.5, 2.11.7)', async () => {
    const mark = rig.frames.length;
    await trigger(FORCE_CO_WARNING);
    const alarm = await rig.waitForFrame(isEvent(SMOKE_CO_ENDPOINT, SMOKE_CO_ALARM, CO_ALARM_EVENT), 'a COAlarm event', mark);
    expect(eventFields(alarm)[ALARM_SEVERITY_LEVEL]).toBe(ALARM_WARNING);
    await rig.waitForFrame(state(CO_STATE, ALARM_WARNING), 'COState Warning', mark);
    await rig.waitForFrame(state(EXPRESSED_STATE, EXPRESSED_CO_ALARM), 'ExpressedState COAlarm', mark);

    const clearMark = rig.frames.length;
    await trigger(CLEAR_CO);
    await rig.waitForFrame(isEvent(SMOKE_CO_ENDPOINT, SMOKE_CO_ALARM, ALL_CLEAR_EVENT), 'an AllClear event', clearMark);
    await rig.waitForFrame(state(CO_STATE, ALARM_NORMAL), 'COState Normal', clearMark);
    await rig.waitForFrame(state(EXPRESSED_STATE, EXPRESSED_NORMAL), 'ExpressedState Normal', clearMark);
  });

  it('raises a smoke alarm event for a warning and again for a critical level, then AllClear once cleared (Application Cluster 2.11.5, 2.11.7)', async () => {
    const warningMark = rig.frames.length;
    await trigger(FORCE_SMOKE_WARNING);
    const warning = await rig.waitForFrame(
      isEvent(SMOKE_CO_ENDPOINT, SMOKE_CO_ALARM, SMOKE_ALARM_EVENT), 'a SmokeAlarm event for the warning', warningMark,
    );
    expect(eventFields(warning)[ALARM_SEVERITY_LEVEL]).toBe(ALARM_WARNING);
    await rig.waitForFrame(state(SMOKE_STATE, ALARM_WARNING), 'SmokeState Warning', warningMark);
    await rig.waitForFrame(state(EXPRESSED_STATE, EXPRESSED_SMOKE_ALARM), 'ExpressedState SmokeAlarm', warningMark);

    const criticalMark = rig.frames.length;
    await trigger(FORCE_SMOKE_CRITICAL);
    const critical = await rig.waitForFrame(
      isEvent(SMOKE_CO_ENDPOINT, SMOKE_CO_ALARM, SMOKE_ALARM_EVENT), 'a SmokeAlarm event for the critical level', criticalMark,
    );
    expect(eventFields(critical)[ALARM_SEVERITY_LEVEL]).toBe(ALARM_CRITICAL);
    await rig.waitForFrame(state(SMOKE_STATE, ALARM_CRITICAL), 'SmokeState Critical', criticalMark);

    const clearMark = rig.frames.length;
    await trigger(CLEAR_SMOKE);
    await rig.waitForFrame(isEvent(SMOKE_CO_ENDPOINT, SMOKE_CO_ALARM, ALL_CLEAR_EVENT), 'an AllClear event', clearMark);
    await rig.waitForFrame(state(SMOKE_STATE, ALARM_NORMAL), 'SmokeState Normal', clearMark);
    await rig.waitForFrame(state(EXPRESSED_STATE, EXPRESSED_NORMAL), 'ExpressedState Normal', clearMark);
  });
});
