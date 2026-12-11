import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, type HandlerResult, parseExact } from './AdapterRig.js';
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

const RVC_ENDPOINT = 1;

const ROOT_NODE_ENTRY = 'root-node';
const RVC_ENTRY = 'robotic-vacuum-cleaner';

const RVC_RUN_MODE = 0x0054;
const RVC_CLEAN_MODE = 0x0055;
const RVC_OPERATIONAL_STATE = 0x0061;
const SERVICE_AREA = 0x0150;

const SUPPORTED_MODES = 0x0000;
const CURRENT_MODE = 0x0001;
const CHANGE_TO_MODE = 0x00;

const OPERATIONAL_STATE = 0x0004;
const OPERATIONAL_ERROR = 0x0005;
const PAUSE = 0x00;
const RESUME = 0x03;
const GO_HOME = 0x80;
const OPERATIONAL_ERROR_EVENT = 0x00;
const OPERATION_COMPLETION = 0x01;

const SUPPORTED_AREAS = 0x0000;
const SELECTED_AREAS = 0x0002;
const CURRENT_AREA = 0x0003;
const PROGRESS = 0x0005;
const SELECT_AREAS = 0x00;
const SKIP_AREA = 0x02;
const FEATURE_MAP = 0xfffc;
const FEATURE_PROGRESS_REPORTING = 1 << 2;

const RUN_MODE_TAG_IDLE = 0x4000;
const RUN_MODE_TAG_CLEANING = 0x4001;
const RUN_MODE_TAG_MAPPING = 0x4002;
const CLEAN_MODE_TAG_DEEP_CLEAN = 0x4000;

const MODE_STATUS_SUCCESS = 0x00;
const MODE_STATUS_UNSUPPORTED_MODE = 0x01;
const MODE_STATUS_INVALID_IN_MODE = 0x03;

const STATE_STOPPED = 0x00;
const STATE_RUNNING = 0x01;
const STATE_PAUSED = 0x02;
const STATE_ERROR = 0x03;
const STATE_SEEKING_CHARGER = 0x40;
const STATE_CHARGING = 0x41;
const STATE_DOCKED = 0x42;

const ERROR_NO_ERROR = 0x00;
const ERROR_STUCK = 0x41;

const AREA_STATUS_SUCCESS = 0x00;
const AREA_STATUS_UNSUPPORTED_AREA = 0x01;
const PROGRESS_PENDING = 0x00;
const PROGRESS_OPERATING = 0x01;
const PROGRESS_SKIPPED = 0x02;
const PROGRESS_COMPLETED = 0x03;

const MODE_OPTION_MODE = '1';
const MODE_OPTION_TAGS = '2';
const MODE_TAG_VALUE = '1';
const STATUS = '0';
const COMMAND_RESPONSE_STATE = '0';
const ERROR_STATE_ID = '0';
const OPERATIONAL_ERROR_STATE = '0';
const COMPLETION_ERROR_CODE = '0';
const AREA_ID = '0';
const PROGRESS_STATUS = '1';

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;

interface ModeOption {
  readonly [key: string]: unknown;
}

interface AreaProgress {
  readonly [key: string]: unknown;
}

async function read(clusterId: number, attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, RVC_ENDPOINT, clusterId, [attributeId]), attributeId);
}

async function invoke(clusterId: number, commandId: number, fields: Readonly<Record<string, unknown>> = {}) {
  const result = await rig.invoke(commissioned.nodeId, RVC_ENDPOINT, clusterId, commandId, fields);
  expect(result.success, result.errorMessage).toBe(true);
  return response(result);
}

function response(result: HandlerResult): Record<string, unknown> {
  const { responseJson } = parseExact(result.payloadJson!) as { responseJson: string };
  return parseExact(responseJson) as Record<string, unknown>;
}

