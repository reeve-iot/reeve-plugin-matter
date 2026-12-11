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
  required,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const SENSOR_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const CONTACT_SENSOR_ENTRY = 'contact-sensor';

const ACCESS_CONTROL = 0x001f;
const ACL = 0x0000;
const ICD_MANAGEMENT = 0x0046;

const IDLE_MODE_DURATION = 0x0000;
const ACTIVE_MODE_THRESHOLD = 0x0002;
const REGISTERED_CLIENTS = 0x0003;
const ICD_COUNTER = 0x0004;
const OPERATING_MODE = 0x0008;
const MAXIMUM_CHECK_IN_BACKOFF = 0x0009;
const FEATURE_MAP = 0xfffc;

const REGISTER_CLIENT = 0x00;
const UNREGISTER_CLIENT = 0x02;
const STAY_ACTIVE_REQUEST = 0x03;

const CHECK_IN_PROTOCOL_SUPPORT = 1 << 0;
const USER_ACTIVE_MODE_TRIGGER = 1 << 1;
const LONG_IDLE_TIME_SUPPORT = 1 << 2;
const DYNAMIC_SIT_LIT_SUPPORT = 1 << 3;
const SIT = 0;
const LIT = 1;
const PERMANENT_CLIENT = 0;
const LIT_MINIMUM_ACTIVE_MODE_THRESHOLD_MS = 5_000;
const STAY_ACTIVE_PROMISE_CAP_MS = 30_000;

const CHECK_IN_NODE_ID = '1';
const MONITORED_SUBJECT = '2';
const ACL_SUBJECTS = '3';
const RESPONSE_ICD_COUNTER = '0';
const PROMISED_ACTIVE_DURATION = '0';

const OTHER_CLIENT = 0x04d2n;
const OTHER_CLIENT_KEY = '000102030405060708090a0b0c0d0e0f';

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

type Fields = Record<string, unknown>;

async function icdValue(attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, ROOT_ENDPOINT, ICD_MANAGEMENT, [attributeId]), attributeId);
}

const icdReport = (attributeId: number, accept: (value: unknown) => boolean) =>
  (frame: EmittedFrame): boolean =>
    frame.dataKind === REPORT
    && frame.payload['endpointId'] === ROOT_ENDPOINT
    && frame.payload['clusterId'] === ICD_MANAGEMENT
    && frame.payload['attributeId'] === attributeId
    && accept(parseExact(frame.payload['valueJson'] as string));

const responseOf = (payloadJson: string): Fields => {
  const { responseJson } = parseExact(payloadJson) as { responseJson: string };
  return parseExact(responseJson) as Fields;
};

const clientIds = (clients: unknown): bigint[] =>
  (clients as Fields[]).map(client => BigInt(client[CHECK_IN_NODE_ID] as bigint | number));

async function controllerNodeIds(): Promise<bigint[]> {
  const entries = valueOf(await rig.read(commissioned.nodeId, ROOT_ENDPOINT, ACCESS_CONTROL, [ACL]), ACL) as Fields[];
  return entries.flatMap(entry => ((entry[ACL_SUBJECTS] as (bigint | number)[] | null) ?? []).map(BigInt));
}

async function stayActive(durationMs: number): Promise<number> {
  const result = await rig.invoke(
    commissioned.nodeId, ROOT_ENDPOINT, ICD_MANAGEMENT, STAY_ACTIVE_REQUEST, { '0': durationMs },
  );
  expect(result.success, result.errorMessage).toBe(true);
  return Number(responseOf(result.payloadJson!)[PROMISED_ACTIVE_DURATION]);
}

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'lit-icd-app' });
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
  capture?.writeIfRequested('lit-icd-app', [ROOT_NODE_ENTRY, CONTACT_SENSOR_ENTRY]);
}, 120_000);

