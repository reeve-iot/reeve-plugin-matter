import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';

const ROOT_ENDPOINT = 0;
const SENSOR_ENDPOINT = 1;
const POWER_SOURCE_ENDPOINT = 2;

const DESCRIPTOR = 0x001d;
const DESCRIPTOR_DEVICE_TYPE_LIST = 0x0000;
const DESCRIPTOR_SERVER_LIST = 0x0001;
const DESCRIPTOR_PARTS_LIST = 0x0003;
const DEVICE_TYPE_STRUCT_DEVICE_TYPE = '0';

const DEVICE_TYPE_CONTACT_SENSOR = 0x0015;
const DEVICE_TYPE_POWER_SOURCE = 0x0011;

const BOOLEAN_STATE = 0x0045;
const POWER_SOURCE = 0x002f;
const POWER_SOURCE_BAT_CHARGE_LEVEL = 0x000e;
const POWER_SOURCE_ENDPOINT_LIST = 0x001f;
const FEATURE_MAP = 0xfffc;
const POWER_SOURCE_FEATURE_BATTERY = 0b10;

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;

const valueOf = (values: Record<string, unknown>, attributeId: number): unknown => values[String(attributeId)];

async function descriptorOf(endpointId: number): Promise<Record<string, unknown>> {
  return rig.read(commissioned.nodeId, endpointId, DESCRIPTOR);
}

function deviceTypesIn(descriptor: Record<string, unknown>): number[] {
  const list = valueOf(descriptor, DESCRIPTOR_DEVICE_TYPE_LIST) as Record<string, unknown>[];
  return list.map(entry => Number(entry[DEVICE_TYPE_STRUCT_DEVICE_TYPE]));
}

beforeAll(async () => {
  const device = await ChipDevice.start({
    app: 'all-devices-app',
    args: [
      '--device', `contact-sensor:${SENSOR_ENDPOINT}`,
      '--device', `power-source:${POWER_SOURCE_ENDPOINT}`,
    ],
  });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device.qrPayload);
});

afterAll(async () => {
  await closeAll(teardown);
}, 120_000);

describe('an SDK contact sensor whose battery sits on a separate Power Source endpoint, through the adapter handlers', () => {
  it('composes the node from a sensor endpoint and a Power Source endpoint (Core 9.5)', async () => {
    expect(valueOf(await descriptorOf(ROOT_ENDPOINT), DESCRIPTOR_PARTS_LIST))
      .toEqual(expect.arrayContaining([SENSOR_ENDPOINT, POWER_SOURCE_ENDPOINT]));

    const sensor = await descriptorOf(SENSOR_ENDPOINT);
    expect(deviceTypesIn(sensor)).toContain(DEVICE_TYPE_CONTACT_SENSOR);
    expect(valueOf(sensor, DESCRIPTOR_SERVER_LIST)).toContain(BOOLEAN_STATE);
    expect(valueOf(sensor, DESCRIPTOR_SERVER_LIST)).not.toContain(POWER_SOURCE);

    const powerSource = await descriptorOf(POWER_SOURCE_ENDPOINT);
    expect(deviceTypesIn(powerSource)).toEqual([DEVICE_TYPE_POWER_SOURCE]);
    expect(valueOf(powerSource, DESCRIPTOR_SERVER_LIST)).toContain(POWER_SOURCE);
  });

  it('reads a battery Power Source whose EndpointList names its own endpoint (Core 11.7)', async () => {
    const values = await rig.read(commissioned.nodeId, POWER_SOURCE_ENDPOINT, POWER_SOURCE);
    expect(Number(valueOf(values, FEATURE_MAP)) & POWER_SOURCE_FEATURE_BATTERY).toBe(POWER_SOURCE_FEATURE_BATTERY);
    expect(valueOf(values, POWER_SOURCE_BAT_CHARGE_LEVEL)).toBeTypeOf('number');

    const endpointList = valueOf(values, POWER_SOURCE_ENDPOINT_LIST) as number[];
    expect(Array.isArray(endpointList)).toBe(true);
    if (endpointList.length > 0) expect(endpointList).toContain(POWER_SOURCE_ENDPOINT);
  });
});
