import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  ROOT_ENDPOINT,
  type NodeActivity,
  deviceTypesIn,
  eventFields,
  isEvent,
  isReport,
  required,
  serversIn,
  specDeviceType,
  valueOf,
} from './nodeModel.js';

const THERMOSTAT_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const THERMOSTAT_ENTRY = 'thermostat';

const THERMOSTAT = 0x0201;
const ABS_MAX_HEAT_SETPOINT_LIMIT = 0x0004;
const OCCUPIED_COOLING_SETPOINT = 0x0011;
const OCCUPIED_HEATING_SETPOINT = 0x0012;
const MIN_HEAT_SETPOINT_LIMIT = 0x0015;
const MAX_HEAT_SETPOINT_LIMIT = 0x0016;
const MIN_SETPOINT_DEAD_BAND = 0x0019;
const SYSTEM_MODE = 0x001c;
const ACTIVE_PRESET_HANDLE = 0x004e;
const ACTIVE_SCHEDULE_HANDLE = 0x004f;
const PRESETS = 0x0050;
const SCHEDULES = 0x0051;
const FEATURE_MAP = 0xfffc;

const SETPOINT_RAISE_LOWER = 0x00;
const SET_ACTIVE_SCHEDULE_REQUEST = 0x05;
const SET_ACTIVE_PRESET_REQUEST = 0x06;

const SYSTEM_MODE_CHANGE = 0x00;
const SETPOINT_CHANGE = 0x03;
const ACTIVE_SCHEDULE_CHANGE = 0x06;
const ACTIVE_PRESET_CHANGE = 0x07;

const FEATURE_HEATING = 1 << 0;
const FEATURE_AUTO_MODE = 1 << 5;
const FEATURE_MATTER_SCHEDULE_CONFIGURATION = 1 << 7;
const FEATURE_PRESETS = 1 << 8;
const FEATURE_EVENTS = 1 << 9;

const SYSTEM_MODE_OFF = 0;
const SYSTEM_MODE_AUTO = 1;
const SYSTEM_MODE_RESERVED = 2;
const SYSTEM_MODE_HEAT = 4;

const RAISE_LOWER_HEAT = 0;
const ONE_DEGREE_IN_RAISE_LOWER_STEPS = 10;
const ONE_DEGREE_IN_SETPOINT_UNITS = 100;
const DEAD_BAND_STEP_IN_SETPOINT_UNITS = 10;

const SYSTEM_MODE_CHANGE_PREVIOUS = '0';
const SYSTEM_MODE_CHANGE_CURRENT = '1';
const SETPOINT_CHANGE_PREVIOUS = '2';
const SETPOINT_CHANGE_CURRENT = '3';
const HANDLE_CHANGE_PREVIOUS = '0';
const HANDLE_CHANGE_CURRENT = '1';
const PRESET_HANDLE = '0';
const SCHEDULE_HANDLE = '0';

const UNKNOWN_HANDLE = 'ff';

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

async function read(attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, THERMOSTAT_ENDPOINT, THERMOSTAT, [attributeId]), attributeId);
}

async function setpoint(attributeId: number): Promise<number> {
  return Number(await read(attributeId));
}

async function expectFeatures(features: number): Promise<void> {
  expect(Number(await read(FEATURE_MAP)) & features).toBe(features);
}

async function write(attributeId: number, value: unknown) {
  return rig.write(commissioned.nodeId, THERMOSTAT_ENDPOINT, THERMOSTAT, attributeId, value);
}

async function invoke(commandId: number, fields: Readonly<Record<string, unknown>>) {
  return rig.invoke(commissioned.nodeId, THERMOSTAT_ENDPOINT, THERMOSTAT, commandId, fields);
}

const report = (attributeId: number, value: unknown) =>
  isReport(THERMOSTAT_ENDPOINT, THERMOSTAT, attributeId, JSON.stringify(value));

const thermostatEvent = (eventId: number) => isEvent(THERMOSTAT_ENDPOINT, THERMOSTAT, eventId);