async function modeTagged(clusterId: number, tag: number): Promise<number> {
  const modes = (await read(clusterId, SUPPORTED_MODES)) as ModeOption[];
  const tagged = modes.find(mode => (mode[MODE_OPTION_TAGS] as ModeOption[]).some(entry => entry[MODE_TAG_VALUE] === tag));
  expect(tagged, `a mode of cluster ${clusterId} tagged ${tag}`).toBeDefined();
  return Number(tagged![MODE_OPTION_MODE]);
}

async function unsupportedMode(clusterId: number): Promise<number> {
  const modes = (await read(clusterId, SUPPORTED_MODES)) as ModeOption[];
  return Math.max(...modes.map(mode => Number(mode[MODE_OPTION_MODE]))) + 1;
}

const report = (clusterId: number, attributeId: number, value: unknown) =>
  isReport(RVC_ENDPOINT, clusterId, attributeId, JSON.stringify(value));

const stateReport = (state: number) => report(RVC_OPERATIONAL_STATE, OPERATIONAL_STATE, state);

async function operationalState(): Promise<number> {
  return Number(await read(RVC_OPERATIONAL_STATE, OPERATIONAL_STATE));
}

async function changeRunMode(tag: number): Promise<Record<string, unknown>> {
  return invoke(RVC_RUN_MODE, CHANGE_TO_MODE, { '0': await modeTagged(RVC_RUN_MODE, tag) });
}

async function pipeInto(command: string, state: number): Promise<void> {
  const mark = rig.frames.length;
  await device.pipe({ Name: command });
  await rig.waitForFrame(stateReport(state), `OperationalState ${state} after ${command}`, mark);
}

async function settleIdle(): Promise<void> {
  if (await operationalState() === STATE_ERROR) await pipeInto('ClearError', STATE_STOPPED);
  const idle = await modeTagged(RVC_RUN_MODE, RUN_MODE_TAG_IDLE);
  if (await read(RVC_RUN_MODE, CURRENT_MODE) !== idle) {
    const mark = rig.frames.length;
    expect((await changeRunMode(RUN_MODE_TAG_IDLE))[STATUS]).toBe(MODE_STATUS_SUCCESS);
    await rig.waitForFrame(report(RVC_RUN_MODE, CURRENT_MODE, idle), 'the run mode back to Idle', mark);
  }
  if (await operationalState() === STATE_SEEKING_CHARGER) await pipeInto('ChargerFound', STATE_CHARGING);
  if (await operationalState() === STATE_CHARGING) await pipeInto('Charged', STATE_DOCKED);
}

async function startCleaning(): Promise<number> {
  await settleIdle();
  const mark = rig.frames.length;
  const started = await changeRunMode(RUN_MODE_TAG_CLEANING);
  expect(started[STATUS], `${JSON.stringify(started)} in state ${await operationalState()}`).toBe(MODE_STATUS_SUCCESS);
  await rig.waitForFrame(stateReport(STATE_RUNNING), 'OperationalState Running', mark);
  return mark;
}

async function expectOperationalCommand(commandId: number, state: number, what: string): Promise<void> {
  const mark = rig.frames.length;
  const answer = await invoke(RVC_OPERATIONAL_STATE, commandId);
  expect((answer[COMMAND_RESPONSE_STATE] as Record<string, unknown>)[ERROR_STATE_ID]).toBe(ERROR_NO_ERROR);
  await rig.waitForFrame(stateReport(state), what, mark);
}

const progressOf = (progress: readonly AreaProgress[], areaId: unknown): unknown =>
  progress.find(entry => entry[AREA_ID] === areaId)?.[PROGRESS_STATUS];

beforeAll(async () => {
  device = await ChipDevice.start({ app: 'chip-rvc-app', pipe: true });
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
  capture?.writeIfRequested('chip-rvc-app', [ROOT_NODE_ENTRY, RVC_ENTRY]);
}, 120_000);