describe('the SDK LIT ICD app, through the adapter handlers', () => {
  it('is a Contact Sensor on a node that can run as a long idle time ICD (Device Library: Contact Sensor; ICD Management: LongIdleTimeSupport)', async () => {
    const sensor = await capture.descriptorOf(SENSOR_ENDPOINT);
    expect(deviceTypesIn(sensor)).toContain(specDeviceType('ContactSensor').id);
    expect(serversIn(sensor)).toEqual(expect.arrayContaining(required('ContactSensor', 'serverCluster', activity)));
    const root = await capture.descriptorOf(ROOT_ENDPOINT);
    expect(serversIn(root)).toContain(ICD_MANAGEMENT);
    const features = Number(await icdValue(FEATURE_MAP));
    const lit = CHECK_IN_PROTOCOL_SUPPORT | USER_ACTIVE_MODE_TRIGGER | LONG_IDLE_TIME_SUPPORT;
    expect(features & lit, 'LongIdleTimeSupport requires CheckInProtocolSupport and UserActiveModeTrigger').toBe(lit);
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, root]]));
    await capture.record(CONTACT_SENSOR_ENTRY, await capture.tree(SENSOR_ENDPOINT));
  });

  it('answers a read of every attribute its clusters list (Core: Global Elements, AttributeList)', async () => {
    expect(await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT))).toEqual([]);
  });

  it('keeps its timing within the bounds a LIT ICD must hold (ICD Management: ActiveModeThreshold, MaximumCheckInBackoff)', async () => {
    const idleSeconds = Number(await icdValue(IDLE_MODE_DURATION));
    expect(Number(await icdValue(MAXIMUM_CHECK_IN_BACKOFF))).toBeGreaterThanOrEqual(idleSeconds);
    expect(Number(await icdValue(ACTIVE_MODE_THRESHOLD))).toBeGreaterThanOrEqual(LIT_MINIMUM_ACTIVE_MODE_THRESHOLD_MS);
  });

  it('promises to stay active at least as long as asked, up to 30 seconds (ICD Management: StayActiveRequest)', async () => {
    for (const requested of [STAY_ACTIVE_PROMISE_CAP_MS * 2, 1_000]) {
      expect(await stayActive(requested)).toBeGreaterThanOrEqual(Math.min(requested, STAY_ACTIVE_PROMISE_CAP_MS));
    }
  });

  it('runs short idle until a client registers, then long idle with the controller registered for its Check-Ins (ICD Management: DynamicSitLitSupport, RegisterClient, UnregisterClient)', async () => {
    expect(Number(await icdValue(FEATURE_MAP)) & DYNAMIC_SIT_LIT_SUPPORT).toBe(DYNAMIC_SIT_LIT_SUPPORT);
    expect(await icdValue(OPERATING_MODE)).toBe(SIT);
    expect(await icdValue(REGISTERED_CLIENTS)).toEqual([]);
    const controller = await controllerNodeIds();

    const mark = rig.frames.length;
    const registered = await rig.invoke(commissioned.nodeId, ROOT_ENDPOINT, ICD_MANAGEMENT, REGISTER_CLIENT, {
      '0': OTHER_CLIENT, '1': OTHER_CLIENT, '2': OTHER_CLIENT_KEY, '4': PERMANENT_CLIENT,
    });
    expect(registered.success, registered.errorMessage).toBe(true);
    expect(responseOf(registered.payloadJson!)[RESPONSE_ICD_COUNTER]).toBe(await icdValue(ICD_COUNTER));
    await rig.waitForFrame(icdReport(OPERATING_MODE, mode => mode === LIT), 'OperatingMode LIT', mark);
    const both = await rig.waitForFrame(icdReport(REGISTERED_CLIENTS, clients =>
      clientIds(clients).includes(OTHER_CLIENT) && clientIds(clients).some(id => controller.includes(id))),
    'the controller registered beside the other client', mark);
    const own = (parseExact(both.payload['valueJson'] as string) as Fields[])
      .find(client => controller.includes(BigInt(client[CHECK_IN_NODE_ID] as bigint | number)))!;
    expect(controller).toContain(BigInt(own[MONITORED_SUBJECT] as bigint | number));

    const unregisterMark = rig.frames.length;
    const unregistered = await rig.invoke(
      commissioned.nodeId, ROOT_ENDPOINT, ICD_MANAGEMENT, UNREGISTER_CLIENT, { '0': OTHER_CLIENT },
    );
    expect(unregistered.success, unregistered.errorMessage).toBe(true);
    await rig.waitForFrame(icdReport(REGISTERED_CLIENTS, clients =>
      !clientIds(clients).includes(OTHER_CLIENT) && clientIds(clients).some(id => controller.includes(id))),
    'only the controller left registered', unregisterMark);
  });
});
