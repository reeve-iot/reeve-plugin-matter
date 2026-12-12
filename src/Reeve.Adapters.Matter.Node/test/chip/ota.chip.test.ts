import { AccessControlServer } from '@matter/main/behaviors/access-control';
import { OtaImageReader } from '@matter/protocol';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { REEVE_ADMIN_NODE_ID } from '../../src/matter/controllerNode.js';
import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, parseExact, type Commissioned, type HandlerResult } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import { readChipImageFile } from './chipImageFile.js';
import { EVENT, REPORT, eventFields, isEvent, valueOf } from './nodeModel.js';

const IMAGE_PATH = '/root/apps/ota-requestor-app.ota';
const IMAGE_VENDOR_ID = 0xdead;
const IMAGE_PRODUCT_ID = 0xbeef;
const IMAGE_VERSION = 2;
const IMAGE_VERSION_STRING = '2.0';
const INSTALLED_VERSION = 1;
const INSTALLED_VERSION_STRING = '1.0';
const DOWNLOAD_PATH = '/root/reeve-ota-download';
const SCENARIO_TIMEOUT_MS = 600_000;
const UPDATE_TIMEOUT_MS = 420_000;

const ROOT_ENDPOINT = 0;
const BASIC_INFORMATION = 0x0028;
const SOFTWARE_VERSION = 0x0009;
const SOFTWARE_VERSION_STRING = 0x000a;
const START_UP = 0x00;
const SOFTWARE_VERSION_FIELD = '0';
const OTA_REQUESTOR = 0x002a;
const UPDATE_STATE = 0x0002;
const UPDATE_STATE_PROGRESS = 0x0003;
const STATE_TRANSITION = 0x00;
const VERSION_APPLIED = 0x01;
const DOWNLOAD_ERROR = 0x02;
const PREVIOUS_STATE = '0';
const NEW_STATE = '1';
const REASON = '2';
const TARGET_SOFTWARE_VERSION = '3';
const APPLIED_VERSION = '0';
const APPLIED_PRODUCT_ID = '1';
const OTA_PROVIDER_CLUSTER = 0x0029;
const NOTIFY_UPDATE_APPLIED_COMMAND = '0x0000_0004';
const STATUS_SUCCESS = '0x0';
const PRIORITY_CRITICAL = 2;

const UNKNOWN = 0;
const IDLE = 1;
const QUERYING = 2;
const DOWNLOADING = 4;
const APPLYING = 5;
const REASON_SUCCESS = 1;
const REASON_FAILURE = 2;
const REASON_TIMED_OUT = 3;
const ACL_PRIVILEGE_OPERATE = 3;
const ACL_AUTH_MODE_CASE = 2;

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let commissioned: Commissioned;
let image: Uint8Array<ArrayBuffer>;
let updateMark = 0;

const payloadOf = (result: HandlerResult): Record<string, unknown> => {
  expect(result.success, result.errorMessage).toBe(true);
  return parseExact(result.payloadJson!) as Record<string, unknown>;
};

async function softwareVersion(): Promise<{ version: unknown; text: unknown }> {
  const values = await rig.read(commissioned.nodeId, ROOT_ENDPOINT, BASIC_INFORMATION, [SOFTWARE_VERSION, SOFTWARE_VERSION_STRING]);
  return { version: valueOf(values, SOFTWARE_VERSION), text: valueOf(values, SOFTWARE_VERSION_STRING) };
}

const requestorReports = (attributeId: number): unknown[] =>
  rig.frames.slice(updateMark)
    .filter(frame => frame.dataKind === REPORT
      && frame.payload['endpointId'] === ROOT_ENDPOINT
      && frame.payload['clusterId'] === OTA_REQUESTOR
      && frame.payload['attributeId'] === attributeId)
    .map(frame => JSON.parse(frame.payload['valueJson'] as string) as unknown);

interface ProgressReport {
  readonly state: unknown;
  readonly progress: unknown;
}

function progressByState(): ProgressReport[] {
  let state: unknown = IDLE;
  const reports: ProgressReport[] = [];
  for (const frame of rig.frames.slice(updateMark)) {
    if (frame.dataKind !== REPORT
      || frame.payload['endpointId'] !== ROOT_ENDPOINT
      || frame.payload['clusterId'] !== OTA_REQUESTOR) continue;
    const value = JSON.parse(frame.payload['valueJson'] as string) as unknown;
    if (frame.payload['attributeId'] === UPDATE_STATE) state = value;
    else if (frame.payload['attributeId'] === UPDATE_STATE_PROGRESS) reports.push({ state, progress: value });
  }
  return reports;
}

const withoutRepeats = <T>(values: readonly T[]): T[] => values.filter((value, index) => index === 0 || value !== values[index - 1]);

const eventsOf = (clusterId: number, eventId: number) =>
  rig.frames.slice(updateMark)
    .filter(frame => frame.dataKind === EVENT
      && frame.payload['endpointId'] === ROOT_ENDPOINT
      && frame.payload['clusterId'] === clusterId
      && frame.payload['eventId'] === eventId);

