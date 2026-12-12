import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, parseExact, type Commissioned } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import { ChipTool, ChipToolFailure } from './ChipTool.js';
import { valueOf } from './nodeModel.js';

const PLUG_ENDPOINT = 1;
const ROOT_ENDPOINT = 0;
const ON_OFF = 0x0006;
const ON_OFF_ATTRIBUTE = 0x0000;
const ADMINISTRATOR_COMMISSIONING = 0x003c;
const WINDOW_STATUS = 0x0000;
const ADMIN_FABRIC_INDEX = 0x0001;
const ADMIN_VENDOR_ID = 0x0002;
const WINDOW_NOT_OPEN = 0;
const ENHANCED_WINDOW_OPEN = 1;
const OPERATIONAL_CREDENTIALS = 0x003e;
const FABRICS = 0x0001;
const SUPPORTED_FABRICS = 0x0002;
const COMMISSIONED_FABRICS = 0x0003;
const CURRENT_FABRIC_INDEX = 0x0005;
const REMOVE_FABRIC = 0x0a;
const FABRIC_INDEX_FIELD = '0';
const NOC_STATUS_CODE = '0';
const NOC_FABRIC_INDEX = '1';
const NOC_STATUS_OK = 0;
const FABRIC_DESCRIPTOR_VENDOR_ID = '2';
const FABRIC_DESCRIPTOR_FABRIC_INDEX = '254';
const FABRIC_DESCRIPTOR_NODE_ID = '4';
const FABRIC_DESCRIPTOR_FIELDS = ['1', '2', '3', '4', '5', FABRIC_DESCRIPTOR_FABRIC_INDEX];
const SECOND_ADMIN_NODE_ID = 4321;
const WINDOW_SECONDS = 300;
const ADMIN_TIMEOUT_MS = 150_000;
const REFUSED_COMMAND_TIMEOUT_MS = 90_000;
const SCENARIO_TIMEOUT_MS = 420_000;

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let chipTool: ChipTool;
let commissioned: Commissioned;
let adapterFabricIndex: number;

type Frame = { dataKind: string; payload: Readonly<Record<string, unknown>> };

const report = (clusterId: number, attributeId: number, value: number | boolean) => (frame: Frame): boolean =>
  frame.dataKind === 'matterClusterSubscribeEvent'
  && frame.payload['endpointId'] === (clusterId === ON_OFF ? PLUG_ENDPOINT : ROOT_ENDPOINT)
  && frame.payload['clusterId'] === clusterId
  && frame.payload['attributeId'] === attributeId
  && frame.payload['valueJson'] === String(value);

async function rootRead(clusterId: number, attributeIds: readonly number[]): Promise<Record<string, unknown>> {
  return rig.read(commissioned.nodeId, ROOT_ENDPOINT, clusterId, attributeIds);
}

async function windowStatus(): Promise<number> {
  return valueOf(await rootRead(ADMINISTRATOR_COMMISSIONING, [WINDOW_STATUS]), WINDOW_STATUS) as number;
}

async function commissionedFabrics(): Promise<number> {
  return valueOf(await rootRead(OPERATIONAL_CREDENTIALS, [COMMISSIONED_FABRICS]), COMMISSIONED_FABRICS) as number;
}

async function fabricDescriptors(): Promise<Record<string, unknown>[]> {
  return valueOf(await rootRead(OPERATIONAL_CREDENTIALS, [FABRICS]), FABRICS) as Record<string, unknown>[];
}

async function onOff(): Promise<boolean> {
  return valueOf(await rig.read(commissioned.nodeId, PLUG_ENDPOINT, ON_OFF, [ON_OFF_ATTRIBUTE]), ON_OFF_ATTRIBUTE) as boolean;
}

function chipToolValue(output: string, name: string, suffix = ''): number {
  const match = new RegExp(`${name}: (\\d+)${suffix}`).exec(output);
  if (match === null) throw new Error(`chip-tool printed no ${name}. Output tail:\n${output.slice(-2_000)}`);
  return Number(match[1]);
}

