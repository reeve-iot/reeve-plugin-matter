import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  ROOT_ENDPOINT,
  definedBySpecification,
  deviceTypesIn,
  partsIn,
  serversIn,
  unreadableAttributes,
} from './nodeModel.js';

const PROTECTION_ENDPOINT = 1;
const BREAKER_ENDPOINT = 2;

const ROOT_NODE_ENTRY = 'root-node';
const ELECTRICAL_PROTECTION_ENTRY = 'electrical-protection';

const ON_OFF = 0x0006;
const ON_OFF_ATTRIBUTE = 0x0000;
const OFF = 0x00;
const ON = 0x01;
const FEATURE_MAP = 0xfffc;
const FEATURE_OFF_ONLY = 1 << 2;

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'chip-electrical-protection-app' });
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
  capture?.writeIfRequested('chip-electrical-protection-app', [ROOT_NODE_ENTRY, ELECTRICAL_PROTECTION_ENTRY]);
}, 120_000);

describe('the SDK electrical protection app, through the adapter handlers', () => {
  it('composes device types and clusters the pinned specification model does not define yet', async () => {
    const tree = await capture.tree(PROTECTION_ENDPOINT);
    expect(partsIn(tree.get(PROTECTION_ENDPOINT)!)).toContain(BREAKER_ENDPOINT);
    const types = [...tree.values()].flatMap(deviceTypesIn);
    expect(types.filter(definedBySpecification), 'the model now defines these types; check them against it').toEqual([]);
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(ELECTRICAL_PROTECTION_ENTRY, tree);
  });

  it('answers a read of every attribute its clusters list (Core: Global Elements, AttributeList)', async () => {
    expect(await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT))).toEqual([]);
  });

  it('carries every 64-bit value of a cluster it does not know exactly through the adapter', async () => {
    const signal = new AbortController().signal;
    for (const [endpointId, descriptor] of await capture.tree(PROTECTION_ENDPOINT)) {
      for (const clusterId of serversIn(descriptor)) {
        const direct = await rig.controller.readCluster(commissioned.nodeId, endpointId, clusterId, undefined, signal);
        const wide = [...direct.values].filter(([, value]) => typeof value === 'bigint');
        const through = await rig.read(commissioned.nodeId, endpointId, clusterId);
        for (const [attributeId, value] of wide) {
          const carried = through[String(attributeId)] as bigint | number;
          expect(BigInt(carried), `endpoint ${endpointId} cluster ${clusterId} attribute ${attributeId}`).toBe(value);
        }
      }
    }
  });

  it('turns its breaker off but refuses On, having the OffOnly feature (On/Off: OffOnly, On, Off)', async () => {
    const values = await rig.read(commissioned.nodeId, BREAKER_ENDPOINT, ON_OFF, [FEATURE_MAP]);
    expect(Number(values[String(FEATURE_MAP)]) & FEATURE_OFF_ONLY).toBe(FEATURE_OFF_ONLY);

    const on = await rig.invoke(commissioned.nodeId, BREAKER_ENDPOINT, ON_OFF, ON);
    expect(on.success).toBe(false);
    expect(on.errorMessage).toMatch(/UNSUPPORTED_COMMAND/);

    const off = await rig.invoke(commissioned.nodeId, BREAKER_ENDPOINT, ON_OFF, OFF);
    expect(off.success, off.errorMessage).toBe(true);
    const state = await rig.read(commissioned.nodeId, BREAKER_ENDPOINT, ON_OFF, [ON_OFF_ATTRIBUTE]);
    expect(state[String(ON_OFF_ATTRIBUTE)]).toBe(false);
  });
});