async function anotherHeatingSetpoint(): Promise<number> {
  const minimum = await setpoint(MIN_HEAT_SETPOINT_LIMIT);
  return await setpoint(OCCUPIED_HEATING_SETPOINT) === minimum ? minimum + ONE_DEGREE_IN_SETPOINT_UNITS : minimum;
}

async function settleInSystemMode(mode: number): Promise<void> {
  if ((await read(SYSTEM_MODE)) === mode) return;
  const mark = rig.frames.length;
  const result = await write(SYSTEM_MODE, mode);
  expect(result.success, result.errorMessage).toBe(true);
  await rig.waitForFrame(report(SYSTEM_MODE, mode), `SystemMode ${mode}`, mark);
}

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'thermostat-app' });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device);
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
  capture?.writeIfRequested('thermostat-app', [ROOT_NODE_ENTRY, THERMOSTAT_ENTRY]);
}, 120_000);

describe('the SDK thermostat app, through the adapter handlers', () => {
  it('is a Thermostat with its mandatory clusters (Device Library, Thermostat)', async () => {
    const thermostat = await capture.descriptorOf(THERMOSTAT_ENDPOINT);
    expect(deviceTypesIn(thermostat)).toContain(specDeviceType('Thermostat').id);
    expect(serversIn(thermostat)).toEqual(expect.arrayContaining(required('Thermostat', 'serverCluster', activity)));
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(THERMOSTAT_ENTRY, await capture.tree(THERMOSTAT_ENDPOINT));
  });

  it('switches its system mode on a write and raises a SystemModeChange event (Thermostat: SystemMode, SystemModeChange)', async () => {
    await expectFeatures(FEATURE_HEATING | FEATURE_EVENTS);
    await settleInSystemMode(SYSTEM_MODE_OFF);

    const mark = rig.frames.length;
    const result = await write(SYSTEM_MODE, SYSTEM_MODE_HEAT);
    expect(result.success, result.errorMessage).toBe(true);
    await rig.waitForFrame(report(SYSTEM_MODE, SYSTEM_MODE_HEAT), 'SystemMode Heat', mark);
    const change = eventFields(await rig.waitForFrame(thermostatEvent(SYSTEM_MODE_CHANGE), 'a SystemModeChange event', mark));
    expect(change[SYSTEM_MODE_CHANGE_PREVIOUS]).toBe(SYSTEM_MODE_OFF);
    expect(change[SYSTEM_MODE_CHANGE_CURRENT]).toBe(SYSTEM_MODE_HEAT);
  });

  it('refuses a system mode outside its enumeration with CONSTRAINT_ERROR (Thermostat: SystemModeEnum)', async () => {
    const before = await read(SYSTEM_MODE);
    const result = await write(SYSTEM_MODE, SYSTEM_MODE_RESERVED);
    expect(result.success).toBe(false);
    expect(result.errorMessage).toMatch(/CONSTRAINT_ERROR/);
    expect(await read(SYSTEM_MODE)).toBe(before);
  });

  it('takes a heating setpoint within its limits and raises a SetpointChange event (Thermostat: OccupiedHeatingSetpoint, SetpointChange)', async () => {
    await settleInSystemMode(SYSTEM_MODE_HEAT);
    const before = await setpoint(OCCUPIED_HEATING_SETPOINT);
    const target = await anotherHeatingSetpoint();

    const mark = rig.frames.length;
    const result = await write(OCCUPIED_HEATING_SETPOINT, target);
    expect(result.success, result.errorMessage).toBe(true);
    await rig.waitForFrame(report(OCCUPIED_HEATING_SETPOINT, target), `OccupiedHeatingSetpoint ${target}`, mark);
    const change = eventFields(
      await rig.waitForFrame(
        frame => thermostatEvent(SETPOINT_CHANGE)(frame) && eventFields(frame)[SETPOINT_CHANGE_CURRENT] === target,
        `a SetpointChange event to ${target}`,
        mark,
      ),
    );
    expect(change[SETPOINT_CHANGE_PREVIOUS]).toBe(before);
  });

  it('refuses a heating setpoint above its limit with CONSTRAINT_ERROR (Thermostat: OccupiedHeatingSetpoint)', async () => {
    const limit = Math.min(await setpoint(MAX_HEAT_SETPOINT_LIMIT), await setpoint(ABS_MAX_HEAT_SETPOINT_LIMIT));
    const before = await setpoint(OCCUPIED_HEATING_SETPOINT);
    const result = await write(OCCUPIED_HEATING_SETPOINT, limit + ONE_DEGREE_IN_SETPOINT_UNITS);
    expect(result.success).toBe(false);
    expect(result.errorMessage).toMatch(/CONSTRAINT_ERROR/);
    expect(await setpoint(OCCUPIED_HEATING_SETPOINT)).toBe(before);
  });

  it('raises the heating setpoint by the amount of a SetpointRaiseLower, in tenths of a degree (Thermostat: SetpointRaiseLower)', async () => {
    await settleInSystemMode(SYSTEM_MODE_HEAT);
    const minimum = await setpoint(MIN_HEAT_SETPOINT_LIMIT);
    const start = minimum + ONE_DEGREE_IN_SETPOINT_UNITS;
    if (await setpoint(OCCUPIED_HEATING_SETPOINT) !== start) {
      const mark = rig.frames.length;
      const reset = await write(OCCUPIED_HEATING_SETPOINT, start);
      expect(reset.success, reset.errorMessage).toBe(true);
      await rig.waitForFrame(report(OCCUPIED_HEATING_SETPOINT, start), `OccupiedHeatingSetpoint ${start}`, mark);
    }

    const mark = rig.frames.length;
    const result = await invoke(SETPOINT_RAISE_LOWER, { '0': RAISE_LOWER_HEAT, '1': ONE_DEGREE_IN_RAISE_LOWER_STEPS });
    expect(result.success, result.errorMessage).toBe(true);
    const raised = start + ONE_DEGREE_IN_SETPOINT_UNITS;
    await rig.waitForFrame(report(OCCUPIED_HEATING_SETPOINT, raised), `OccupiedHeatingSetpoint ${raised}`, mark);
  });

  it('keeps the heating setpoint at least the dead band below the cooling setpoint in Auto (Thermostat: MinSetpointDeadBand)', async () => {
    await expectFeatures(FEATURE_AUTO_MODE);
    await settleInSystemMode(SYSTEM_MODE_AUTO);
    const deadBand = await setpoint(MIN_SETPOINT_DEAD_BAND) * DEAD_BAND_STEP_IN_SETPOINT_UNITS;
    const cooling = await setpoint(OCCUPIED_COOLING_SETPOINT);
    const heating = await setpoint(OCCUPIED_HEATING_SETPOINT);
    const intrusion = cooling - deadBand + ONE_DEGREE_IN_SETPOINT_UNITS;

    const mark = rig.frames.length;
    const result = await write(OCCUPIED_HEATING_SETPOINT, intrusion);

    if (result.success) {
      await rig.waitForFrame(
        report(OCCUPIED_COOLING_SETPOINT, intrusion + deadBand),
        `OccupiedCoolingSetpoint pushed to ${intrusion + deadBand}`,
        mark,
      );
    } else {
      expect(result.errorMessage).toMatch(/CONSTRAINT_ERROR/);
      expect(await setpoint(OCCUPIED_HEATING_SETPOINT)).toBe(heating);
    }
    expect(await setpoint(OCCUPIED_COOLING_SETPOINT) - await setpoint(OCCUPIED_HEATING_SETPOINT))
      .toBeGreaterThanOrEqual(deadBand);
  });

  it('activates a preset on request and drops it when a setpoint is set by hand (Thermostat: SetActivePresetRequest, ActivePresetChange)', async () => {
    await expectFeatures(FEATURE_PRESETS | FEATURE_EVENTS);
    const presets = (await read(PRESETS)) as Record<string, unknown>[];
    const handle = presets[0]![PRESET_HANDLE];

    let mark = rig.frames.length;
    const result = await invoke(SET_ACTIVE_PRESET_REQUEST, { '0': handle });
    expect(result.success, result.errorMessage).toBe(true);
    await rig.waitForFrame(report(ACTIVE_PRESET_HANDLE, handle), `ActivePresetHandle ${String(handle)}`, mark);
    const change = eventFields(await rig.waitForFrame(thermostatEvent(ACTIVE_PRESET_CHANGE), 'an ActivePresetChange event', mark));
    expect(change[HANDLE_CHANGE_CURRENT]).toBe(handle);

    mark = rig.frames.length;
    const manual = await write(OCCUPIED_HEATING_SETPOINT, await anotherHeatingSetpoint());
    expect(manual.success, manual.errorMessage).toBe(true);
    await rig.waitForFrame(report(ACTIVE_PRESET_HANDLE, null), 'ActivePresetHandle cleared', mark);
  });

  it('raises an ActivePresetChange event for a setpoint write that leaves the null ActivePresetHandle as it was, an SDK deviation (Thermostat: ActivePresetChange)', async () => {
    await expectFeatures(FEATURE_PRESETS | FEATURE_EVENTS);
    if ((await read(ACTIVE_PRESET_HANDLE)) !== null) {
      const mark = rig.frames.length;
      const cleared = await write(OCCUPIED_HEATING_SETPOINT, await anotherHeatingSetpoint());
      expect(cleared.success, cleared.errorMessage).toBe(true);
      await rig.waitForFrame(report(ACTIVE_PRESET_HANDLE, null), 'ActivePresetHandle cleared', mark);
    }

    const mark = rig.frames.length;
    const target = await anotherHeatingSetpoint();
    const result = await write(OCCUPIED_HEATING_SETPOINT, target);
    expect(result.success, result.errorMessage).toBe(true);
    await rig.waitForFrame(report(OCCUPIED_HEATING_SETPOINT, target), `OccupiedHeatingSetpoint ${target}`, mark);
    const change = eventFields(
      await rig.waitForFrame(
        frame =>
          thermostatEvent(ACTIVE_PRESET_CHANGE)(frame) &&
          eventFields(frame)[HANDLE_CHANGE_PREVIOUS] === null &&
          eventFields(frame)[HANDLE_CHANGE_CURRENT] === null,
        'an ActivePresetChange event from null to null; once the SDK stops raising it, replace this wait with a SystemMode write and an awaited SystemModeChange event, which the device raises after any earlier event, and assert that no such frame precedes it since the mark',
        mark,
      ),
    );
    expect(change[HANDLE_CHANGE_PREVIOUS]).toBeNull();
    expect(change[HANDLE_CHANGE_CURRENT]).toBeNull();
    expect(await read(ACTIVE_PRESET_HANDLE)).toBeNull();
  });

  it('refuses a preset handle it does not hold, keeping the active preset (Thermostat: SetActivePresetRequest)', async () => {
    await expectFeatures(FEATURE_PRESETS);
    const before = await read(ACTIVE_PRESET_HANDLE);
    const result = await invoke(SET_ACTIVE_PRESET_REQUEST, { '0': UNKNOWN_HANDLE });
    expect(result.success).toBe(false);
    expect(await read(ACTIVE_PRESET_HANDLE)).toBe(before);
  });

  it('activates a schedule on request and raises an ActiveScheduleChange event (Thermostat: SetActiveScheduleRequest, ActiveScheduleChange)', async () => {
    await expectFeatures(FEATURE_MATTER_SCHEDULE_CONFIGURATION | FEATURE_EVENTS);
    const schedules = (await read(SCHEDULES)) as Record<string, unknown>[];
    const handle = schedules[0]![SCHEDULE_HANDLE];

    const mark = rig.frames.length;
    const result = await invoke(SET_ACTIVE_SCHEDULE_REQUEST, { '0': handle });
    expect(result.success, result.errorMessage).toBe(true);
    await rig.waitForFrame(report(ACTIVE_SCHEDULE_HANDLE, handle), `ActiveScheduleHandle ${String(handle)}`, mark);
    const change = eventFields(
      await rig.waitForFrame(thermostatEvent(ACTIVE_SCHEDULE_CHANGE), 'an ActiveScheduleChange event', mark),
    );
    expect(change[HANDLE_CHANGE_CURRENT]).toBe(handle);
  });
});
