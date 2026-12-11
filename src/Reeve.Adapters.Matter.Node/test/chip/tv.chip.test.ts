import { Matter } from '@matter/model';
import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, type EmittedFrame, parseExact } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  REPORT,
  ROOT_ENDPOINT,
  type EndpointTree,
  type NodeActivity,
  deviceTypesIn,
  isReport,
  requiredServersOf,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';

const PLAYER_ENDPOINT = 1;
const SPEAKER_ENDPOINT = 2;
const CONTENT_APP_ENDPOINTS = [3, 4, 5, 6, 7, 8];

const ROOT_NODE_ENTRY = 'root-node';
const TV_ENTRY = 'tv';

const ON_OFF = 0x0006;
const LEVEL_CONTROL = 0x0008;
const CHANNEL = 0x0504;
const TARGET_NAVIGATOR = 0x0505;
const MEDIA_PLAYBACK = 0x0506;
const MEDIA_INPUT = 0x0507;
const KEYPAD_INPUT = 0x0509;
const CONTENT_LAUNCHER = 0x050a;
const AUDIO_OUTPUT = 0x050b;
const APPLICATION_LAUNCHER = 0x050c;
const APPLICATION_BASIC = 0x050d;
const CONTENT_CONTROL = 0x050f;

const CLUSTERS_OUTSIDE_THE_MODEL = new Map<number, number>([[PLAYER_ENDPOINT, 0x0511], [SPEAKER_ENDPOINT, 0x0512]]);

const FEATURE_MAP = 0xfffc;
const CLUSTER_REVISION = 0xfffd;
const ATTRIBUTE_LIST = 0xfffb;
const GLOBAL_ATTRIBUTES = [CLUSTER_REVISION, FEATURE_MAP, 0xfff8, 0xfff9, ATTRIBUTE_LIST];

const CONTENT_CONTROL_ON_DEMAND_RATINGS = 0x0001;
const CONTENT_CONTROL_SCHEDULED_RATINGS = 0x0003;
const SDK_UNREADABLE_ATTRIBUTES = [
  ...[PLAYER_ENDPOINT, 3].flatMap(endpoint =>
    [CONTENT_CONTROL_ON_DEMAND_RATINGS, CONTENT_CONTROL_SCHEDULED_RATINGS].map(id => `${endpoint}/${CONTENT_CONTROL}/${id}`)),
  ...CONTENT_APP_ENDPOINTS.filter(endpoint => endpoint !== 3).flatMap(endpoint =>
    [APPLICATION_BASIC, KEYPAD_INPUT, APPLICATION_LAUNCHER].map(cluster => `${endpoint}/${cluster}/${CLUSTER_REVISION}`)),
];
const SDK_MISSING_GLOBALS = CONTENT_APP_ENDPOINTS.filter(endpoint => endpoint !== 3).flatMap(endpoint => [
  `${endpoint}/${TARGET_NAVIGATOR}/${FEATURE_MAP}`,
  `${endpoint}/${APPLICATION_BASIC}/${FEATURE_MAP}`,
  `${endpoint}/${APPLICATION_LAUNCHER}/${FEATURE_MAP}`,
]);
const CONTROLLER_UNDECODED_FEATURE_MAPS = [...CLUSTERS_OUTSIDE_THE_MODEL].map(([endpoint, cluster]) => `${endpoint}/${cluster}`);

const CURRENT_STATE = 0x0000;
const SAMPLED_POSITION = 0x0003;
const PLAY = 0x00;
const PAUSE = 0x01;
const STOP = 0x02;
const SEEK = 0x0b;
const PLAYING = 0;
const PAUSED = 1;
const NOT_PLAYING = 2;
const SEEK_OUT_OF_RANGE = 5;
const POSITION = '1';
const SEEK_POSITION_MS = 1_000n;
const SEEK_BEYOND_MS = 999_999_999n;

const CHANNEL_LIST = 0x0000;
const CURRENT_CHANNEL = 0x0002;
const CHANGE_CHANNEL_BY_NUMBER = 0x02;
const MAJOR = '0';
const MINOR = '1';

const TARGET_LIST = 0x0000;
const CURRENT_TARGET = 0x0001;
const NAVIGATE_TARGET = 0x00;
const TARGET_IDENTIFIER = '0';
const TARGET_NOT_FOUND = 1;
const UNKNOWN_TARGET = 0xfe;

