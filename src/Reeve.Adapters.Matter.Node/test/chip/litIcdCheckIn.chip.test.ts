import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, type EmittedFrame, parseExact } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import { REPORT, ROOT_ENDPOINT, controllerNodeIds, valueOf } from './nodeModel.js';

const ICD_MANAGEMENT = 0x0046;
const REGISTERED_CLIENTS = 0x0003;
const ICD_COUNTER = 0x0004;
const OPERATING_MODE = 0x0008;
const REGISTER_CLIENT = 0x00;

const LIT = 1;
const PERMANENT_CLIENT = 0;
const IDLE_MODE_DURATION_SECONDS = 20;

const CHECK_IN_NODE_ID = '1';
const MONITORED_SUBJECT = '2';

const OTHER_CLIENT = 0x04d2n;
const OTHER_CLIENT_KEY = '000102030405060708090a0b0c0d0e0f';

const COUNTER_MODULUS = 2 ** 32;
const CHECK_IN_TIMEOUT_MS = 120_000;
const WAKE_RESUBSCRIBE_TIMEOUT_MS = 420_000;
const SCENARIO_TIMEOUT_MS = 600_000;
const REGISTRATION_STORAGE = /^f\/[0-9a-f]+\/icd\//m;

const CHECK_IN = 'matterIcdCheckin';
const ESTABLISHED = 'matterSubscriptionEstablished';
const KEEP_ALIVE = 'matterSubscriptionKeepAlive';

const teardown: Closeable[] = [];
let device: ChipDevice;
let rig: AdapterRig;
let commissioned: Commissioned;
let controller: bigint[];

type Fields = Record<string, unknown>;

const ahead = (counter: number, reference: number): boolean =>
  (counter - reference + COUNTER_MODULUS) % COUNTER_MODULUS !== 0 && (counter - reference + COUNTER_MODULUS) % COUNTER_MODULUS < COUNTER_MODULUS / 2;

const kind = (dataKind: string) => (frame: EmittedFrame): boolean => frame.dataKind === dataKind;

const subscriptionIdOf = (frame: EmittedFrame): number => Number(frame.payload['subscriptionId']);

const checkInCounter = (frame: EmittedFrame): number => Number(frame.payload['icdCounter']);

const registrations = (clients: unknown): Fields[] => clients as Fields[];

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

const ownEntry = (clients: unknown): Fields | undefined =>
  registrations(clients).find(client => controller.includes(BigInt(client[CHECK_IN_NODE_ID] as bigint | number)));

beforeAll(async () => {
  device = await ChipDevice.start({
    app: 'lit-icd-app',
    args: ['--icdIdleModeDuration', String(IDLE_MODE_DURATION_SECONDS)],
  });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device);
  controller = await controllerNodeIds(rig, commissioned.nodeId);
  const stopForwarding = rig.forwardCheckIns();
  teardown.push({ what: 'the Check-In forwarding', close: async () => stopForwarding() });
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
});

afterAll(async () => {
  await closeAll(teardown);
}, 120_000);

describe('the SDK LIT ICD app, Check-In protocol through the adapter', () => {
  it('registers the controller as a permanent Check-In client once the peer runs long idle time (ICD Management: RegisterClient, RegisteredClients)', async () => {
    expect(await icdValue(REGISTERED_CLIENTS)).toEqual([]);
    const mark = rig.frames.length;
    const registered = await rig.invoke(commissioned.nodeId, ROOT_ENDPOINT, ICD_MANAGEMENT, REGISTER_CLIENT, {
      '0': OTHER_CLIENT, '1': OTHER_CLIENT, '2': OTHER_CLIENT_KEY, '4': PERMANENT_CLIENT,
    });
    expect(registered.success, registered.errorMessage).toBe(true);
    await rig.waitForFrame(icdReport(OPERATING_MODE, mode => mode === LIT), 'OperatingMode LIT', mark);
    const frame = await rig.waitForFrame(icdReport(REGISTERED_CLIENTS, clients => ownEntry(clients) !== undefined),
      'the controller registered for Check-Ins', mark);
    const own = ownEntry(parseExact(frame.payload['valueJson'] as string))!;
    expect(controller).toContain(BigInt(own[MONITORED_SUBJECT] as bigint | number));
    expect(await device.storage()).toMatch(REGISTRATION_STORAGE);
  });

  it('delivers one validated Check-In per wake and leaves the re-subscribe to the sustained subscription (Core: Check-In protocol; ICD Management: ICDCounter)', async () => {
    const counterBefore = Number(await icdValue(ICD_COUNTER));
    const mark = rig.frames.length;

    await device.stop('kill');
    await device.forgetSubscriptions();
    await device.start();

    const first = await rig.waitForFrame(kind(CHECK_IN), 'the Check-In of the rebooted device', mark, CHECK_IN_TIMEOUT_MS);
    expect(first.payload['nodeId']).toBe(commissioned.nodeId);
    expect(ahead(checkInCounter(first), counterBefore), 'the Check-In counter moves forward').toBe(true);

    const reestablished = await rig.waitForFrame(kind(ESTABLISHED), 'the re-established subscription', mark, WAKE_RESUBSCRIBE_TIMEOUT_MS);
    const frames = rig.frames.slice(mark);
    const checkIns = frames.filter(kind(CHECK_IN));
    for (const checkIn of checkIns) {
      expect(typeof checkIn.payload['subscriptionReestablishing'], 'every Check-In states whether the adapter is re-subscribing itself').toBe('boolean');
    }
    for (const flagged of checkIns.filter(checkIn => checkIn.payload['subscriptionReestablishing'] === true)) {
      expect(frames.indexOf(flagged), 'a Check-In flagged as re-subscribing is followed by the established frame').toBeLessThan(frames.indexOf(reestablished));
    }
    for (let i = 1; i < checkIns.length; i += 1) {
      expect(ahead(checkInCounter(checkIns[i]!), checkInCounter(checkIns[i - 1]!)), 'each Check-In counter is ahead of the last').toBe(true);
    }

    await rig.waitForFrame(
      frame => frame.dataKind === KEEP_ALIVE && subscriptionIdOf(frame) === subscriptionIdOf(reestablished),
      'a keep-alive on the re-established subscription', mark, WAKE_RESUBSCRIBE_TIMEOUT_MS,
    );
    const sinceWake = rig.frames.slice(mark + frames.indexOf(first));
    expect(sinceWake.filter(kind(ESTABLISHED)).map(subscriptionIdOf)).toEqual([subscriptionIdOf(reestablished)]);

    expect(Number(await icdValue(ICD_COUNTER)), 'the device answers an interaction after the wake').not.toBeNaN();
  }, SCENARIO_TIMEOUT_MS);

  it('leaves no registration on the device once the controller removes its fabric (Operational Credentials: RemoveFabric)', async () => {
    const result = await rig.decommission(commissioned.nodeId);
    expect(result.success, result.errorMessage).toBe(true);
    expect(await device.storage()).not.toMatch(REGISTRATION_STORAGE);
  });
});
