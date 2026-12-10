import { writeFileSync } from 'node:fs';

import { Matter } from '@matter/model';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, type EmittedFrame } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';

const CAPTURE_ENV = 'MATTER_CHIP_CAPTURE';

const ROOT_ENDPOINT = 0;
const DESCRIPTOR = 0x001d;
const DESCRIPTOR_DEVICE_TYPE_LIST = 0x0000;
const DESCRIPTOR_SERVER_LIST = 0x0001;
const DESCRIPTOR_PARTS_LIST = 0x0003;
const DEVICE_TYPE_STRUCT_DEVICE_TYPE = '0';

const IDENTIFY = 0x0003;
const POWER_SOURCE_DEVICE_TYPE = 0x0011;
const IDENTIFY_TIME = 0x0000;
const IDENTIFY_COMMAND = 0x00;
const IDENTIFY_SECONDS = 5;

const ON_OFF = 0x0006;
const ON_OFF_ATTRIBUTE = 0x0000;
const OFF_COMMAND = 0x00;
const ON_COMMAND = 0x01;

const LEVEL_CONTROL = 0x0008;
const CURRENT_LEVEL = 0x0000;
const MOVE_TO_LEVEL_WITH_ON_OFF = 0x04;

const COLOR_CONTROL = 0x0300;
const CURRENT_X = 0x0003;
const CURRENT_Y = 0x0004;
const COLOR_TEMPERATURE_MIREDS = 0x0007;
const MOVE_TO_COLOR = 0x07;
const MOVE_TO_COLOR_TEMPERATURE = 0x0a;

const BOOLEAN_STATE = 0x0045;
const STATE_VALUE = 0x0000;

const OCCUPANCY_SENSING = 0x0406;
const OCCUPANCY = 0x0000;

const MODE_SELECT = 0x0050;
const SUPPORTED_MODES = 0x0002;
const CURRENT_MODE = 0x0003;
const CHANGE_TO_MODE = 0x00;
const MODE_OPTION_STRUCT_MODE = '1';

const WINDOW_COVERING = 0x0102;
const TARGET_POSITION_LIFT_PERCENT_100THS = 0x000b;
const GO_TO_LIFT_PERCENTAGE = 0x05;

const THERMOSTAT = 0x0201;
const OCCUPIED_HEATING_SETPOINT = 0x0012;
const SETPOINT_RAISE_LOWER = 0x00;
const SETPOINT_RAISE_LOWER_MODE_HEAT = 0;
const SETPOINT_STEP_TENTHS = 10;
const SETPOINT_STEP_HUNDREDTHS = 100;

const FAN_CONTROL = 0x0202;
const FAN_MODE = 0x0000;
const FAN_MODE_HIGH = 3;

const VALVE = 0x0081;
const VALVE_CURRENT_STATE = 0x0004;
const VALVE_OPEN = 0x00;
const VALVE_STATE_OPEN = 1;

const CHIME = 0x0556;
const PLAY_CHIME_SOUND = 0x00;
const CHIME_STARTED_PLAYING = 0x00;

const SWITCH = 0x003b;
const SWITCH_INITIAL_PRESS = 0x01;
const INITIAL_PRESS_NEW_POSITION = '0';

const GENERAL_DIAGNOSTICS = 0x0033;
const NETWORK_INTERFACES = 0x0000;

const BRIDGED_DEVICE_BASIC_INFORMATION = 0x0039;
const BRIDGED_REACHABLE = 0x0011;

const REPORT = 'matterClusterSubscribeEvent';
const EVENT = 'matterClusterEvent';

type Action = (endpointId: number) => Promise<void>;

interface SdkDeviation {
  readonly missingClusters?: readonly number[];
  readonly missingDeviceTypes?: readonly number[];
}