const INPUT_LIST = 0x0000;
const CURRENT_INPUT = 0x0001;
const SELECT_INPUT = 0x00;
const OUTPUT_LIST = 0x0000;
const CURRENT_OUTPUT = 0x0001;
const SELECT_OUTPUT = 0x00;
const INDEX = '0';

const SEND_KEY = 0x00;
const SELECT_KEY = 0x00;
const LAUNCH_URL = 0x01;
const MOVE_TO_LEVEL = 0x00;
const CURRENT_LEVEL = 0x0000;
const OFF = 0x00;
const ON_OFF_ATTRIBUTE = 0x0000;

const STATUS = '0';
const SUCCESS = 0;

const teardown: Closeable[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;
let tree: EndpointTree;

type Fields = Record<string, unknown>;

async function value(endpointId: number, clusterId: number, attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, endpointId, clusterId, [attributeId]), attributeId);
}

async function command(endpointId: number, clusterId: number, commandId: number, fields: Fields = {}): Promise<Fields> {
  const result = await rig.invoke(commissioned.nodeId, endpointId, clusterId, commandId, fields);
  expect(result.success, result.errorMessage).toBe(true);
  const { responseJson } = parseExact(result.payloadJson!) as { responseJson?: string };
  return responseJson === undefined ? {} : (parseExact(responseJson) as Fields);
}

const reportOn = (endpointId: number, clusterId: number, attributeId: number) => (frame: EmittedFrame): boolean =>
  frame.dataKind === REPORT
  && frame.payload['endpointId'] === endpointId
  && frame.payload['clusterId'] === clusterId
  && frame.payload['attributeId'] === attributeId;

async function setSpeakerLevel(level: number): Promise<void> {
  const mark = rig.frames.length;
  await command(SPEAKER_ENDPOINT, LEVEL_CONTROL, MOVE_TO_LEVEL, { '0': level, '1': 0, '2': 0, '3': 0 });
  await rig.waitForFrame(
    isReport(SPEAKER_ENDPOINT, LEVEL_CONTROL, CURRENT_LEVEL, JSON.stringify(level)), `speaker CurrentLevel ${level}`, mark,
  );
}

beforeAll(async () => {
  const device = await ChipDevice.start({ app: 'chip-tv-app' });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown);
  commissioned = await rig.commission(device);
  capture = new NodeCapture(rig, commissioned.nodeId);
  activity = await capture.activity();
  tree = await capture.tree(ROOT_ENDPOINT);
  const subscribed = await rig.subscribeAll(commissioned.nodeId);
  expect(subscribed.success, subscribed.errorMessage).toBe(true);
});

beforeEach(({ onTestFailed }) => {
  onTestFailed(() => capture.noteFailure());
});

afterAll(async () => {
  await closeAll(teardown);
  capture?.writeIfRequested('chip-tv-app', [ROOT_NODE_ENTRY, TV_ENTRY]);
}, 120_000);

