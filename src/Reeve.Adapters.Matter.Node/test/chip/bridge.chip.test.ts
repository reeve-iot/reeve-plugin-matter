import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  ROOT_ENDPOINT,
  type EndpointTree,
  type NodeActivity,
  deviceTypesIn,
  eventFields,
  isEvent,
  isReport,
  partsIn,
  requiredServersOf,
  scalarAttributesOf,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const AGGREGATOR_ENDPOINT = 1;
const LIGHT_ENDPOINT = 3;

const ROOT_NODE_ENTRY = 'root-node';
const BRIDGE_ENTRY = 'bridge';

const IDENTIFY = 0x0003;
const GROUPS = 0x0004;
const ON_OFF = 0x0006;
const ACTIONS = 0x0025;
const BRIDGED_DEVICE_BASIC_INFORMATION = 0x0039;
const SCENES_MANAGEMENT = 0x0062;

const BRIDGED_LIGHTS = [3, 9, 10, 11, 12];
const BRIDGED_TEMPERATURE_SENSORS = [4, 5, 7, 8];

const SDK_MISSING_CLUSTERS = [
  ...BRIDGED_LIGHTS.flatMap(endpoint => [IDENTIFY, GROUPS, SCENES_MANAGEMENT].map(cluster => `${endpoint}/${cluster}`)),
  ...BRIDGED_TEMPERATURE_SENSORS.map(endpoint => `${endpoint}/${IDENTIFY}`),
];
const SDK_UNREADABLE_CLUSTERS = new Map<number, readonly number[]>([[AGGREGATOR_ENDPOINT, [IDENTIFY]]]);

const FEATURE_MAP = 0xfffc;
const GLOBAL_ATTRIBUTES = [0xfffd, FEATURE_MAP, 0xfff8, 0xfff9, 0xfffb];
const ATTRIBUTE_LIST = 0xfffb;
const ACCEPTED_COMMAND_LIST = 0xfff9;
const SDK_MISSING_GLOBALS = BRIDGED_LIGHTS.map(endpoint => `${endpoint}/${ON_OFF}/${FEATURE_MAP}`);

const ON_OFF_ATTRIBUTE = 0x0000;
const OFF = 0x00;
const ON = 0x01;
const OFF_WITH_EFFECT = 0x40;

const ACTION_LIST = 0x0000;
const ENDPOINT_LISTS = 0x0001;
const INSTANT_ACTION = 0x00;
const START_ACTION = 0x02;
const STATE_CHANGED = 0x00;
const ACTION_ID = '0';
const ACTION_ENDPOINT_LIST_ID = '3';
const ACTION_SUPPORTED_COMMANDS = '4';
const ENDPOINT_LIST_ID = '0';
const ENDPOINT_LIST_ENDPOINTS = '3';
const EVENT_ACTION_ID = '0';
const EVENT_INVOKE_ID = '1';
const EVENT_NEW_STATE = '2';
const ACTIVE = 1;
const INACTIVE = 0;
const UNKNOWN_ACTION_ID = 0x0fff;
const INVOKE_ID = 7;

const NODE_LABEL = 0x0005;
const REACHABLE = 0x0011;
const NODE_LABEL_MAX_LENGTH = 32;

const BRIDGED_NODE = 'BridgedNode';

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;
let bridged: EndpointTree;

type Fields = Record<string, unknown>;

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'chip-bridge-app' });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device.qrPayload);
  capture = new NodeCapture(rig, commissioned.nodeId);
  activity = await capture.activity();
  bridged = await capture.tree(AGGREGATOR_ENDPOINT);
  bridged.delete(AGGREGATOR_ENDPOINT);
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
});

beforeEach(({ onTestFailed }) => {
  onTestFailed(() => capture.noteFailure());
});

afterAll(async () => {
  await closeAll(teardown);
  capture?.writeIfRequested('chip-bridge-app', [ROOT_NODE_ENTRY, BRIDGE_ENTRY]);
}, 120_000);

async function switchLight(endpointId: number, command: number, state: boolean): Promise<void> {
  const mark = rig.frames.length;
  const result = await rig.invoke(commissioned.nodeId, endpointId, ON_OFF, command);
  expect(result.success, result.errorMessage).toBe(true);
  await rig.waitForFrame(isReport(endpointId, ON_OFF, ON_OFF_ATTRIBUTE, JSON.stringify(state)), `OnOff ${state} on ${endpointId}`, mark);
}