interface DeviceTypeCase {
  readonly app: string;
  readonly spec?: string;
  readonly actions?: readonly Action[];
  readonly sdkDeviation?: SdkDeviation;
}

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let commissioned: Commissioned;
interface Capture {
  readonly reads: Record<string, Record<string, unknown>>;
  readonly reports: Record<string, string>;
}

const captures: Record<string, Capture> = {};

const valueOf = (values: Record<string, unknown>, attributeId: number): unknown => values[String(attributeId)];

async function read(endpointId: number, clusterId: number, attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, endpointId, clusterId, [attributeId]), attributeId);
}

async function invoke(
  endpointId: number,
  clusterId: number,
  commandId: number,
  fields: Readonly<Record<string, unknown>> = {},
): Promise<void> {
  const result = await rig.invoke(commissioned.nodeId, endpointId, clusterId, commandId, fields);
  expect(result.success, result.errorMessage).toBe(true);
}

const isReport = (endpointId: number, clusterId: number, attributeId: number, valueJson: string) =>
  (frame: EmittedFrame): boolean =>
    frame.dataKind === REPORT
    && frame.payload['endpointId'] === endpointId
    && frame.payload['clusterId'] === clusterId
    && frame.payload['attributeId'] === attributeId
    && frame.payload['valueJson'] === valueJson;

const isEvent = (endpointId: number, clusterId: number, eventId: number) =>
  (frame: EmittedFrame): boolean =>
    frame.dataKind === EVENT
    && frame.payload['endpointId'] === endpointId
    && frame.payload['clusterId'] === clusterId
    && frame.payload['eventId'] === eventId;

async function expectReport(
  change: () => Promise<void>,
  endpointId: number,
  clusterId: number,
  attributeId: number,
  value: unknown,
): Promise<void> {
  const mark = rig.frames.length;
  await change();
  await rig.waitForFrame(
    isReport(endpointId, clusterId, attributeId, JSON.stringify(value)),
    `a report of endpoint ${endpointId} cluster ${clusterId} attribute ${attributeId} = ${JSON.stringify(value)}`,
    mark,
  );
}

const turnsOnByCommand: Action = async endpointId => {
  await invoke(endpointId, ON_OFF, OFF_COMMAND);
  await expectReport(() => invoke(endpointId, ON_OFF, ON_COMMAND), endpointId, ON_OFF, ON_OFF_ATTRIBUTE, true);
};

const turnsOffFromTheDevice: Action = async endpointId => {
  await invoke(endpointId, ON_OFF, ON_COMMAND);
  await expectReport(
    () => device.pipe({ Name: 'SetOnOff', EndpointId: endpointId, OnOff: false }),
    endpointId, ON_OFF, ON_OFF_ATTRIBUTE, false,
  );
};

const movesToALevel: Action = async endpointId => {
  const target = (await read(endpointId, LEVEL_CONTROL, CURRENT_LEVEL)) === 100 ? 150 : 100;
  await expectReport(
    () => invoke(endpointId, LEVEL_CONTROL, MOVE_TO_LEVEL_WITH_ON_OFF, { 0: target, 1: 0, 2: 0, 3: 0 }),
    endpointId, LEVEL_CONTROL, CURRENT_LEVEL, target,
  );
};

const movesToAColorTemperature: Action = async endpointId => {
  await invoke(endpointId, ON_OFF, ON_COMMAND);
  const target = (await read(endpointId, COLOR_CONTROL, COLOR_TEMPERATURE_MIREDS)) === 300 ? 350 : 300;
  await expectReport(
    () => invoke(endpointId, COLOR_CONTROL, MOVE_TO_COLOR_TEMPERATURE, { 0: target, 1: 0, 2: 0, 3: 0 }),
    endpointId, COLOR_CONTROL, COLOR_TEMPERATURE_MIREDS, target,
  );
};