beforeAll(async () => {
  image = await readChipImageFile(IMAGE_PATH);
  device = await ChipDevice.start({
    app: 'chip-ota-requestor-app',
    args: [
      '--vendor-id', String(IMAGE_VENDOR_ID),
      '--product-id', String(IMAGE_PRODUCT_ID),
      '--otaDownloadPath', DOWNLOAD_PATH,
      '--autoApplyImage',
    ],
  });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown, { otaProvider: true });
  commissioned = await rig.commission(device);
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
}, 600_000);

afterAll(async () => {
  await closeAll(teardown);
}, 120_000);

describe('OTA with the adapter as provider and chip-ota-requestor-app applying the SDK image (Core 11.20)', () => {
  it('holds an image of the requestor\'s own vendor and product that is newer than the version the requestor runs, and offers it', async () => {
    const header = await OtaImageReader.header(new Blob([image]).stream().getReader());
    expect(header.vendorId).toBe(IMAGE_VENDOR_ID);
    expect(header.productId).toBe(IMAGE_PRODUCT_ID);
    expect(header.softwareVersion).toBe(IMAGE_VERSION);
    expect(header.softwareVersionString).toBe(IMAGE_VERSION_STRING);
    expect(commissioned.vendorId).toBe(IMAGE_VENDOR_ID);
    expect(commissioned.productId).toBe(IMAGE_PRODUCT_ID);
    expect(await softwareVersion()).toEqual({ version: INSTALLED_VERSION, text: INSTALLED_VERSION_STRING });

    await rig.storeOtaImage({ stream: () => new Blob([image]).stream(), url: 'file:///ota-requestor-app.ota' });
    const offered = payloadOf(await rig.otaCheck(commissioned.nodeId));
    expect(offered['updateAvailable']).toBe(true);
    expect(offered['update']).toMatchObject({
      currentSoftwareVersion: INSTALLED_VERSION,
      availableSoftwareVersion: IMAGE_VERSION,
      availableSoftwareVersionString: IMAGE_VERSION_STRING,
      imageSizeBytes: image.length,
    });
  }, SCENARIO_TIMEOUT_MS);

  it('grants every node of the fabric Operate on the OTA Provider cluster of its endpoint only, so that the requestor can reach it over CASE', () => {
    const providerEndpoint = rig.node.parts.get('ota-provider')!.number;
    const grants = rig.node.stateOf(AccessControlServer).acl.filter(entry =>
      entry.privilege === ACL_PRIVILEGE_OPERATE
      && entry.authMode === ACL_AUTH_MODE_CASE
      && (entry.targets ?? []).some(target => target.cluster === OTA_PROVIDER_CLUSTER));
    expect(grants).toHaveLength(1);
    expect(grants[0]!.subjects ?? []).toEqual([]);
    expect(grants[0]!.targets).toEqual([{ cluster: OTA_PROVIDER_CLUSTER, endpoint: providerEndpoint, deviceType: null }]);
  });

  it('answers QueryImage with an available update by BDX, moves the whole image, answers ApplyUpdateRequest with Proceed and is told of the applied version', async () => {
    updateMark = rig.frames.length;
    const done = rig.otaDone(commissioned.nodeId, UPDATE_TIMEOUT_MS);
    done.catch(() => undefined);

    payloadOf(await rig.otaStart(commissioned.nodeId, IMAGE_VERSION));

    await rig.waitForFrame(isEvent(ROOT_ENDPOINT, OTA_REQUESTOR, VERSION_APPLIED), 'the VersionApplied event of the requestor', updateMark, UPDATE_TIMEOUT_MS);
    await done;

    const providerEndpoint = rig.node.parts.get('ota-provider')!.number;
    const notified = await device.waitForLog(
      new RegExp(`Received Command Response Status for Endpoint=${providerEndpoint} Cluster=0x0000_0029 Command=${NOTIFY_UPDATE_APPLIED_COMMAND} Status=(0x[0-9a-fA-F]+)`),
      'the provider\'s answer to NotifyUpdateApplied',
      UPDATE_TIMEOUT_MS,
    );
    expect(notified[1]).toBe(STATUS_SUCCESS);

    const queried = await device.waitForLog(
      /QueryImageResponse:[^\n]*\n[^\n]*status: (\d+)[^\n]*\n[^\n]*imageURI: (\S+)[^\n]*\n[^\n]*softwareVersion: (\d+)/,
      'the QueryImageResponse the requestor received',
      UPDATE_TIMEOUT_MS,
    );
    expect(queried[1]).toBe('0');
    const imageUri = /^bdx:\/\/([0-9A-F]{16})\/\S+$/.exec(queried[2]!);
    expect(imageUri).not.toBeNull();
    expect(BigInt(`0x${imageUri![1]}`)).toBe(REEVE_ADMIN_NODE_ID);
    expect(queried[3]).toBe(String(IMAGE_VERSION));

    await device.waitForLog(/BDX:BlockAckEOF/, 'the end of the BDX transfer', UPDATE_TIMEOUT_MS);
    await device.waitForLog(new RegExp(`OTA image downloaded to ${DOWNLOAD_PATH}`), 'the downloaded image', UPDATE_TIMEOUT_MS);

    const applied = await device.waitForLog(/ApplyUpdateResponse:[^\n]*\n[^\n]*action: (\d+)/, 'the ApplyUpdateResponse the requestor received', UPDATE_TIMEOUT_MS);
    expect(applied[1]).toBe('0');

    const status = payloadOf(await rig.otaStatus(commissioned.nodeId));
    expect(status['nodes']).toEqual([]);
    expect(status['outcomes']).toMatchObject([{
      nodeId: commissioned.nodeId,
      outcome: 'done',
      lastTransferredBytes: image.length,
      lastTotalBytes: image.length,
    }]);
  }, SCENARIO_TIMEOUT_MS);

  it('walks UpdateState through Querying, Downloading and Applying back to Idle, with StateTransition events that chain and a download progress that never runs backwards', () => {
    expect(withoutRepeats(requestorReports(UPDATE_STATE))).toEqual([QUERYING, DOWNLOADING, APPLYING, IDLE]);

    const transitions = eventsOf(OTA_REQUESTOR, STATE_TRANSITION).map(eventFields);
    expect(transitions).toHaveLength(4);
    expect(transitions.slice(0, 3).map(fields => [fields[PREVIOUS_STATE], fields[NEW_STATE]])).toEqual([
      [IDLE, QUERYING],
      [QUERYING, DOWNLOADING],
      [DOWNLOADING, APPLYING],
    ]);
    expect([APPLYING, UNKNOWN]).toContain(transitions[3]![PREVIOUS_STATE]);
    expect(transitions[3]![NEW_STATE]).toBe(IDLE);
    for (const fields of transitions) {
      expect([REASON_FAILURE, REASON_TIMED_OUT]).not.toContain(fields[REASON]);
    }
    expect(transitions[3]![REASON]).toBe(REASON_SUCCESS);
    expect(transitions[0]![TARGET_SOFTWARE_VERSION]).toBeNull();
    expect(transitions[1]![TARGET_SOFTWARE_VERSION]).toBe(IMAGE_VERSION);
    expect(transitions[2]![TARGET_SOFTWARE_VERSION]).toBe(IMAGE_VERSION);
    expect(transitions[3]![TARGET_SOFTWARE_VERSION]).toBeNull();

    const reports = progressByState();
    for (const report of reports.filter(entry => entry.state === IDLE || entry.state === QUERYING)) {
      expect(report.progress, `the progress reported in state ${String(report.state)}`).toBeNull();
    }
    for (const report of reports.filter(entry => entry.state === APPLYING && entry.progress !== null)) {
      expect(report.progress as number, 'the progress reported while applying').toBeGreaterThanOrEqual(0);
      expect(report.progress as number, 'the progress reported while applying').toBeLessThanOrEqual(100);
    }
    const downloading = reports.filter(entry => entry.state === DOWNLOADING && entry.progress !== null).map(entry => entry.progress as number);
    expect(downloading.length).toBeGreaterThan(0);
    expect(downloading.every(percent => percent >= 0 && percent <= 100)).toBe(true);
    expect(downloading).toEqual([...downloading].sort((left, right) => left - right));
    expect(eventsOf(OTA_REQUESTOR, DOWNLOAD_ERROR)).toEqual([]);
  });

  it('comes back on the new image with its fabric and subscription: StartUp and VersionApplied through the adapter, and SoftwareVersion 2', async () => {
    const startUp = eventsOf(BASIC_INFORMATION, START_UP);
    expect(startUp).toHaveLength(1);
    expect(eventFields(startUp[0]!)[SOFTWARE_VERSION_FIELD]).toBe(IMAGE_VERSION);

    const versionApplied = eventsOf(OTA_REQUESTOR, VERSION_APPLIED);
    expect(versionApplied).toHaveLength(1);
    expect(versionApplied[0]!.payload['priority']).toBe(PRIORITY_CRITICAL);
    expect(eventFields(versionApplied[0]!)).toEqual({ [APPLIED_VERSION]: IMAGE_VERSION, [APPLIED_PRODUCT_ID]: IMAGE_PRODUCT_ID });

    expect(await softwareVersion()).toEqual({ version: IMAGE_VERSION, text: IMAGE_VERSION_STRING });
    const reported = rig.frames.slice(updateMark).filter(frame =>
      frame.dataKind === REPORT
      && frame.payload['endpointId'] === ROOT_ENDPOINT
      && frame.payload['clusterId'] === BASIC_INFORMATION
      && frame.payload['attributeId'] === SOFTWARE_VERSION);
    expect(reported.map(frame => frame.payload['valueJson'])).toContain(String(IMAGE_VERSION));

    const check = payloadOf(await rig.otaCheck(commissioned.nodeId));
    expect(check['updateAvailable']).toBe(false);
  }, SCENARIO_TIMEOUT_MS);
});
