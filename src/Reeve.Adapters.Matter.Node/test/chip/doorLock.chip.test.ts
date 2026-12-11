import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, type EmittedFrame } from './AdapterRig.js';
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

const LOCK_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const DOOR_LOCK_ENTRY = 'door-lock';

const DOOR_LOCK = 0x0101;
const LOCK_STATE = 0x0000;
const DOOR_STATE = 0x0003;
const FEATURE_MAP = 0xfffc;

const LOCK_DOOR = 0x00;
const UNLOCK_DOOR = 0x01;
const UNBOLT_DOOR = 0x27;
const TIMED_INVOKE_MS = 5000;

const DOOR_LOCK_ALARM = 0x00;
const DOOR_STATE_CHANGE = 0x01;
const LOCK_OPERATION = 0x02;

const FEATURE_DOOR_POSITION_SENSOR = 1 << 5;
const FEATURE_UNBOLTING = 1 << 12;

const LOCK_STATE_LOCKED = 1;
const LOCK_STATE_UNLOCKED = 2;

const DOOR_STATE_OPEN = 0;
const DOOR_STATE_CLOSED = 1;

const OPERATION_TYPE_LOCK = 0;
const OPERATION_TYPE_UNLOCK = 1;
const OPERATION_TYPE_UNLATCH = 4;

const OPERATION_SOURCE_MANUAL = 1;
const OPERATION_SOURCE_REMOTE = 7;

const ALARM_LOCK_JAMMED = 0;

const LOCK_OPERATION_TYPE = '0';
const LOCK_OPERATION_SOURCE = '1';
const LOCK_OPERATION_SOURCE_NODE = '4';
const DOOR_STATE_CHANGE_DOOR_STATE = '0';
const DOOR_LOCK_ALARM_CODE = '0';

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

async function read(attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, LOCK_ENDPOINT, DOOR_LOCK, [attributeId]), attributeId);
}

async function featureMap(): Promise<number> {
  return Number(await read(FEATURE_MAP));
}

async function timed(commandId: number): Promise<void> {
  const result = await rig.invoke(commissioned.nodeId, LOCK_ENDPOINT, DOOR_LOCK, commandId, {}, TIMED_INVOKE_MS);
  expect(result.success, result.errorMessage).toBe(true);
}

const lockStateReport = (value: number) => isReport(LOCK_ENDPOINT, DOOR_LOCK, LOCK_STATE, JSON.stringify(value));

const lockOperation = (type: number) => (frame: EmittedFrame): boolean =>
  isEvent(LOCK_ENDPOINT, DOOR_LOCK, LOCK_OPERATION)(frame) && eventFields(frame)[LOCK_OPERATION_TYPE] === type;

async function settleIn(state: number): Promise<void> {
  if ((await read(LOCK_STATE)) === state) return;
  const mark = rig.frames.length;
  await timed(state === LOCK_STATE_LOCKED ? LOCK_DOOR : UNLOCK_DOOR);
  await rig.waitForFrame(lockStateReport(state), `the lock settling in state ${state}`, mark);
}

async function operationSince(mark: number, type: number, description: string): Promise<EmittedFrame> {
  return rig.waitForFrame(lockOperation(type), description, mark);
}

const operationsBetween = (mark: number, until: EmittedFrame, type: number): EmittedFrame[] =>
  rig.frames.slice(mark, rig.frames.indexOf(until)).filter(lockOperation(type));

beforeAll(async () => {
  device = await ChipDevice.start({ app: 'chip-lock-app', pipe: true });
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
  capture?.writeIfRequested('chip-lock-app', [ROOT_NODE_ENTRY, DOOR_LOCK_ENTRY]);
}, 120_000);