const movesToAnXyColor: Action = async endpointId => {
  await invoke(endpointId, ON_OFF, ON_COMMAND);
  const target = (await read(endpointId, COLOR_CONTROL, CURRENT_X)) === 20000 ? 24000 : 20000;
  const y = await read(endpointId, COLOR_CONTROL, CURRENT_Y);
  await expectReport(
    () => invoke(endpointId, COLOR_CONTROL, MOVE_TO_COLOR, { 0: target, 1: y, 2: 0, 3: 0, 4: 0 }),
    endpointId, COLOR_CONTROL, CURRENT_X, target,
  );
};

const changesItsStateOnTheDevice: Action = async endpointId => {
  const target = (await read(endpointId, BOOLEAN_STATE, STATE_VALUE)) !== true;
  await expectReport(
    () => device.pipe({ Name: 'SetBooleanState', EndpointId: endpointId, StateValue: target }),
    endpointId, BOOLEAN_STATE, STATE_VALUE, target,
  );
};

const changesOccupancyOnTheDevice: Action = async endpointId => {
  const target = (await read(endpointId, OCCUPANCY_SENSING, OCCUPANCY)) === 1 ? 0 : 1;
  await expectReport(
    () => device.pipe({ Name: 'SetOccupancy', EndpointId: endpointId, Occupancy: target }),
    endpointId, OCCUPANCY_SENSING, OCCUPANCY, target,
  );
};

async function otherMode(endpointId: number): Promise<number> {
  const current = await read(endpointId, MODE_SELECT, CURRENT_MODE);
  const modes = (await read(endpointId, MODE_SELECT, SUPPORTED_MODES)) as Record<string, unknown>[];
  const other = modes.map(option => Number(option[MODE_OPTION_STRUCT_MODE])).find(mode => mode !== current);
  expect(other, 'a mode other than the current one').toBeTypeOf('number');
  return other!;
}

const changesModeByCommand: Action = async endpointId => {
  const target = await otherMode(endpointId);
  await expectReport(
    () => invoke(endpointId, MODE_SELECT, CHANGE_TO_MODE, { 0: target }),
    endpointId, MODE_SELECT, CURRENT_MODE, target,
  );
};

const changesModeOnTheDevice: Action = async endpointId => {
  const target = await otherMode(endpointId);
  await expectReport(
    () => device.pipe({ Name: 'SetModeSelectCurrentMode', EndpointId: endpointId, NewMode: target }),
    endpointId, MODE_SELECT, CURRENT_MODE, target,
  );
};

const goesToALiftPercentage: Action = async endpointId => {
  await expectReport(
    () => invoke(endpointId, WINDOW_COVERING, GO_TO_LIFT_PERCENTAGE, { 0: 5000 }),
    endpointId, WINDOW_COVERING, TARGET_POSITION_LIFT_PERCENT_100THS, 5000,
  );
};

const raisesTheHeatingSetpoint: Action = async endpointId => {
  const before = Number(await read(endpointId, THERMOSTAT, OCCUPIED_HEATING_SETPOINT));
  await expectReport(
    () => invoke(endpointId, THERMOSTAT, SETPOINT_RAISE_LOWER, {
      0: SETPOINT_RAISE_LOWER_MODE_HEAT,
      1: SETPOINT_STEP_TENTHS,
    }),
    endpointId, THERMOSTAT, OCCUPIED_HEATING_SETPOINT, before + SETPOINT_STEP_HUNDREDTHS,
  );
};

const takesAFanModeWrite: Action = async endpointId => {
  await expectReport(
    async () => {
      const result = await rig.write(commissioned.nodeId, endpointId, FAN_CONTROL, FAN_MODE, FAN_MODE_HIGH);
      expect(result.success, result.errorMessage).toBe(true);
    },
    endpointId, FAN_CONTROL, FAN_MODE, FAN_MODE_HIGH,
  );
};

const opensTheValve: Action = async endpointId => {
  await expectReport(
    () => invoke(endpointId, VALVE, VALVE_OPEN),
    endpointId, VALVE, VALVE_CURRENT_STATE, VALVE_STATE_OPEN,
  );
};

