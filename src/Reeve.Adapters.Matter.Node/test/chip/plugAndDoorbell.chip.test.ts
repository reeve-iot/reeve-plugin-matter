import { QrPairingCodeCodec } from '@matter/main/types';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, parseExact } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';

const ROOT_ENDPOINT = 0;
const PLUG_ENDPOINT = 1;
const DOORBELL_ENDPOINT = 2;

const DESCRIPTOR = 0x001d;
const DESCRIPTOR_DEVICE_TYPE_LIST = 0x0000;
const DESCRIPTOR_PARTS_LIST = 0x0003;
const DEVICE_TYPE_STRUCT_DEVICE_TYPE = '0';

const BASIC_INFORMATION = 0x0028;
const BASIC_VENDOR_ID = 0x0002;
const BASIC_PRODUCT_ID = 0x0004;

const DEVICE_TYPE_ON_OFF_PLUG_IN_UNIT = 0x010a;
const DEVICE_TYPE_DOORBELL = 0x0148;

const ON_OFF = 0x0006;
const ON_OFF_ATTRIBUTE = 0x0000;
const OFF_COMMAND = 0x00;
const ON_COMMAND = 0x01;
const TOGGLE_COMMAND = 0x02;

const SWITCH = 0x003b;
const SWITCH_INITIAL_PRESS = 0x01;
const INITIAL_PRESS_NEW_POSITION = '0';

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let commissioned: Commissioned;

const valueOf = (values: Record<string, unknown>, attributeId: number): unknown => values[String(attributeId)];

async function onOff(): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, [ON_OFF_ATTRIBUTE]), ON_OFF_ATTRIBUTE);
}

async function deviceTypesOn(endpointId: number): Promise<number[]> {
  const values = await rig.read(commissioned.nodeId, endpointId, DESCRIPTOR, [DESCRIPTOR_DEVICE_TYPE_LIST]);
  const list = valueOf(values, DESCRIPTOR_DEVICE_TYPE_LIST) as Record<string, unknown>[];
  return list.map(entry => Number(entry[DEVICE_TYPE_STRUCT_DEVICE_TYPE]));
}

beforeAll(async () => {
  device = await ChipDevice.start({
    app: 'all-devices-app',
    args: ['--device', `on-off-plug-in-unit:${PLUG_ENDPOINT}`, '--device', `doorbell:${DOORBELL_ENDPOINT}`],
    pipe: true,
  });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device.qrPayload);
});

afterAll(async () => {
  await closeAll(teardown);
}, 120_000);

