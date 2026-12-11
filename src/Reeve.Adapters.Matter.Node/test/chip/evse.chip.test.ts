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
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const EVSE_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const EVSE_ENTRY = 'evse';

const GENERAL_DIAGNOSTICS = 0x0033;
const TEST_EVENT_TRIGGER = 0x00;
const ENABLE_KEY = '00112233445566778899aabbccddeeff';
const TRIGGER_INSTALLATION = 0x0099_0000_0000_0000n;
const TRIGGER_PLUGGED_IN = 0x0099_0000_0000_0002n;
const TRIGGER_UNPLUGGED = 0x0099_0000_0000_0003n;
const TRIGGER_CHARGE_DEMAND = 0x0099_0000_0000_0004n;
const TRIGGER_NO_CHARGE_DEMAND = 0x0099_0000_0000_0005n;
const TRIGGER_GROUND_FAULT = 0x0099_0000_0000_0010n;
const TRIGGER_FAULTS_CLEARED = 0x0099_0000_0000_0012n;

const ENERGY_EVSE = 0x0099;
const STATE = 0x0000;
const SUPPLY_STATE = 0x0001;
const FAULT_STATE = 0x0002;
const CIRCUIT_CAPACITY = 0x0005;
const MAXIMUM_CHARGE_CURRENT = 0x0007;
const SESSION_ID = 0x0040;
const FEATURE_MAP = 0xfffc;
const FEATURE_CHARGING_PREFERENCES = 1 << 0;

const DISABLE = 0x01;
const ENABLE_CHARGING = 0x02;
const SET_TARGETS = 0x05;
const GET_TARGETS = 0x06;
const TIMED_INVOKE_MS = 5000;

const EV_CONNECTED = 0x00;
const EV_NOT_DETECTED = 0x01;
const ENERGY_TRANSFER_STARTED = 0x02;
const ENERGY_TRANSFER_STOPPED = 0x03;
const FAULT = 0x04;

const STATE_NOT_PLUGGED_IN = 0;
const STATE_PLUGGED_IN_NO_DEMAND = 1;
const STATE_PLUGGED_IN_DEMAND = 2;
const STATE_PLUGGED_IN_CHARGING = 3;
const STATE_FAULT = 6;
const SUPPLY_DISABLED = 0;
const SUPPLY_CHARGING_ENABLED = 1;
const SUPPLY_DISABLED_ERROR = 3;
const FAULT_NO_ERROR = 0;
const FAULT_GROUND_FAULT = 7;
const STOPPED_BY_EV = 0;

const MINIMUM_CURRENT_MA = 6000;
const REQUESTED_MAXIMUM_CURRENT_MA = 80_000;
const EVERY_DAY = 0x7f;
const TARGET_MINUTES_PAST_MIDNIGHT = 420;
const TARGET_STATE_OF_CHARGE = 80;

const SESSION = '0';
const EVENT_STATE = '1';
const MAXIMUM_CURRENT = '2';
const STOP_REASON = '2';
const FAULT_PREVIOUS = '2';
const FAULT_CURRENT = '4';
const SCHEDULES = '0';

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

type Fields = Record<string, unknown>;

async function evse(attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, EVSE_ENDPOINT, ENERGY_EVSE, [attributeId]), attributeId);
}

const evseReport = (attributeId: number, value: unknown) =>
  isReport(EVSE_ENDPOINT, ENERGY_EVSE, attributeId, JSON.stringify(value));

const evseValue = (attributeId: number, accept: (value: number) => boolean) => (frame: EmittedFrame): boolean =>
  frame.dataKind === REPORT
  && frame.payload['endpointId'] === EVSE_ENDPOINT
  && frame.payload['clusterId'] === ENERGY_EVSE
  && frame.payload['attributeId'] === attributeId
  && accept(Number(parseExact(frame.payload['valueJson'] as string)));

const evseEvent = (eventId: number) => isEvent(EVSE_ENDPOINT, ENERGY_EVSE, eventId);

async function trigger(eventTrigger: bigint, state: number, what: string): Promise<number> {
  const mark = rig.frames.length;
  const result = await rig.invoke(
    commissioned.nodeId, ROOT_ENDPOINT, GENERAL_DIAGNOSTICS, TEST_EVENT_TRIGGER, { '0': ENABLE_KEY, '1': eventTrigger },
  );
  expect(result.success, result.errorMessage).toBe(true);
  await rig.waitForFrame(evseReport(STATE, state), what, mark);
  return mark;
}

