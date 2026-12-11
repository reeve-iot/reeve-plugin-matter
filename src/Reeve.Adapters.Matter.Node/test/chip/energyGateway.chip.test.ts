import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, parseExact } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  REPORT,
  ROOT_ENDPOINT,
  type NodeActivity,
  deviceTypesIn,
  eventFields,
  isEvent,
  required,
  scalarAttributesOf,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const GATEWAY_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const ENERGY_GATEWAY_ENTRY = 'energy-gateway';

const GENERAL_DIAGNOSTICS = 0x0033;
const TEST_EVENT_TRIGGER = 0x00;
const ENABLE_KEY = '00112233445566778899aabbccddeeff';

const IDENTIFY = 0x0003;
const COMMODITY_PRICE = 0x0095;
const ELECTRICAL_GRID_CONDITIONS = 0x00a0;
const COMMODITY_TARIFF = 0x0700;
const METER_IDENTIFICATION = 0x0b06;
const COMMODITY_METERING = 0x0b07;

const SDK_UNREADABLE_CLUSTERS = new Map<number, readonly number[]>([[GATEWAY_ENDPOINT, [IDENTIFY]]]);

const TRIGGER_PRICE_UPDATE = 0x0095_0000_0000_0000n;
const TRIGGER_GRID_CONDITIONS_UPDATE = 0x00a0_0000_0000_0000n;
const TRIGGER_TARIFF_UPDATE = 0x0700_0000_0000_0000n;
const TRIGGER_TARIFF_CLEAR = 0x0700_0000_0000_0001n;
const TRIGGER_METER_IDENTIFICATION_UPDATE = 0x0b06_0000_0000_0000n;
const TRIGGER_METER_IDENTIFICATION_CLEAR = 0x0b06_0000_0000_0001n;
const TRIGGER_METERING_UPDATE = 0x0b07_0000_0000_0000n;
const TRIGGER_METERING_CLEAR = 0x0b07_0000_0000_0001n;

const CURRENT_PRICE = 0x0002;
const PRICE_CHANGE = 0x00;
const GET_DETAILED_PRICE_REQUEST = 0x00;
const DETAILS_COMPONENTS = 1 << 1;
const LOCAL_GENERATION_AVAILABLE = 0x0000;
const CURRENT_CONDITIONS = 0x0001;
const CURRENT_CONDITIONS_CHANGED = 0x00;
const TARIFF_INFO = 0x0000;
const METER_SERIAL_NUMBER = 0x0002;
const METERED_QUANTITY = 0x0000;

const PRICE_CHANGE_CURRENT_PRICE = '0';
const CONDITIONS_CHANGED_CURRENT = '0';
const DETAILED_PRICE = '0';
const PRICE_PERIOD_START = '0';
const PRICE_AMOUNT = '2';
const PRICE_COMPONENTS = '5';

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

type Fields = Record<string, unknown>;

async function read(clusterId: number, attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, GATEWAY_ENDPOINT, clusterId, [attributeId]), attributeId);
}

const reportOf = (clusterId: number, attributeId: number, accept: (value: unknown) => boolean) =>
  (frame: { dataKind: string; payload: Readonly<Fields> }): boolean =>
    frame.dataKind === REPORT
    && frame.payload['endpointId'] === GATEWAY_ENDPOINT
    && frame.payload['clusterId'] === clusterId
    && frame.payload['attributeId'] === attributeId
    && accept(parseExact(frame.payload['valueJson'] as string));

async function trigger(eventTrigger: bigint): Promise<number> {
  const mark = rig.frames.length;
  const result = await rig.invoke(
    commissioned.nodeId, ROOT_ENDPOINT, GENERAL_DIAGNOSTICS, TEST_EVENT_TRIGGER, { '0': ENABLE_KEY, '1': eventTrigger },
  );
  expect(result.success, result.errorMessage).toBe(true);
  return mark;
}

async function expectFilledThenCleared(
  fill: bigint, clear: bigint, clusterId: number, attributeId: number, what: string,
): Promise<void> {
  let mark = await trigger(fill);
  await rig.waitForFrame(reportOf(clusterId, attributeId, value => value !== null), `${what} filled in`, mark);
  mark = await trigger(clear);
  await rig.waitForFrame(reportOf(clusterId, attributeId, value => value === null), `${what} cleared`, mark);
}

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'chip-energy-gateway-app', args: ['--enable-key', ENABLE_KEY] });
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
  capture?.writeIfRequested('chip-energy-gateway-app', [ROOT_NODE_ENTRY, ENERGY_GATEWAY_ENTRY]);
}, 120_000);