describe('the SDK lock app, through the adapter handlers', () => {
  it('is a Door Lock with its mandatory clusters, its battery on the same endpoint (Device Library 8.1)', async () => {
    const lock = await capture.descriptorOf(LOCK_ENDPOINT);
    expect(deviceTypesIn(lock)).toContain(specDeviceType('DoorLock').id);
    expect(deviceTypesIn(lock)).toContain(specDeviceType('PowerSource').id);
    expect(serversIn(lock)).toEqual(expect.arrayContaining(required('DoorLock', 'serverCluster', activity)));
    expect(serversIn(lock)).toEqual(expect.arrayContaining(required('PowerSource', 'serverCluster', activity)));
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(DOOR_LOCK_ENTRY, await capture.tree(LOCK_ENDPOINT));
  });

  it('refuses LockDoor outside a timed interaction (Application Cluster 5.2.10, Core 8.7.2)', async () => {
    const result = await rig.invoke(commissioned.nodeId, LOCK_ENDPOINT, DOOR_LOCK, LOCK_DOOR);
    expect(result.success).toBe(false);
    expect(result.errorMessage).toMatch(/NEEDS_TIMED_INTERACTION/);
  });

  it('pulls the latch on UnlockDoor, an Unlatch operation before the Unlock one (Application Cluster 5.2.10.2, 5.2.11.3)', async () => {
    expect(await featureMap() & FEATURE_UNBOLTING).toBe(FEATURE_UNBOLTING);
    await settleIn(LOCK_STATE_LOCKED);

    const mark = rig.frames.length;
    await timed(UNLOCK_DOOR);
    const unlock = await operationSince(mark, OPERATION_TYPE_UNLOCK, 'a LockOperation of type Unlock');
    expect(operationsBetween(mark, unlock, OPERATION_TYPE_UNLATCH), 'an Unlatch operation before the Unlock one')
      .toHaveLength(1);
    expect(eventFields(unlock)[LOCK_OPERATION_SOURCE]).toBe(OPERATION_SOURCE_REMOTE);
    expect(eventFields(unlock)[LOCK_OPERATION_SOURCE_NODE]).toBeTypeOf('number');
    await rig.waitForFrame(lockStateReport(LOCK_STATE_UNLOCKED), 'LockState Unlocked', mark);
  });

  it('unbolts on UnboltDoor without pulling the latch (Application Cluster 5.2.10.25, 5.2.11.3)', async () => {
    await settleIn(LOCK_STATE_LOCKED);

    const mark = rig.frames.length;
    await timed(UNBOLT_DOOR);
    const unlock = await operationSince(mark, OPERATION_TYPE_UNLOCK, 'a LockOperation of type Unlock');
    expect(operationsBetween(mark, unlock, OPERATION_TYPE_UNLATCH), 'no Unlatch operation').toHaveLength(0);
    expect(eventFields(unlock)[LOCK_OPERATION_SOURCE]).toBe(OPERATION_SOURCE_REMOTE);
    expect(eventFields(unlock)[LOCK_OPERATION_SOURCE_NODE]).toBeTypeOf('number');
    await rig.waitForFrame(lockStateReport(LOCK_STATE_UNLOCKED), 'LockState Unlocked', mark);
  });

  it('locks on LockDoor, reporting Locked and a remote Lock operation (Application Cluster 5.2.10.1)', async () => {
    await settleIn(LOCK_STATE_UNLOCKED);

    const mark = rig.frames.length;
    await timed(LOCK_DOOR);
    await rig.waitForFrame(lockStateReport(LOCK_STATE_LOCKED), 'LockState Locked', mark);
    const operation = eventFields(
      await rig.waitForFrame(lockOperation(OPERATION_TYPE_LOCK), 'a LockOperation of type Lock', mark),
    );
    expect(operation[LOCK_OPERATION_SOURCE]).toBe(OPERATION_SOURCE_REMOTE);
    expect(operation[LOCK_OPERATION_SOURCE_NODE]).toBeTypeOf('number');
  });

  it('reports a lock turned by hand as a manual Lock operation with no source node (Application Cluster 5.2.11.3)', async () => {
    await settleIn(LOCK_STATE_UNLOCKED);

    const mark = rig.frames.length;
    await device.pipe({ Cmd: 'Lock', Params: { EndpointId: LOCK_ENDPOINT, OperationSource: OPERATION_SOURCE_MANUAL } });
    await rig.waitForFrame(lockStateReport(LOCK_STATE_LOCKED), 'LockState Locked', mark);
    const operation = eventFields(
      await rig.waitForFrame(lockOperation(OPERATION_TYPE_LOCK), 'a LockOperation of type Lock', mark),
    );
    expect(operation[LOCK_OPERATION_SOURCE]).toBe(OPERATION_SOURCE_MANUAL);
    expect(operation[LOCK_OPERATION_SOURCE_NODE]).toBeNull();
  });

  it('reports the door opening and closing from its position sensor (Application Cluster 5.2.9.4, 5.2.11.2)', async () => {
    expect(await featureMap() & FEATURE_DOOR_POSITION_SENSOR).toBe(FEATURE_DOOR_POSITION_SENSOR);
    const first = (await read(DOOR_STATE)) === DOOR_STATE_OPEN ? DOOR_STATE_CLOSED : DOOR_STATE_OPEN;
    const second = first === DOOR_STATE_OPEN ? DOOR_STATE_CLOSED : DOOR_STATE_OPEN;

    for (const target of [first, second]) {
      const mark = rig.frames.length;
      await device.pipe({ Cmd: 'SetDoorState', Params: { EndpointId: LOCK_ENDPOINT, DoorState: target } });
      await rig.waitForFrame(
        isReport(LOCK_ENDPOINT, DOOR_LOCK, DOOR_STATE, JSON.stringify(target)), `DoorState ${target}`, mark,
      );
      const change = eventFields(
        await rig.waitForFrame(isEvent(LOCK_ENDPOINT, DOOR_LOCK, DOOR_STATE_CHANGE), 'a DoorStateChange event', mark),
      );
      expect(change[DOOR_STATE_CHANGE_DOOR_STATE]).toBe(target);
    }
  });

  it('raises a DoorLockAlarm event when the bolt jams (Application Cluster 5.2.11.1)', async () => {
    const mark = rig.frames.length;
    await device.pipe({ Cmd: 'SendDoorLockAlarm', Params: { EndpointId: LOCK_ENDPOINT, AlarmCode: ALARM_LOCK_JAMMED } });
    const alarm = eventFields(
      await rig.waitForFrame(isEvent(LOCK_ENDPOINT, DOOR_LOCK, DOOR_LOCK_ALARM), 'a DoorLockAlarm event', mark),
    );
    expect(alarm[DOOR_LOCK_ALARM_CODE]).toBe(ALARM_LOCK_JAMMED);
  });
});