const playsAChime: Action = async endpointId => {
  const mark = rig.frames.length;
  await invoke(endpointId, CHIME, PLAY_CHIME_SOUND);
  await rig.waitForFrame(isEvent(endpointId, CHIME, CHIME_STARTED_PLAYING), 'the ChimeStartedPlaying event', mark);
};

const reportsADoorbellPress: Action = async endpointId => {
  const mark = rig.frames.length;
  await device.pipe({ Name: 'ShortPress', EndpointId: endpointId });
  const event = await rig.waitForFrame(isEvent(endpointId, SWITCH, SWITCH_INITIAL_PRESS), 'the InitialPress event', mark);
  const fields = JSON.parse(event.payload['payloadJson'] as string) as Record<string, unknown>;
  expect(fields[INITIAL_PRESS_NEW_POSITION]).toBe(1);
};

const onOffLoad = [turnsOnByCommand, turnsOffFromTheDevice];
const dimmableLoad = [turnsOnByCommand, movesToALevel, turnsOffFromTheDevice];

const DEVICE_TYPES: readonly DeviceTypeCase[] = [
  { app: 'air-purifier', spec: 'AirPurifier', actions: [turnsOnByCommand, takesAFanModeWrite] },
  { app: 'air-quality-sensor', spec: 'AirQualitySensor' },
  { app: 'air-quality-sensor-full', spec: 'AirQualitySensor' },
  { app: 'ambient-context-sensor' },
  { app: 'chime', spec: 'Chime', actions: [playsAChime] },
  { app: 'closure', spec: 'Closure' },
  { app: 'closure-no-lt', spec: 'Closure' },
  { app: 'closure-no-ps-no-sp', spec: 'Closure' },
  { app: 'color-temperature-light', spec: 'ColorTemperatureLight', actions: [turnsOnByCommand, movesToALevel, movesToAColorTemperature] },
  { app: 'contact-sensor', spec: 'ContactSensor', actions: [changesItsStateOnTheDevice] },
  { app: 'cooktop', spec: 'Cooktop', sdkDeviation: { missingClusters: [ON_OFF] } },
  { app: 'device-energy-management', spec: 'DeviceEnergyManagement' },
  { app: 'dimmable-light', spec: 'DimmableLight', actions: dimmableLoad },
  { app: 'dimmable-plug-in-unit', spec: 'DimmablePlugInUnit', actions: dimmableLoad },
  { app: 'dishwasher', spec: 'Dishwasher' },
  { app: 'doorbell', spec: 'Doorbell', actions: [reportsADoorbellPress] },
  { app: 'electrical-sensor', spec: 'ElectricalSensor' },
  { app: 'extended-color-light', spec: 'ExtendedColorLight', actions: [turnsOnByCommand, movesToALevel, movesToAnXyColor] },
  { app: 'extractor-hood', spec: 'ExtractorHood', actions: [turnsOnByCommand, takesAFanModeWrite] },
  { app: 'fan', spec: 'Fan', actions: [takesAFanModeWrite] },
  { app: 'fan-no-onoff', spec: 'Fan', actions: [takesAFanModeWrite] },
  { app: 'flow-sensor', spec: 'FlowSensor' },
  { app: 'generic-switch', spec: 'GenericSwitch' },
  { app: 'humidity-conditioner', actions: [turnsOnByCommand] },
  { app: 'humidity-sensor', spec: 'HumiditySensor' },
  { app: 'irrigation-system', spec: 'IrrigationSystem' },
  { app: 'laundry-dryer', spec: 'LaundryDryer' },
  { app: 'laundry-washer', spec: 'LaundryWasher' },
  { app: 'light-sensor', spec: 'LightSensor' },
  { app: 'microwave-oven', spec: 'MicrowaveOven' },
  { app: 'mode-select', spec: 'ModeSelect', actions: [changesModeByCommand, changesModeOnTheDevice] },
  { app: 'mounted-dimmable-load-control', spec: 'MountedDimmableLoadControl', actions: dimmableLoad },
  { app: 'mounted-on-off-control', spec: 'MountedOnOffControl', actions: onOffLoad },
  { app: 'network-infrastructure-manager', spec: 'NetworkInfrastructureManager' },
  { app: 'occupancy-sensor', spec: 'OccupancySensor', actions: [changesOccupancyOnTheDevice] },
  { app: 'on-off-light', spec: 'OnOffLight', actions: onOffLoad },
  { app: 'on-off-light-switch', spec: 'OnOffLightSwitch' },
  { app: 'on-off-plug-in-unit', spec: 'OnOffPlugInUnit', actions: onOffLoad },
  { app: 'oven', spec: 'Oven' },
  { app: 'oven-2', spec: 'Oven' },
  { app: 'power-source', spec: 'PowerSource' },
  { app: 'pressure-sensor', spec: 'PressureSensor' },
  { app: 'proximity-ranger' },
  { app: 'rain-sensor', spec: 'RainSensor', actions: [changesItsStateOnTheDevice] },
  { app: 'refrigerator', spec: 'Refrigerator' },
  { app: 'refrigerator-2', spec: 'Refrigerator' },
  { app: 'robotic-vacuum-cleaner', spec: 'RoboticVacuumCleaner', sdkDeviation: { missingClusters: [IDENTIFY] } },
  { app: 'room-air-conditioner', spec: 'RoomAirConditioner', actions: [turnsOnByCommand] },
  { app: 'room-air-conditioner-with-sensors', spec: 'RoomAirConditioner', actions: [turnsOnByCommand] },
  { app: 'smoke-co-alarm', spec: 'SmokeCoAlarm', sdkDeviation: { missingDeviceTypes: [POWER_SOURCE_DEVICE_TYPE] } },
  { app: 'soil-sensor', spec: 'SoilSensor' },
  { app: 'speaker', spec: 'Speaker', actions: [turnsOnByCommand, movesToALevel] },
  { app: 'temperature-sensor', spec: 'TemperatureSensor' },
  { app: 'thermostat', spec: 'Thermostat', actions: [raisesTheHeatingSetpoint] },
  { app: 'thread-border-router', spec: 'ThreadBorderRouter' },
  { app: 'water-freeze-detector', spec: 'WaterFreezeDetector', actions: [changesItsStateOnTheDevice] },
  { app: 'water-heater', spec: 'WaterHeater' },
  { app: 'water-leak-detector', spec: 'WaterLeakDetector', actions: [changesItsStateOnTheDevice] },
  { app: 'water-valve', spec: 'WaterValve', actions: [opensTheValve] },
  { app: 'window-covering', spec: 'WindowCovering', actions: [goesToALiftPercentage] },
];