async function timed(commandId: number, fields: Fields = {}) {
  const result = await rig.invoke(commissioned.nodeId, EVSE_ENDPOINT, ENERGY_EVSE, commandId, fields, TIMED_INVOKE_MS);
  expect(result.success, result.errorMessage).toBe(true);
  const { responseJson } = parseExact(result.payloadJson!) as { responseJson?: string };
  return responseJson === undefined ? {} : (parseExact(responseJson) as Fields);
}

async function enableCharging(maximum: number): Promise<void> {
  await timed(ENABLE_CHARGING, { '0': null, '1': MINIMUM_CURRENT_MA, '2': maximum });
}

async function eventSince(mark: number, eventId: number, what: string): Promise<Fields> {
  return eventFields(await rig.waitForFrame(evseEvent(eventId), what, mark));
}

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'chip-evse-app', args: ['--enable-key', ENABLE_KEY] });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device.qrPayload);
  capture = new NodeCapture(rig, commissioned.nodeId);
  activity = await capture.activity();
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
  const mark = rig.frames.length;
  const installed = await rig.invoke(
    commissioned.nodeId, ROOT_ENDPOINT, GENERAL_DIAGNOSTICS, TEST_EVENT_TRIGGER, { '0': ENABLE_KEY, '1': TRIGGER_INSTALLATION },
  );
  expect(installed.success, installed.errorMessage).toBe(true);
  await rig.waitForFrame(evseValue(CIRCUIT_CAPACITY, capacity => capacity > 0), 'a circuit capacity after installation', mark);
});

beforeEach(({ onTestFailed }) => {
  onTestFailed(() => capture.noteFailure());
});

afterAll(async () => {
  await closeAll(teardown);
  capture?.writeIfRequested('chip-evse-app', [ROOT_NODE_ENTRY, EVSE_ENTRY]);
}, 120_000);