describe('an SDK on/off plug-in unit with a doorbell, through the adapter handlers', () => {
  it('reports the vendor and product from the onboarding payload of the device, as Basic Information states them (Core 5.1, 11.1)', async () => {
    const [onboarding] = QrPairingCodeCodec.decode(device.qrPayload);
    expect(onboarding?.vendorId).toBeTypeOf('number');
    expect(onboarding?.productId).toBeTypeOf('number');
    expect(commissioned.vendorId).toBe(onboarding!.vendorId);
    expect(commissioned.productId).toBe(onboarding!.productId);
    const basic = await rig.read(commissioned.nodeId, ROOT_ENDPOINT, BASIC_INFORMATION, [
      BASIC_VENDOR_ID,
      BASIC_PRODUCT_ID,
    ]);
    expect(valueOf(basic, BASIC_VENDOR_ID)).toBe(onboarding!.vendorId);
    expect(valueOf(basic, BASIC_PRODUCT_ID)).toBe(onboarding!.productId);
  });

  it('reports a device type the device lists on one of its application endpoints (Core 9.5)', async () => {
    const listed = [...(await deviceTypesOn(PLUG_ENDPOINT)), ...(await deviceTypesOn(DOORBELL_ENDPOINT))];
    expect(listed).toContain(commissioned.deviceTypeId);
  });

  it('reads the composition: both endpoints in the root parts list, each with its device type (Core 9.5)', async () => {
    const parts = valueOf(
      await rig.read(commissioned.nodeId, ROOT_ENDPOINT, DESCRIPTOR, [DESCRIPTOR_PARTS_LIST]),
      DESCRIPTOR_PARTS_LIST,
    ) as unknown[];
    expect(parts.map(Number)).toEqual(expect.arrayContaining([PLUG_ENDPOINT, DOORBELL_ENDPOINT]));
    expect(await deviceTypesOn(PLUG_ENDPOINT)).toContain(DEVICE_TYPE_ON_OFF_PLUG_IN_UNIT);
    expect(await deviceTypesOn(DOORBELL_ENDPOINT)).toContain(DEVICE_TYPE_DOORBELL);
  });

  it('switches the plug with On, Off and Toggle, each read back (Application Cluster 1.5)', async () => {
    const steps: [number, boolean][] = [
      [ON_COMMAND, true],
      [OFF_COMMAND, false],
      [TOGGLE_COMMAND, true],
      [TOGGLE_COMMAND, false],
    ];
    for (const [commandId, expected] of steps) {
      const response = await rig.invoke(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, commandId);
      expect(response.success, response.errorMessage).toBe(true);
      expect(await onOff()).toBe(expected);
    }
  });

  it('reports every OnOff change over one wildcard subscription, from a command and from the device itself', async () => {
    const isOnOffReport = (value: string) => (f: { dataKind: string; payload: Readonly<Record<string, unknown>> }) =>
      f.dataKind === 'matterClusterSubscribeEvent'
      && f.payload['endpointId'] === PLUG_ENDPOINT
      && f.payload['clusterId'] === ON_OFF
      && f.payload['attributeId'] === ON_OFF_ATTRIBUTE
      && f.payload['valueJson'] === value;

    expect((await rig.invoke(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, OFF_COMMAND)).success).toBe(true);
    expect(await onOff()).toBe(false);
    const ack = await rig.subscribeAll(commissioned.nodeId);
    expect(ack.success, ack.errorMessage).toBe(true);

    const beforeCommand = rig.frames.length;
    expect((await rig.invoke(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, ON_COMMAND)).success).toBe(true);
    await rig.waitForFrame(isOnOffReport('true'), 'the report of the commanded OnOff change', beforeCommand);

    const beforeLocal = rig.frames.length;
    await device.pipe({ Name: 'SetOnOff', EndpointId: PLUG_ENDPOINT, OnOff: false });
    await rig.waitForFrame(isOnOffReport('false'), 'the report of the OnOff change made on the device', beforeLocal);
    expect(await onOff()).toBe(false);
  });

  it('forwards a doorbell press as an InitialPress event carrying the new position (Application Cluster 1.13)', async () => {
    const before = rig.frames.length;
    await device.pipe({ Name: 'ShortPress', EndpointId: DOORBELL_ENDPOINT });
    const press = await rig.waitForFrame(
      f =>
        f.dataKind === 'matterClusterEvent'
        && f.payload['endpointId'] === DOORBELL_ENDPOINT
        && f.payload['clusterId'] === SWITCH
        && Number(f.payload['eventId']) === SWITCH_INITIAL_PRESS,
      'the InitialPress event of the doorbell press',
      before,
    );
    const fields = parseExact(String(press.payload['payloadJson'])) as Record<string, unknown>;
    expect(fields[INITIAL_PRESS_NEW_POSITION]).toBe(1);
  });

  it('decommissions the device: the device removes the fabric and the controller drops the peer (Core 11.18)', async () => {
    const removed = await rig.decommission(commissioned.nodeId);
    expect(removed.success, removed.errorMessage).toBe(true);
    expect((parseExact(removed.payloadJson!) as { confirmed: boolean }).confirmed).toBe(true);
    await device.waitForLog(/RemoveFabric successful/, 'the device to remove the fabric', 30_000);
    await expect(rig.read(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, [ON_OFF_ATTRIBUTE])).rejects.toThrow(
      /is not a commissioned peer of this controller/,
    );
  });
});