const endpointOf = (index: number): number => index + 1;
const AGGREGATOR_ENDPOINT = DEVICE_TYPES.length + 1;
const BRIDGED_NODE_ENDPOINT = AGGREGATOR_ENDPOINT + 1;

function specDeviceType(name: string) {
  const deviceType = Matter.deviceTypes.find(candidate => candidate.name === name);
  expect(deviceType, `the device type ${name} in the Matter specification model`).toBeDefined();
  return deviceType!;
}

function mandatory(name: string, element: 'serverCluster' | 'deviceType'): number[] {
  return specDeviceType(name).requirements
    .filter(requirement => requirement.element === element && requirement.conformance.toString() === 'M')
    .map(requirement => Number(requirement.id));
}

async function descriptorOf(endpointId: number): Promise<Record<string, unknown>> {
  return rig.read(commissioned.nodeId, endpointId, DESCRIPTOR);
}

function deviceTypesIn(descriptor: Record<string, unknown>): number[] {
  const list = valueOf(descriptor, DESCRIPTOR_DEVICE_TYPE_LIST) as Record<string, unknown>[];
  return list.map(entry => Number(entry[DEVICE_TYPE_STRUCT_DEVICE_TYPE]));
}

const serversIn = (descriptor: Record<string, unknown>): number[] =>
  valueOf(descriptor, DESCRIPTOR_SERVER_LIST) as number[];

