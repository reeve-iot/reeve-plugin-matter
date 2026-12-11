import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, parseExact } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  ROOT_ENDPOINT,
  controllerNodeIds,
  deviceTypesIn,
  eventFields,
  isEvent,
  scalarAttributesOf,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const AGGREGATOR_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const FABRIC_BRIDGE_ENTRY = 'fabric-bridge';

const IDENTIFY = 0x0003;
const COMMISSIONER_CONTROL = 0x0751;

const SDK_UNREADABLE_CLUSTERS = new Map<number, readonly number[]>([[AGGREGATOR_ENDPOINT, [IDENTIFY]]]);

const SUPPORTED_DEVICE_CATEGORIES = 0x0000;
const FABRIC_SYNCHRONIZATION = 1 << 0;
const REQUEST_COMMISSIONING_APPROVAL = 0x00;
const COMMISSION_NODE = 0x01;
const COMMISSIONING_REQUEST_RESULT = 0x00;

const REQUEST_ID = 5n;
const VENDOR_ID = 0xfff1;
const PRODUCT_ID = 0x8000;
const RESPONSE_TIMEOUT_SECONDS = 30;
const RESPONSE_TIMEOUT_TOO_SHORT = 29;

const RESULT_REQUEST_ID = '0';
const RESULT_CLIENT_NODE_ID = '1';
const RESULT_STATUS_CODE = '2';
const STATUS_SUCCESS = 0;

const WINDOW_TIMEOUT = '0';
const WINDOW_VERIFIER = '1';
const WINDOW_DISCRIMINATOR = '2';
const WINDOW_ITERATIONS = '3';
const WINDOW_SALT = '4';
const VERIFIER_BYTES = 97;
const MAX_DISCRIMINATOR = 0x0fff;
const MIN_ITERATIONS = 1_000;
const MAX_ITERATIONS = 100_000;
const MIN_SALT_BYTES = 16;
const MAX_SALT_BYTES = 32;

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;

type Fields = Record<string, unknown>;

const commissionNode = (responseTimeoutSeconds: number) => rig.invoke(
  commissioned.nodeId, AGGREGATOR_ENDPOINT, COMMISSIONER_CONTROL, COMMISSION_NODE,
  { '0': REQUEST_ID, '1': responseTimeoutSeconds },
);

const bytesIn = (hex: unknown): number => String(hex).length / 2;

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'fabric-bridge-app' });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device.qrPayload);
  capture = new NodeCapture(rig, commissioned.nodeId);
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
});

beforeEach(({ onTestFailed }) => {
  onTestFailed(() => capture.noteFailure());
});

afterAll(async () => {
  await closeAll(teardown);
  capture?.writeIfRequested('fabric-bridge-app', [ROOT_NODE_ENTRY, FABRIC_BRIDGE_ENTRY]);
}, 120_000);

describe('the SDK fabric bridge app, through the adapter handlers', () => {
  it('is an Aggregator that synchronizes fabrics through Commissioner Control (Device Library: Aggregator, FabricSynchronization)', async () => {
    const aggregator = await capture.descriptorOf(AGGREGATOR_ENDPOINT);
    expect(deviceTypesIn(aggregator)).toContain(specDeviceType('Aggregator').id);
    expect(serversIn(aggregator)).toContain(COMMISSIONER_CONTROL);
    const categories = valueOf(
      await rig.read(commissioned.nodeId, AGGREGATOR_ENDPOINT, COMMISSIONER_CONTROL, [SUPPORTED_DEVICE_CATEGORIES]),
      SUPPORTED_DEVICE_CATEGORIES,
    );
    expect(Number(categories) & FABRIC_SYNCHRONIZATION).toBe(FABRIC_SYNCHRONIZATION);
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(FABRIC_BRIDGE_ENTRY, await capture.tree(AGGREGATOR_ENDPOINT));
  });

  it('answers a read of every attribute its clusters list, but for the SDK deviations (Core: Global Elements, AttributeList)', async () => {
    const expected = await scalarAttributesOf(rig, commissioned.nodeId, SDK_UNREADABLE_CLUSTERS);
    const unreadable = await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT));
    expect(unreadable.sort(), 'the attributes the SDK example lists but fails to read; drop what the SDK fixes')
      .toEqual(expected.sort());
  });

  it('refuses to commission a node before the request is approved (Commissioner Control: CommissionNode)', async () => {
    const result = await commissionNode(RESPONSE_TIMEOUT_SECONDS);
    expect(result.success).toBe(false);
    expect(result.errorMessage).toMatch(/FAILURE/);
  });

  it('approves a commissioning request with a result event for this controller (Commissioner Control: RequestCommissioningApproval, CommissioningRequestResult)', async () => {
    const mark = rig.frames.length;
    const result = await rig.invoke(
      commissioned.nodeId, AGGREGATOR_ENDPOINT, COMMISSIONER_CONTROL, REQUEST_COMMISSIONING_APPROVAL,
      { '0': REQUEST_ID, '1': VENDOR_ID, '2': PRODUCT_ID },
    );
    expect(result.success, result.errorMessage).toBe(true);
    const fields = eventFields(await rig.waitForFrame(
      isEvent(AGGREGATOR_ENDPOINT, COMMISSIONER_CONTROL, COMMISSIONING_REQUEST_RESULT), 'CommissioningRequestResult', mark,
    ));
    expect(BigInt(fields[RESULT_REQUEST_ID] as bigint | number)).toBe(REQUEST_ID);
    expect(await controllerNodeIds(rig, commissioned.nodeId)).toContain(BigInt(fields[RESULT_CLIENT_NODE_ID] as bigint | number));
    expect(fields[RESULT_STATUS_CODE]).toBe(STATUS_SUCCESS);
  });

  it('answers an approved CommissionNode with a commissioning window to open on the node, refusing a response timeout under 30 s (Commissioner Control: CommissionNode, ReverseOpenCommissioningWindow)', async () => {
    const tooShort = await commissionNode(RESPONSE_TIMEOUT_TOO_SHORT);
    expect(tooShort.success).toBe(false);
    expect(tooShort.errorMessage).toMatch(/CONSTRAINT_ERROR/);

    const result = await commissionNode(RESPONSE_TIMEOUT_SECONDS);
    expect(result.success, result.errorMessage).toBe(true);
    const { responseJson } = parseExact(result.payloadJson!) as { responseJson: string };
    const window = parseExact(responseJson) as Fields;
    expect(Number(window[WINDOW_TIMEOUT])).toBeGreaterThan(0);
    expect(bytesIn(window[WINDOW_VERIFIER])).toBe(VERIFIER_BYTES);
    expect(Number(window[WINDOW_DISCRIMINATOR])).toBeLessThanOrEqual(MAX_DISCRIMINATOR);
    expect(Number(window[WINDOW_ITERATIONS])).toBeGreaterThanOrEqual(MIN_ITERATIONS);
    expect(Number(window[WINDOW_ITERATIONS])).toBeLessThanOrEqual(MAX_ITERATIONS);
    expect(bytesIn(window[WINDOW_SALT])).toBeGreaterThanOrEqual(MIN_SALT_BYTES);
    expect(bytesIn(window[WINDOW_SALT])).toBeLessThanOrEqual(MAX_SALT_BYTES);
  });
});