describe('the SDK energy gateway app, through the adapter handlers', () => {
  it('is an Electrical Energy Tariff with its price, grid, tariff and metering clusters (Device Library, Electrical Energy Tariff)', async () => {
    const gateway = await capture.descriptorOf(GATEWAY_ENDPOINT);
    expect(deviceTypesIn(gateway)).toContain(specDeviceType('ElectricalEnergyTariff').id);
    expect(serversIn(gateway)).toEqual(expect.arrayContaining([
      ...required('ElectricalEnergyTariff', 'serverCluster', activity),
      COMMODITY_PRICE, ELECTRICAL_GRID_CONDITIONS, COMMODITY_TARIFF, METER_IDENTIFICATION, COMMODITY_METERING,
    ]));
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(ENERGY_GATEWAY_ENTRY, await capture.tree(GATEWAY_ENDPOINT));
  });

  it('answers a read of every attribute its clusters list, but for the SDK deviations (Core: Global Elements, AttributeList)', async () => {
    const expected = await scalarAttributesOf(rig, commissioned.nodeId, SDK_UNREADABLE_CLUSTERS);
    const unreadable = await unreadableAttributes(rig, commissioned.nodeId, await capture.tree(ROOT_ENDPOINT));
    expect(unreadable.sort(), 'the attributes the SDK example lists but fails to read; drop what the SDK fixes')
      .toEqual(expected.sort());
  });

  it('reports a new current price with a PriceChange event carrying it, and details it on request (Commodity Price: CurrentPrice, PriceChange, GetDetailedPriceRequest)', async () => {
    const mark = await trigger(TRIGGER_PRICE_UPDATE);
    const reported = await rig.waitForFrame(reportOf(COMMODITY_PRICE, CURRENT_PRICE, value => value !== null), 'a CurrentPrice', mark);
    const price = parseExact(reported.payload['valueJson'] as string) as Fields;
    const change = eventFields(
      await rig.waitForFrame(isEvent(GATEWAY_ENDPOINT, COMMODITY_PRICE, PRICE_CHANGE), 'a PriceChange event', mark),
    );
    expect(change[PRICE_CHANGE_CURRENT_PRICE]).toEqual(price);

    const result = await rig.invoke(
      commissioned.nodeId, GATEWAY_ENDPOINT, COMMODITY_PRICE, GET_DETAILED_PRICE_REQUEST, { '0': DETAILS_COMPONENTS },
    );
    expect(result.success, result.errorMessage).toBe(true);
    const { responseJson } = parseExact(result.payloadJson!) as { responseJson: string };
    const detailed = (parseExact(responseJson) as Fields)[DETAILED_PRICE] as Fields;
    expect(detailed[PRICE_PERIOD_START]).toBe(price[PRICE_PERIOD_START]);
    expect(detailed[PRICE_AMOUNT]).toBe(price[PRICE_AMOUNT]);
    expect(detailed[PRICE_COMPONENTS]).toEqual(expect.any(Array));
  });

  it('reports new grid conditions with a CurrentConditionsChanged event carrying them (Electrical Grid Conditions: CurrentConditions)', async () => {
    const mark = await trigger(TRIGGER_GRID_CONDITIONS_UPDATE);
    const reported = await rig.waitForFrame(
      reportOf(ELECTRICAL_GRID_CONDITIONS, CURRENT_CONDITIONS, value => value !== null), 'CurrentConditions', mark,
    );
    const change = eventFields(await rig.waitForFrame(
      isEvent(GATEWAY_ENDPOINT, ELECTRICAL_GRID_CONDITIONS, CURRENT_CONDITIONS_CHANGED), 'a CurrentConditionsChanged event', mark,
    ));
    expect(change[CONDITIONS_CHANGED_CURRENT]).toEqual(parseExact(reported.payload['valueJson'] as string));
  });

  it('fails a write of whether local generation is available, an SDK deviation from its writable attribute (Electrical Grid Conditions: LocalGenerationAvailable)', async () => {
    const result = await rig.write(commissioned.nodeId, GATEWAY_ENDPOINT, ELECTRICAL_GRID_CONDITIONS, LOCAL_GENERATION_AVAILABLE, false);
    expect(result.success, 'the SDK now accepts the write; assert the new value instead').toBe(false);
    expect(result.errorMessage).toMatch(/FAILURE/);
    expect(await read(ELECTRICAL_GRID_CONDITIONS, LOCAL_GENERATION_AVAILABLE)).not.toBe(false);
  });

  it('fills in and clears its tariff, meter identification and metered quantities (Commodity Tariff, Meter Identification, Commodity Metering)', async () => {
    await expectFilledThenCleared(TRIGGER_TARIFF_UPDATE, TRIGGER_TARIFF_CLEAR, COMMODITY_TARIFF, TARIFF_INFO, 'TariffInfo');
    await expectFilledThenCleared(
      TRIGGER_METER_IDENTIFICATION_UPDATE, TRIGGER_METER_IDENTIFICATION_CLEAR, METER_IDENTIFICATION, METER_SERIAL_NUMBER,
      'MeterSerialNumber',
    );
    await expectFilledThenCleared(
      TRIGGER_METERING_UPDATE, TRIGGER_METERING_CLEAR, COMMODITY_METERING, METERED_QUANTITY, 'MeteredQuantity',
    );
  });
});