describe('the SDK bridge app, through the adapter handlers', () => {
  it('aggregates bridged nodes that each carry their bridged basic information (Device Library: Aggregator, Bridged Node)', async () => {
    const aggregator = await capture.descriptorOf(AGGREGATOR_ENDPOINT);
    expect(deviceTypesIn(aggregator)).toContain(specDeviceType('Aggregator').id);
    expect(partsIn(aggregator).sort()).toEqual([...bridged.keys()].sort());
    for (const [endpointId, descriptor] of bridged) {
      if (deviceTypesIn(descriptor).includes(specDeviceType(BRIDGED_NODE).id)) {
        const information = await rig.read(commissioned.nodeId, endpointId, BRIDGED_DEVICE_BASIC_INFORMATION, [REACHABLE]);
        expect(valueOf(information, REACHABLE), `Reachable on endpoint ${endpointId}`).toBe(true);
      }
    }
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(BRIDGE_ENTRY, await capture.tree(AGGREGATOR_ENDPOINT));
  });

  it('serves the clusters each bridged device type requires, but for the SDK deviations (Device Library)', async () => {
    const missing = [...bridged].flatMap(([endpointId, descriptor]) => deviceTypesIn(descriptor)
      .flatMap(deviceType => requiredServersOf(deviceType, activity))
      .filter(clusterId => !serversIn(descriptor).includes(clusterId))
      .map(clusterId => `${endpointId}/${clusterId}`));
    expect([...new Set(missing)].sort(), 'the required clusters the SDK example leaves out; drop what the SDK serves')
      .toEqual([...SDK_MISSING_CLUSTERS].sort());
  });

  it('answers a read of every attribute its clusters list, but for the SDK deviations (Core: Global Elements, AttributeList)', async () => {
    const expected = await scalarAttributesOf(rig, commissioned.nodeId, SDK_UNREADABLE_CLUSTERS);
    const unreadable = await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT));
    expect(unreadable.sort(), 'the attributes the SDK example lists but fails to read; drop what the SDK fixes')
      .toEqual(expected.sort());
  });

  it('lists the mandatory global attributes in every AttributeList, but for the SDK deviations (Core: Global Elements)', async () => {
    const missing: string[] = [];
    for (const [endpointId, descriptor] of bridged) {
      for (const clusterId of serversIn(descriptor)) {
        const listed = valueOf(
          await rig.read(commissioned.nodeId, endpointId, clusterId, [ATTRIBUTE_LIST]), ATTRIBUTE_LIST,
        ) as number[];
        missing.push(...GLOBAL_ATTRIBUTES.filter(id => !listed.includes(id)).map(id => `${endpointId}/${clusterId}/${id}`));
      }
    }
    expect(missing.sort(), 'the global attributes the SDK example leaves out; drop what the SDK lists')
      .toEqual([...SDK_MISSING_GLOBALS].sort());
  });

  it('switches a bridged light on and off (On/Off: On, Off)', async () => {
    await switchLight(LIGHT_ENDPOINT, ON, true);
    await switchLight(LIGHT_ENDPOINT, OFF, false);
  });

  it('refuses OffWithEffect that its AcceptedCommandList offers, an SDK deviation (Core: AcceptedCommandList; On/Off: Lighting)', async () => {
    const accepted = valueOf(
      await rig.read(commissioned.nodeId, LIGHT_ENDPOINT, ON_OFF, [ACCEPTED_COMMAND_LIST]), ACCEPTED_COMMAND_LIST,
    ) as number[];
    expect(accepted, 'the SDK no longer offers the Lighting commands; drop the deviation').toContain(OFF_WITH_EFFECT);
    const result = await rig.invoke(commissioned.nodeId, LIGHT_ENDPOINT, ON_OFF, OFF_WITH_EFFECT, { '0': 0, '1': 0 });
    expect(result.success, 'the SDK now accepts OffWithEffect; assert its effect instead').toBe(false);
    expect(result.errorMessage).toMatch(/UNSUPPORTED_COMMAND/);
  });

  it('runs an instant action on the endpoints of its list, reporting Active then Inactive for the invoke (Actions: InstantAction, StateChanged)', async () => {
    const actions = valueOf(await rig.read(commissioned.nodeId, AGGREGATOR_ENDPOINT, ACTIONS, [ACTION_LIST]), ACTION_LIST) as Fields[];
    const lists = valueOf(await rig.read(commissioned.nodeId, AGGREGATOR_ENDPOINT, ACTIONS, [ENDPOINT_LISTS]), ENDPOINT_LISTS) as Fields[];
    const action = actions[0]!;
    const targets = lists.find(list => list[ENDPOINT_LIST_ID] === action[ACTION_ENDPOINT_LIST_ID])![ENDPOINT_LIST_ENDPOINTS] as number[];
    expect(targets.length).toBeGreaterThan(0);

    const mark = rig.frames.length;
    const result = await rig.invoke(
      commissioned.nodeId, AGGREGATOR_ENDPOINT, ACTIONS, INSTANT_ACTION, { '0': action[ACTION_ID], '1': INVOKE_ID },
    );
    expect(result.success, result.errorMessage).toBe(true);
    for (const endpointId of targets) {
      await rig.waitForFrame(isReport(endpointId, ON_OFF, ON_OFF_ATTRIBUTE, 'true'), `endpoint ${endpointId} on`, mark);
    }
    const states: number[] = [];
    let from = mark;
    for (const state of [ACTIVE, INACTIVE]) {
      const event = await rig.waitForFrame(isEvent(AGGREGATOR_ENDPOINT, ACTIONS, STATE_CHANGED), `StateChanged ${state}`, from);
      const fields = eventFields(event);
      expect(fields[EVENT_ACTION_ID]).toBe(action[ACTION_ID]);
      expect(fields[EVENT_INVOKE_ID]).toBe(INVOKE_ID);
      states.push(Number(fields[EVENT_NEW_STATE]));
      from = rig.frames.indexOf(event) + 1;
    }
    expect(states).toEqual([ACTIVE, INACTIVE]);
  });

  it('refuses an unknown action and a command its action does not support (Actions: ActionID, SupportedCommands)', async () => {
    const unknown = await rig.invoke(commissioned.nodeId, AGGREGATOR_ENDPOINT, ACTIONS, INSTANT_ACTION, { '0': UNKNOWN_ACTION_ID });
    expect(unknown.success).toBe(false);
    expect(unknown.errorMessage).toMatch(/NOT_FOUND/);

    const actions = valueOf(await rig.read(commissioned.nodeId, AGGREGATOR_ENDPOINT, ACTIONS, [ACTION_LIST]), ACTION_LIST) as Fields[];
    const action = actions.find(candidate => (Number(candidate[ACTION_SUPPORTED_COMMANDS]) & (1 << START_ACTION)) === 0)!;
    const unsupported = await rig.invoke(commissioned.nodeId, AGGREGATOR_ENDPOINT, ACTIONS, START_ACTION, { '0': action[ACTION_ID] });
    expect(unsupported.success).toBe(false);
    expect(unsupported.errorMessage).toMatch(/INVALID_COMMAND/);
  });

  it('takes a node label up to 32 characters and refuses a longer one (Bridged Device Basic Information: NodeLabel)', async () => {
    const label = 'Hall';
    const written = await rig.write(commissioned.nodeId, LIGHT_ENDPOINT, BRIDGED_DEVICE_BASIC_INFORMATION, NODE_LABEL, label);
    expect(written.success, written.errorMessage).toBe(true);
    expect(valueOf(await rig.read(commissioned.nodeId, LIGHT_ENDPOINT, BRIDGED_DEVICE_BASIC_INFORMATION, [NODE_LABEL]), NODE_LABEL))
      .toBe(label);
    const tooLong = await rig.write(
      commissioned.nodeId, LIGHT_ENDPOINT, BRIDGED_DEVICE_BASIC_INFORMATION, NODE_LABEL, 'x'.repeat(NODE_LABEL_MAX_LENGTH + 1),
    );
    expect(tooLong.success).toBe(false);
    expect(tooLong.errorMessage).toMatch(/CONSTRAINT_ERROR/);
  });
});