const partsIn = (descriptor: Record<string, unknown>): number[] =>
  valueOf(descriptor, DESCRIPTOR_PARTS_LIST) as number[];

async function endpointTree(endpointId: number): Promise<Map<number, Record<string, unknown>>> {
  const tree = new Map<number, Record<string, unknown>>();
  const pending = [endpointId];
  while (pending.length > 0) {
    const next = pending.shift()!;
    if (tree.has(next)) continue;
    const descriptor = await descriptorOf(next);
    tree.set(next, descriptor);
    pending.push(...partsIn(descriptor));
  }
  return tree;
}

const describesTheHost = (clusterId: unknown, attributeId: unknown): boolean =>
  clusterId === GENERAL_DIAGNOSTICS && attributeId === NETWORK_INTERFACES;

function reportsOf(tree: Map<number, Record<string, unknown>>): Record<string, string> {
  const reports: Record<string, string> = {};
  for (const frame of rig.frames) {
    const endpointId = frame.payload['endpointId'];
    if (frame.dataKind !== REPORT || typeof endpointId !== 'number' || !tree.has(endpointId)) continue;
    if (describesTheHost(frame.payload['clusterId'], frame.payload['attributeId'])) continue;
    reports[`${endpointId}/${String(frame.payload['clusterId'])}/${String(frame.payload['attributeId'])}`] =
      frame.payload['valueJson'] as string;
  }
  return reports;
}

async function capture(tree: Map<number, Record<string, unknown>>): Promise<Capture> {
  return { reads: await readEveryCluster(tree), reports: reportsOf(tree) };
}

async function readEveryCluster(tree: Map<number, Record<string, unknown>>): Promise<Record<string, Record<string, unknown>>> {
  const values: Record<string, Record<string, unknown>> = {};
  for (const [endpointId, descriptor] of tree) {
    for (const clusterId of serversIn(descriptor)) {
      const attributes = await rig.read(commissioned.nodeId, endpointId, clusterId);
      expect(Object.keys(attributes).length, `endpoint ${endpointId} cluster ${clusterId} answered a read`).toBeGreaterThan(0);
      values[`${endpointId}/${clusterId}`] = Object.fromEntries(
        Object.entries(attributes).filter(([attributeId]) => !describesTheHost(clusterId, Number(attributeId))),
      );
    }
  }
  return values;
}

beforeAll(async () => {
  device = await ChipDevice.start({
    app: 'all-devices-app',
    args: [
      ...DEVICE_TYPES.flatMap((type, index) => ['--device', `${type.app}:${endpointOf(index)}`]),
      '--device', `aggregator:${AGGREGATOR_ENDPOINT}`,
      '--device', `on-off-light:${BRIDGED_NODE_ENDPOINT},parent=${AGGREGATOR_ENDPOINT},bridged`,
    ],
    pipe: true,
  });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device.qrPayload);
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
});

afterAll(async () => {
  const capturePath = process.env[CAPTURE_ENV];
  if (capturePath !== undefined && capturePath !== '') {
    writeFileSync(capturePath, `${JSON.stringify(captures, null, 2)}\n`);
  }
  await closeAll(teardown);
}, 120_000);