describe('the SDK TV app, through the adapter handlers', () => {
  it('is a Casting Video Player with a Speaker and Content Apps, serving the clusters each requires (Device Library: Casting Video Player, Speaker, Content App)', async () => {
    const expected = new Map<number, string>([
      [PLAYER_ENDPOINT, 'CastingVideoPlayer'],
      [SPEAKER_ENDPOINT, 'Speaker'],
      ...CONTENT_APP_ENDPOINTS.map(endpoint => [endpoint, 'ContentApp'] as const),
    ]);
    for (const [endpointId, name] of expected) {
      const descriptor = tree.get(endpointId)!;
      const deviceType = specDeviceType(name).id;
      expect(deviceTypesIn(descriptor), `endpoint ${endpointId}`).toContain(deviceType);
      expect(serversIn(descriptor), `endpoint ${endpointId}`)
        .toEqual(expect.arrayContaining(requiredServersOf(deviceType, activity)));
    }
    const nodeTree = await capture.tree(PLAYER_ENDPOINT);
    for (const endpointId of [SPEAKER_ENDPOINT, ...CONTENT_APP_ENDPOINTS]) {
      for (const [id, descriptor] of await capture.tree(endpointId)) nodeTree.set(id, descriptor);
    }
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, tree.get(ROOT_ENDPOINT)!]]));
    await capture.record(TV_ENTRY, nodeTree);
  });

  it('answers a read of every attribute its clusters list, but for the SDK deviations (Core: Global Elements, AttributeList)', async () => {
    expect((await unreadableAttributes(rig, commissioned.nodeId, tree)).sort(),
      'the attributes the SDK example lists but fails to read; drop what the SDK fixes')
      .toEqual([...SDK_UNREADABLE_ATTRIBUTES].sort());
  });

  it('lists the mandatory global attributes in every AttributeList, but for the SDK deviations (Core: Global Elements)', async () => {
    const missing: string[] = [];
    for (const [endpointId, descriptor] of tree) {
      if (endpointId === ROOT_ENDPOINT) continue;
      for (const clusterId of serversIn(descriptor)) {
        const listed = await value(endpointId, clusterId, ATTRIBUTE_LIST) as number[];
        missing.push(...GLOBAL_ATTRIBUTES.filter(id => !listed.includes(id)).map(id => `${endpointId}/${clusterId}/${id}`));
      }
    }
    expect(missing.sort(), 'the global attributes the SDK example leaves out; drop what the SDK lists')
      .toEqual([...SDK_MISSING_GLOBALS].sort());
  });

  it('carries every FeatureMap as a 32-bit map, but for the clusters the controller decodes without their bits (Core: FeatureMap)', async () => {
    const undecoded: string[] = [];
    for (const [endpointId, descriptor] of tree) {
      for (const clusterId of serversIn(descriptor)) {
        const featureMap = valueOf(await rig.read(commissioned.nodeId, endpointId, clusterId), FEATURE_MAP);
        if (featureMap !== undefined && typeof featureMap !== 'number') undecoded.push(`${endpointId}/${clusterId}`);
      }
    }
    expect(undecoded.sort(), 'matter.js decodes the FeatureMap of a cluster outside its model as an empty object; drop what it fixes')
      .toEqual([...CONTROLLER_UNDECODED_FEATURE_MAPS].sort());
  });

  it('pauses, stops and plays with a Success response, and seeks within the media but not past it (Media Playback: Pause, StopPlayback, Play, Seek)', async () => {
    for (const [commandId, state] of [[PAUSE, PAUSED], [STOP, NOT_PLAYING], [PLAY, PLAYING]] as const) {
      expect((await command(PLAYER_ENDPOINT, MEDIA_PLAYBACK, commandId))[STATUS]).toBe(SUCCESS);
      expect(await value(PLAYER_ENDPOINT, MEDIA_PLAYBACK, CURRENT_STATE)).toBe(state);
    }
    expect((await command(PLAYER_ENDPOINT, MEDIA_PLAYBACK, SEEK, { '0': SEEK_POSITION_MS }))[STATUS]).toBe(SUCCESS);
    expect(BigInt((await value(PLAYER_ENDPOINT, MEDIA_PLAYBACK, SAMPLED_POSITION) as Fields)[POSITION] as bigint | number))
      .toBe(SEEK_POSITION_MS);
    expect((await command(PLAYER_ENDPOINT, MEDIA_PLAYBACK, SEEK, { '0': SEEK_BEYOND_MS }))[STATUS]).toBe(SEEK_OUT_OF_RANGE);
  });

  it('changes channel, target, input and output on command (Channel, Target Navigator, Media Input, Audio Output)', async () => {
    const channels = await value(PLAYER_ENDPOINT, CHANNEL, CHANNEL_LIST) as Fields[];
    const channel = channels.at(-1)!;
    await command(PLAYER_ENDPOINT, CHANNEL, CHANGE_CHANNEL_BY_NUMBER, { '0': channel[MAJOR], '1': channel[MINOR] });
    expect(await value(PLAYER_ENDPOINT, CHANNEL, CURRENT_CHANNEL)).toEqual(channel);

    const target = (await value(PLAYER_ENDPOINT, TARGET_NAVIGATOR, TARGET_LIST) as Fields[]).at(-1)![TARGET_IDENTIFIER];
    expect((await command(PLAYER_ENDPOINT, TARGET_NAVIGATOR, NAVIGATE_TARGET, { '0': target }))[STATUS]).toBe(SUCCESS);
    expect(await value(PLAYER_ENDPOINT, TARGET_NAVIGATOR, CURRENT_TARGET)).toBe(target);

    const input = (await value(PLAYER_ENDPOINT, MEDIA_INPUT, INPUT_LIST) as Fields[]).at(-1)![INDEX];
    await command(PLAYER_ENDPOINT, MEDIA_INPUT, SELECT_INPUT, { '0': input });
    expect(await value(PLAYER_ENDPOINT, MEDIA_INPUT, CURRENT_INPUT)).toBe(input);

    const output = (await value(PLAYER_ENDPOINT, AUDIO_OUTPUT, OUTPUT_LIST) as Fields[]).at(-1)![INDEX];
    await command(PLAYER_ENDPOINT, AUDIO_OUTPUT, SELECT_OUTPUT, { '0': output });
    expect(await value(PLAYER_ENDPOINT, AUDIO_OUTPUT, CURRENT_OUTPUT)).toBe(output);
  });

  it('reports none of those changes to a subscriber, an SDK deviation (Core: Subscribe; Media Playback, Channel, Target Navigator, Media Input, Audio Output)', async () => {
    const mark = rig.frames.length;
    await command(PLAYER_ENDPOINT, MEDIA_PLAYBACK, PAUSE);
    const channel = (await value(PLAYER_ENDPOINT, CHANNEL, CHANNEL_LIST) as Fields[])[0]!;
    await command(PLAYER_ENDPOINT, CHANNEL, CHANGE_CHANNEL_BY_NUMBER, { '0': channel[MAJOR], '1': channel[MINOR] });
    const target = (await value(PLAYER_ENDPOINT, TARGET_NAVIGATOR, TARGET_LIST) as Fields[])[0]![TARGET_IDENTIFIER];
    await command(PLAYER_ENDPOINT, TARGET_NAVIGATOR, NAVIGATE_TARGET, { '0': target });
    const input = (await value(PLAYER_ENDPOINT, MEDIA_INPUT, INPUT_LIST) as Fields[])[0]![INDEX];
    await command(PLAYER_ENDPOINT, MEDIA_INPUT, SELECT_INPUT, { '0': input });
    const output = (await value(PLAYER_ENDPOINT, AUDIO_OUTPUT, OUTPUT_LIST) as Fields[])[0]![INDEX];
    await command(PLAYER_ENDPOINT, AUDIO_OUTPUT, SELECT_OUTPUT, { '0': output });
    expect(await value(PLAYER_ENDPOINT, MEDIA_PLAYBACK, CURRENT_STATE)).toBe(PAUSED);

    await setSpeakerLevel(60);
    const unreported = [
      reportOn(PLAYER_ENDPOINT, MEDIA_PLAYBACK, CURRENT_STATE),
      reportOn(PLAYER_ENDPOINT, CHANNEL, CURRENT_CHANNEL),
      reportOn(PLAYER_ENDPOINT, TARGET_NAVIGATOR, CURRENT_TARGET),
      reportOn(PLAYER_ENDPOINT, MEDIA_INPUT, CURRENT_INPUT),
      reportOn(PLAYER_ENDPOINT, AUDIO_OUTPUT, CURRENT_OUTPUT),
    ].filter(reported => !rig.frames.slice(mark).some(reported));
    expect(unreported, 'the SDK now reports these changes; wait for the reports instead').toHaveLength(5);
  });

  it('refuses to navigate to an unknown target (Target Navigator: TargetNotFound)', async () => {
    expect((await command(PLAYER_ENDPOINT, TARGET_NAVIGATOR, NAVIGATE_TARGET, { '0': UNKNOWN_TARGET }))[STATUS])
      .toBe(TARGET_NOT_FOUND);
  });

  it('takes a key and a URL to launch with a Success response (Keypad Input: SendKey; Content Launcher: LaunchURL)', async () => {
    expect((await command(PLAYER_ENDPOINT, KEYPAD_INPUT, SEND_KEY, { '0': SELECT_KEY }))[STATUS]).toBe(SUCCESS);
    expect((await command(PLAYER_ENDPOINT, CONTENT_LAUNCHER, LAUNCH_URL, { '0': 'https://example.com' }))[STATUS]).toBe(SUCCESS);
  });

  it('sets the speaker level and turns the speaker off, reporting both (Speaker: Level Control, On/Off)', async () => {
    await setSpeakerLevel(50);
    const mark = rig.frames.length;
    await command(SPEAKER_ENDPOINT, ON_OFF, OFF);
    await rig.waitForFrame(isReport(SPEAKER_ENDPOINT, ON_OFF, ON_OFF_ATTRIBUTE, 'false'), 'speaker OnOff false', mark);
  });

  it('serves clusters the pinned specification model does not define yet', () => {
    for (const [endpointId, clusterId] of CLUSTERS_OUTSIDE_THE_MODEL) {
      expect(serversIn(tree.get(endpointId)!)).toContain(clusterId);
      expect(Matter.clusters(clusterId), `the model now defines cluster ${clusterId}; check it against the model`).toBeUndefined();
    }
  });
});