describe('the SDK robotic vacuum cleaner app, through the adapter handlers', () => {
  it('is a Robotic Vacuum Cleaner with its mandatory clusters (Device Library, Robotic Vacuum Cleaner)', async () => {
    const rvc = await capture.descriptorOf(RVC_ENDPOINT);
    expect(deviceTypesIn(rvc)).toContain(specDeviceType('RoboticVacuumCleaner').id);
    expect(serversIn(rvc)).toEqual(expect.arrayContaining(required('RoboticVacuumCleaner', 'serverCluster', activity)));
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, await capture.descriptorOf(ROOT_ENDPOINT)]]));
    await capture.record(RVC_ENTRY, await capture.tree(RVC_ENDPOINT));
  });

  it('answers UnsupportedMode to a run mode it does not list (Mode Base: ChangeToMode)', async () => {
    const before = await read(RVC_RUN_MODE, CURRENT_MODE);
    const answer = await invoke(RVC_RUN_MODE, CHANGE_TO_MODE, { '0': await unsupportedMode(RVC_RUN_MODE) });
    expect(answer[STATUS]).toBe(MODE_STATUS_UNSUPPORTED_MODE);
    expect(await read(RVC_RUN_MODE, CURRENT_MODE)).toBe(before);
  });

  it('changes its cleaning mode while idle (RVC Clean Mode: ChangeToMode)', async () => {
    await settleIdle();
    const deepClean = await modeTagged(RVC_CLEAN_MODE, CLEAN_MODE_TAG_DEEP_CLEAN);
    const modes = (await read(RVC_CLEAN_MODE, SUPPORTED_MODES)) as ModeOption[];
    const current = await read(RVC_CLEAN_MODE, CURRENT_MODE);
    const target = current === deepClean ? Number(modes.find(mode => mode[MODE_OPTION_MODE] !== deepClean)![MODE_OPTION_MODE]) : deepClean;

    const mark = rig.frames.length;
    expect((await invoke(RVC_CLEAN_MODE, CHANGE_TO_MODE, { '0': target }))[STATUS]).toBe(MODE_STATUS_SUCCESS);
    await rig.waitForFrame(report(RVC_CLEAN_MODE, CURRENT_MODE, target), `clean mode ${target}`, mark);
  });

  it('runs when switched to a cleaning run mode (RVC Run Mode: ChangeToMode, RVC Operational State)', async () => {
    const mark = await startCleaning();
    await rig.waitForFrame(
      report(RVC_RUN_MODE, CURRENT_MODE, await modeTagged(RVC_RUN_MODE, RUN_MODE_TAG_CLEANING)),
      'the cleaning run mode',
      mark,
    );
  });

  it('answers InvalidInMode to a mapping run mode while cleaning (RVC Run Mode: ChangeToMode)', async () => {
    await startCleaning();
    expect((await changeRunMode(RUN_MODE_TAG_MAPPING))[STATUS]).toBe(MODE_STATUS_INVALID_IN_MODE);
    expect(await read(RVC_RUN_MODE, CURRENT_MODE)).toBe(await modeTagged(RVC_RUN_MODE, RUN_MODE_TAG_CLEANING));
  });

  it('pauses and resumes a cleaning run (RVC Operational State: Pause, Resume)', async () => {
    await startCleaning();
    await expectOperationalCommand(PAUSE, STATE_PAUSED, 'OperationalState Paused');
    await expectOperationalCommand(RESUME, STATE_RUNNING, 'OperationalState Running');
  });

  it('reports a stuck robot as an Error state and an OperationalError event (RVC Operational State: OperationalError)', async () => {
    await startCleaning();
    const mark = rig.frames.length;
    await device.pipe({ Name: 'ErrorEvent', Error: 'Stuck' });
    await rig.waitForFrame(stateReport(STATE_ERROR), 'OperationalState Error', mark);
    const error = await read(RVC_OPERATIONAL_STATE, OPERATIONAL_ERROR) as Record<string, unknown>;
    expect(error[ERROR_STATE_ID]).toBe(ERROR_STUCK);
    const event = eventFields(
      await rig.waitForFrame(
        isEvent(RVC_ENDPOINT, RVC_OPERATIONAL_STATE, OPERATIONAL_ERROR_EVENT), 'an OperationalError event', mark,
      ),
    );
    expect((event[OPERATIONAL_ERROR_STATE] as Record<string, unknown>)[ERROR_STATE_ID]).toBe(ERROR_STUCK);
  });

  it('leaves a cleaning run for its charger on GoHome, then charges and docks (RVC Operational State: GoHome)', async () => {
    await startCleaning();
    await expectOperationalCommand(GO_HOME, STATE_SEEKING_CHARGER, 'OperationalState SeekingCharger');
    await pipeInto('ChargerFound', STATE_CHARGING);
    await pipeInto('Charged', STATE_DOCKED);
  });

  it('answers UnsupportedArea to an area it does not list, keeping the selection (Service Area: SelectAreas)', async () => {
    await settleIdle();
    const areas = (await read(SERVICE_AREA, SUPPORTED_AREAS)) as AreaProgress[];
    const unknown = Math.max(...areas.map(area => Number(area[AREA_ID]))) + 1;
    const before = await read(SERVICE_AREA, SELECTED_AREAS);

    expect((await invoke(SERVICE_AREA, SELECT_AREAS, { '0': [unknown] }))[STATUS]).toBe(AREA_STATUS_UNSUPPORTED_AREA);
    expect(await read(SERVICE_AREA, SELECTED_AREAS)).toEqual(before);
  });

  it('cleans the selected areas in turn, completing one and skipping the other (Service Area: SelectAreas, SkipArea, Progress)', async () => {
    expect(Number(await read(SERVICE_AREA, FEATURE_MAP)) & FEATURE_PROGRESS_REPORTING).toBe(FEATURE_PROGRESS_REPORTING);
    await settleIdle();
    const areas = ((await read(SERVICE_AREA, SUPPORTED_AREAS)) as AreaProgress[]).slice(0, 2).map(area => area[AREA_ID]);
    expect(areas).toHaveLength(2);

    let mark = rig.frames.length;
    expect((await invoke(SERVICE_AREA, SELECT_AREAS, { '0': areas }))[STATUS]).toBe(AREA_STATUS_SUCCESS);
    await rig.waitForFrame(report(SERVICE_AREA, SELECTED_AREAS, areas), 'the selected areas', mark);

    mark = await startCleaning();
    const current = Number(await read(SERVICE_AREA, CURRENT_AREA));
    const other = areas.find(area => area !== current);
    expect(areas).toContain(current);
    let progress = (await read(SERVICE_AREA, PROGRESS)) as AreaProgress[];
    expect(progressOf(progress, current)).toBe(PROGRESS_OPERATING);
    expect(progressOf(progress, other)).toBe(PROGRESS_PENDING);

    await device.pipe({ Name: 'AreaComplete' });
    await rig.waitForFrame(report(SERVICE_AREA, CURRENT_AREA, other), `the robot moving on to area ${String(other)}`, mark);
    progress = (await read(SERVICE_AREA, PROGRESS)) as AreaProgress[];
    expect(progressOf(progress, current)).toBe(PROGRESS_COMPLETED);
    expect(progressOf(progress, other)).toBe(PROGRESS_OPERATING);

    expect((await invoke(SERVICE_AREA, SKIP_AREA, { '0': other }))[STATUS]).toBe(AREA_STATUS_SUCCESS);
    const completion = eventFields(
      await rig.waitForFrame(
        isEvent(RVC_ENDPOINT, RVC_OPERATIONAL_STATE, OPERATION_COMPLETION), 'an OperationCompletion event', mark,
      ),
    );
    expect(completion[COMPLETION_ERROR_CODE]).toBe(ERROR_NO_ERROR);
    progress = (await read(SERVICE_AREA, PROGRESS)) as AreaProgress[];
    expect(progressOf(progress, current)).toBe(PROGRESS_COMPLETED);
    expect(progressOf(progress, other)).toBe(PROGRESS_SKIPPED);
  });
});