beforeAll(async () => {
  device = await ChipDevice.start({
    app: 'all-devices-app',
    args: ['--device', `on-off-plug-in-unit:${PLUG_ENDPOINT}`],
    pipe: true,
  });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  chipTool = await ChipTool.start();
  teardown.push({ what: `the chip-tool container ${chipTool.container}`, close: () => chipTool.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device);
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
  adapterFabricIndex = valueOf(await rootRead(OPERATIONAL_CREDENTIALS, [CURRENT_FABRIC_INDEX]), CURRENT_FABRIC_INDEX) as number;
});

afterAll(async () => {
  await closeAll(teardown);
}, 120_000);

async function openWindowAndPairSecondAdministrator(): Promise<void> {
  expect(await windowStatus()).toBe(WINDOW_NOT_OPEN);

  const mark = rig.frames.length;
  const opened = await rig.openCommissioningWindow(commissioned.nodeId, WINDOW_SECONDS);
  expect(opened.success, opened.errorMessage).toBe(true);
  await rig.waitForFrame(
    report(ADMINISTRATOR_COMMISSIONING, WINDOW_STATUS, ENHANCED_WINDOW_OPEN),
    'the report of the commissioning window opening',
    mark,
  );
  const admin = await rootRead(ADMINISTRATOR_COMMISSIONING, [WINDOW_STATUS, ADMIN_FABRIC_INDEX, ADMIN_VENDOR_ID]);
  expect(valueOf(admin, WINDOW_STATUS)).toBe(ENHANCED_WINDOW_OPEN);
  expect(valueOf(admin, ADMIN_FABRIC_INDEX)).toBe(adapterFabricIndex);
  const own = (await fabricDescriptors()).find(entry => entry[FABRIC_DESCRIPTOR_FABRIC_INDEX] === adapterFabricIndex);
  expect(valueOf(admin, ADMIN_VENDOR_ID)).toBe(own![FABRIC_DESCRIPTOR_VENDOR_ID]);

  const { manualCode } = JSON.parse(opened.payloadJson!) as { manualCode: string };
  const closed = rig.frames.length;
  await chipTool.pairCode(SECOND_ADMIN_NODE_ID, manualCode);

  await rig.waitForFrame(
    report(ADMINISTRATOR_COMMISSIONING, WINDOW_STATUS, WINDOW_NOT_OPEN),
    'the report of the commissioning window closing after the commissioning',
    closed,
  );
  const after = await rootRead(ADMINISTRATOR_COMMISSIONING, [WINDOW_STATUS, ADMIN_FABRIC_INDEX, ADMIN_VENDOR_ID]);
  expect(valueOf(after, WINDOW_STATUS)).toBe(WINDOW_NOT_OPEN);
  expect(valueOf(after, ADMIN_FABRIC_INDEX)).toBeNull();
  expect(valueOf(after, ADMIN_VENDOR_ID)).toBeNull();
}

async function expectToggleFromSecondAdministratorReported(): Promise<void> {
  const before = await onOff();
  const mark = rig.frames.length;
  await chipTool.run(['onoff', 'toggle', String(SECOND_ADMIN_NODE_ID), String(PLUG_ENDPOINT)]);
  await rig.waitForFrame(report(ON_OFF, ON_OFF_ATTRIBUTE, !before), `the report of OnOff ${!before}`, mark, ADMIN_TIMEOUT_MS);
  expect(await onOff()).toBe(!before);
}

async function expectBothFabricsListedInFull(): Promise<number> {
  const counters = await rootRead(OPERATIONAL_CREDENTIALS, [SUPPORTED_FABRICS, COMMISSIONED_FABRICS]);
  expect(valueOf(counters, COMMISSIONED_FABRICS)).toBe(2);
  expect(valueOf(counters, SUPPORTED_FABRICS) as number).toBeGreaterThanOrEqual(2);

  const secondFabricIndex = chipToolValue(
    await chipTool.run(['operationalcredentials', 'read', 'current-fabric-index', String(SECOND_ADMIN_NODE_ID), String(ROOT_ENDPOINT)]),
    'CurrentFabricIndex',
  );
  expect(secondFabricIndex).not.toBe(adapterFabricIndex);

  const descriptors = await fabricDescriptors();
  expect(descriptors.map(entry => entry[FABRIC_DESCRIPTOR_FABRIC_INDEX]).sort()).toEqual([adapterFabricIndex, secondFabricIndex].sort());
  const other = descriptors.find(entry => entry[FABRIC_DESCRIPTOR_FABRIC_INDEX] === secondFabricIndex)!;
  expect(Object.keys(other)).toEqual(expect.arrayContaining(FABRIC_DESCRIPTOR_FIELDS));
  expect(BigInt(other[FABRIC_DESCRIPTOR_NODE_ID] as bigint | number)).toBe(BigInt(SECOND_ADMIN_NODE_ID));
  const own = descriptors.find(entry => entry[FABRIC_DESCRIPTOR_FABRIC_INDEX] === adapterFabricIndex)!;
  expect(BigInt(own[FABRIC_DESCRIPTOR_NODE_ID] as bigint | number)).toBe(commissioned.nodeId);

  const filtered = await chipTool.run(['operationalcredentials', 'read', 'fabrics', String(SECOND_ADMIN_NODE_ID), String(ROOT_ENDPOINT)]);
  expect(chipToolValue(filtered, 'Fabrics', ' entries')).toBe(1);
  return secondFabricIndex;
}

async function removeSecondAdministratorFabric(secondFabricIndex: number): Promise<void> {
  const removed = await rig.invoke(commissioned.nodeId, ROOT_ENDPOINT, OPERATIONAL_CREDENTIALS, REMOVE_FABRIC, {
    [FABRIC_INDEX_FIELD]: secondFabricIndex,
  });
  expect(removed.success, removed.errorMessage).toBe(true);
  const { responseJson } = parseExact(removed.payloadJson!) as { responseJson: string };
  const response = parseExact(responseJson) as Record<string, unknown>;
  expect(response[NOC_STATUS_CODE]).toBe(NOC_STATUS_OK);
  expect(response[NOC_FABRIC_INDEX]).toBe(secondFabricIndex);

  expect(await commissionedFabrics()).toBe(1);
  expect((await fabricDescriptors()).map(entry => entry[FABRIC_DESCRIPTOR_FABRIC_INDEX])).toEqual([adapterFabricIndex]);

  const refused = await chipTool
    .run(['onoff', 'toggle', String(SECOND_ADMIN_NODE_ID), String(PLUG_ENDPOINT), '--timeout', '20'], REFUSED_COMMAND_TIMEOUT_MS)
    .then(() => undefined, (error: unknown) => error);
  expect(refused).toBeInstanceOf(ChipToolFailure);
  expect((refused as ChipToolFailure).output).toContain('No shared trusted root');

  const before = await onOff();
  const mark = rig.frames.length;
  await device.pipe({ Name: 'SetOnOff', EndpointId: PLUG_ENDPOINT, OnOff: !before });
  await rig.waitForFrame(report(ON_OFF, ON_OFF_ATTRIBUTE, !before), `the report of OnOff ${!before}`, mark);
  expect(await onOff()).toBe(!before);
}

describe('a second administrator commissioned through the adapter\'s enhanced commissioning window', () => {
  it('walks the second administrator from commissioning to removal, each step relying on the one before', async () => {
    await openWindowAndPairSecondAdministrator();
    await expectToggleFromSecondAdministratorReported();
    const secondFabricIndex = await expectBothFabricsListedInFull();
    await removeSecondAdministratorFabric(secondFabricIndex);
  }, SCENARIO_TIMEOUT_MS);
});