describe('every device type of the SDK all-devices-app on one node, through the adapter handlers', () => {
  it('lists every requested endpoint in the root PartsList of a Root Node (Core 9.5)', async () => {
    const root = await descriptorOf(ROOT_ENDPOINT);
    expect(deviceTypesIn(root)).toContain(specDeviceType('RootNode').id);
    expect(partsIn(root)).toEqual(expect.arrayContaining(
      [...DEVICE_TYPES.map((_, index) => endpointOf(index)), AGGREGATOR_ENDPOINT, BRIDGED_NODE_ENDPOINT],
    ));
    captures['root-node'] = await capture(new Map([[ROOT_ENDPOINT, root]]));
  });

  DEVICE_TYPES.forEach((type, index) => {
    const endpointId = endpointOf(index);
    const spec = type.spec === undefined ? 'a type the Matter 1.6.1 model does not define' : `${type.spec} (Device Library)`;

    it(`${type.app} on endpoint ${endpointId}: ${spec}`, async () => {
      const tree = await endpointTree(endpointId);
      const own = tree.get(endpointId)!;

      if (type.spec !== undefined) {
        const primary = specDeviceType(type.spec).id;
        expect(deviceTypesIn(own)).toContain(primary);

        const missingClusters = type.sdkDeviation?.missingClusters ?? [];
        const requiredClusters = mandatory(type.spec, 'serverCluster');
        expect(serversIn(own)).toEqual(expect.arrayContaining(requiredClusters.filter(id => !missingClusters.includes(id))));
        for (const id of missingClusters) {
          expect(requiredClusters, `cluster ${id} is mandatory for ${type.spec}`).toContain(id);
          expect(serversIn(own), `the SDK still omits cluster ${id}; drop the deviation`).not.toContain(id);
        }

        const composedTypes = [...tree.values()].flatMap(deviceTypesIn).filter(id => id !== primary);
        const missingTypes = type.sdkDeviation?.missingDeviceTypes ?? [];
        const requiredTypes = mandatory(type.spec, 'deviceType');
        expect(composedTypes).toEqual(expect.arrayContaining(requiredTypes.filter(id => !missingTypes.includes(id))));
        for (const id of missingTypes) {
          expect(requiredTypes, `device type ${id} is mandatory for ${type.spec}`).toContain(id);
          expect(composedTypes, `the SDK still omits device type ${id}; drop the deviation`).not.toContain(id);
        }
      }

      captures[type.app] = await capture(tree);

      if (serversIn(own).includes(IDENTIFY)) {
        await invoke(endpointId, IDENTIFY, IDENTIFY_COMMAND, { 0: IDENTIFY_SECONDS });
        const remaining = Number(await read(endpointId, IDENTIFY, IDENTIFY_TIME));
        expect(remaining).toBeGreaterThan(0);
        expect(remaining).toBeLessThanOrEqual(IDENTIFY_SECONDS);
      }

      for (const action of type.actions ?? []) {
        await action(endpointId);
      }
    });
  });

  it('bridges an on/off light behind an Aggregator as a reachable Bridged Node (Core 9.12, 9.13)', async () => {
    expect(deviceTypesIn(await descriptorOf(AGGREGATOR_ENDPOINT))).toContain(specDeviceType('Aggregator').id);

    const bridged = await descriptorOf(BRIDGED_NODE_ENDPOINT);
    expect(deviceTypesIn(bridged)).toContain(specDeviceType('BridgedNode').id);
    expect(serversIn(bridged)).toContain(BRIDGED_DEVICE_BASIC_INFORMATION);
    expect(await read(BRIDGED_NODE_ENDPOINT, BRIDGED_DEVICE_BASIC_INFORMATION, BRIDGED_REACHABLE)).toBe(true);

    const tree = await endpointTree(BRIDGED_NODE_ENDPOINT);
    const light = [...tree.entries()]
      .find(([, descriptor]) => deviceTypesIn(descriptor).includes(specDeviceType('OnOffLight').id));
    expect(light, 'an On/Off Light endpoint under the Bridged Node').toBeDefined();
    captures['bridged-on-off-light'] = await capture(tree);

    await turnsOnByCommand(light![0]);
  });
});