describe('the SDK EV charger app, through the adapter handlers', () => {
  it('is an EVSE with its mandatory clusters and composed device types on one endpoint (Device Library, EVSE)', async () => {
    const charger = await capture.descriptorOf(EVSE_ENDPOINT);
    expect(deviceTypesIn(charger)).toEqual(expect.arrayContaining(
      [specDeviceType('EnergyEvse').id, ...required('EnergyEvse', 'deviceType', activity)],
    ));
    expect(serversIn(charger)).toEqual(expect.arrayContaining(required('EnergyEvse', 'serverCluster', activity)));
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(EVSE_ENTRY, await capture.tree(EVSE_ENDPOINT));
  });

  it('answers a read of every attribute its clusters list (Core: Global Elements, AttributeList)', async () => {
    expect(await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT))).toEqual([]);
  });

  it('refuses EnableCharging outside a timed interaction (Energy EVSE: EnableCharging, Core: timed invoke)', async () => {
    const result = await rig.invoke(
      commissioned.nodeId, EVSE_ENDPOINT, ENERGY_EVSE, ENABLE_CHARGING,
      { '0': null, '1': MINIMUM_CURRENT_MA, '2': REQUESTED_MAXIMUM_CURRENT_MA },
    );
    expect(result.success).toBe(false);
    expect(result.errorMessage).toMatch(/NEEDS_TIMED_INTERACTION/);
  });

  it('refuses a minimum charge current above the maximum with CONSTRAINT_ERROR (Energy EVSE: EnableCharging)', async () => {
    const before = await evse(SUPPLY_STATE);
    const result = await rig.invoke(
      commissioned.nodeId, EVSE_ENDPOINT, ENERGY_EVSE, ENABLE_CHARGING,
      { '0': null, '1': REQUESTED_MAXIMUM_CURRENT_MA, '2': MINIMUM_CURRENT_MA }, TIMED_INVOKE_MS,
    );
    expect(result.success).toBe(false);
    expect(result.errorMessage).toMatch(/CONSTRAINT_ERROR/);
    expect(await evse(SUPPLY_STATE)).toBe(before);
  });

  it('runs a charging session from plug-in to unplug with its events, capped at the circuit capacity (Energy EVSE)', async () => {
    const capacity = Number(await evse(CIRCUIT_CAPACITY));
    expect(REQUESTED_MAXIMUM_CURRENT_MA).toBeGreaterThan(capacity);

    let mark = await trigger(TRIGGER_PLUGGED_IN, STATE_PLUGGED_IN_NO_DEMAND, 'State PluggedInNoDemand');
    const session = (await eventSince(mark, EV_CONNECTED, 'an EVConnected event'))[SESSION];
    expect(await evse(SESSION_ID)).toBe(session);

    await trigger(TRIGGER_CHARGE_DEMAND, STATE_PLUGGED_IN_DEMAND, 'State PluggedInDemand');

    mark = rig.frames.length;
    await enableCharging(REQUESTED_MAXIMUM_CURRENT_MA);
    await rig.waitForFrame(evseReport(SUPPLY_STATE, SUPPLY_CHARGING_ENABLED), 'SupplyState ChargingEnabled', mark);
    await rig.waitForFrame(evseReport(STATE, STATE_PLUGGED_IN_CHARGING), 'State PluggedInCharging', mark);
    const started = await eventSince(mark, ENERGY_TRANSFER_STARTED, 'an EnergyTransferStarted event');
    expect(started[SESSION]).toBe(session);
    expect(started[MAXIMUM_CURRENT]).toBe(capacity);
    expect(await evse(MAXIMUM_CHARGE_CURRENT)).toBe(capacity);

    mark = await trigger(TRIGGER_NO_CHARGE_DEMAND, STATE_PLUGGED_IN_NO_DEMAND, 'State PluggedInNoDemand');
    const stopped = await eventSince(mark, ENERGY_TRANSFER_STOPPED, 'an EnergyTransferStopped event');
    expect(stopped[SESSION]).toBe(session);
    expect(stopped[EVENT_STATE]).toBe(STATE_PLUGGED_IN_CHARGING);
    expect(stopped[STOP_REASON]).toBe(STOPPED_BY_EV);

    mark = rig.frames.length;
    await timed(DISABLE);
    await rig.waitForFrame(evseReport(SUPPLY_STATE, SUPPLY_DISABLED), 'SupplyState Disabled', mark);

    mark = await trigger(TRIGGER_UNPLUGGED, STATE_NOT_PLUGGED_IN, 'State NotPluggedIn');
    const gone = await eventSince(mark, EV_NOT_DETECTED, 'an EVNotDetected event');
    expect(gone[SESSION]).toBe(session);
    expect(gone[EVENT_STATE]).toBe(STATE_PLUGGED_IN_NO_DEMAND);
  });

  it('enters Fault on a ground fault, disables its supply, and recovers when it clears (Energy EVSE: FaultState, Fault)', async () => {
    const stateBefore = await evse(STATE);
    const supplyBefore = await evse(SUPPLY_STATE);

    let mark = await trigger(TRIGGER_GROUND_FAULT, STATE_FAULT, 'State Fault');
    await rig.waitForFrame(evseReport(FAULT_STATE, FAULT_GROUND_FAULT), 'FaultState GroundFault', mark);
    await rig.waitForFrame(evseReport(SUPPLY_STATE, SUPPLY_DISABLED_ERROR), 'SupplyState DisabledError', mark);
    const raised = await eventSince(mark, FAULT, 'a Fault event');
    expect(raised[EVENT_STATE]).toBe(stateBefore);
    expect(raised[FAULT_PREVIOUS]).toBe(FAULT_NO_ERROR);
    expect(raised[FAULT_CURRENT]).toBe(FAULT_GROUND_FAULT);

    mark = await trigger(TRIGGER_FAULTS_CLEARED, Number(stateBefore), `State back to ${String(stateBefore)}`);
    await rig.waitForFrame(evseReport(FAULT_STATE, FAULT_NO_ERROR), 'FaultState NoError', mark);
    await rig.waitForFrame(evseReport(SUPPLY_STATE, supplyBefore), `SupplyState back to ${String(supplyBefore)}`, mark);
    const cleared = await eventSince(mark, FAULT, 'a Fault event for the cleared fault');
    expect(cleared[FAULT_PREVIOUS]).toBe(FAULT_GROUND_FAULT);
    expect(cleared[FAULT_CURRENT]).toBe(FAULT_NO_ERROR);
  });

  it('returns the charging targets it was given (Energy EVSE: SetTargets, GetTargets)', async () => {
    expect(Number(await evse(FEATURE_MAP)) & FEATURE_CHARGING_PREFERENCES).toBe(FEATURE_CHARGING_PREFERENCES);
    const schedules = [{ '0': EVERY_DAY, '1': [{ '0': TARGET_MINUTES_PAST_MIDNIGHT, '1': TARGET_STATE_OF_CHARGE }] }];
    await timed(SET_TARGETS, { [SCHEDULES]: schedules });
    expect((await timed(GET_TARGETS))[SCHEDULES]).toEqual(schedules);
  });
});
