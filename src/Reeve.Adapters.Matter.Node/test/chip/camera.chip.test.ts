import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { fabricExposesWebRtcProvider } from '../../src/matter/inboundSessions.js';
import { MatterDataKind } from '../../src/protocol/matterSessionFrames.js';
import { closeAll, type Closeable } from '../e2e/teardown.js';

import { AdapterRig, type Commissioned, type EmittedFrame, parseExact } from './AdapterRig.js';
import { ChipDevice } from './ChipDevice.js';
import {
  NodeCapture,
  ROOT_ENDPOINT,
  type EndpointTree,
  type NodeActivity,
  controllerNodeIds,
  deviceTypesIn,
  requiredServersOf,
  serversIn,
  specDeviceType,
  unreadableAttributes,
  valueOf,
} from './nodeModel.js';
import { WebRtcViewer, type Candidate } from './WebRtcViewer.js';

const CAMERA_ENDPOINT = 1;
const ROOT_NODE_ENTRY = 'root-node';
const CAMERA_ENTRY = 'camera';

const IDENTIFY = 0x0003;
const CAMERA_AV_STREAM_MANAGEMENT = 0x0551;
const CAMERA_AV_SETTINGS_USER_LEVEL_MANAGEMENT = 0x0552;
const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;
const CLUSTER_OUTSIDE_THE_MODEL = 0x0557;
const VENDOR_CLUSTER = 0xfff1fc06;

const FEATURE_MAP = 0xfffc;
const CLUSTER_REVISION = 0xfffd;
const ATTRIBUTE_LIST = 0xfffb;
const GLOBAL_ATTRIBUTES = [CLUSTER_REVISION, FEATURE_MAP, 0xfff8, 0xfff9, ATTRIBUTE_LIST];

const SDK_UNREADABLE_ATTRIBUTES = [
  ...[0x0000, 0x0001, FEATURE_MAP, CLUSTER_REVISION].map(id => `${CAMERA_ENDPOINT}/${IDENTIFY}/${id}`),
  `${CAMERA_ENDPOINT}/${CAMERA_AV_SETTINGS_USER_LEVEL_MANAGEMENT}/${CLUSTER_REVISION}`,
];
const CONTROLLER_UNDECODED_FEATURE_MAPS = [`${ROOT_ENDPOINT}/${VENDOR_CLUSTER}`, `${CAMERA_ENDPOINT}/${CLUSTER_OUTSIDE_THE_MODEL}`];
const SDK_CANDIDATE_LINE_PREFIX = 'a=';
const CANDIDATE_ATTRIBUTE = /^candidate:\S+ \d+ \S+ \d+ \S+ \d+ typ \S+/;

const WATERMARK = 1 << 6;
const ON_SCREEN_DISPLAY = 1 << 7;
const MAX_ENCODED_PIXEL_RATE = 1;
const RATE_DISTORTION_TRADE_OFF_POINTS = 5;
const MICROPHONE_CAPABILITIES = 7;
const ALLOCATED_VIDEO_STREAMS = 15;
const ALLOCATED_AUDIO_STREAMS = 16;
const AUDIO_STREAM_ALLOCATE = 0x00;
const VIDEO_STREAM_ALLOCATE = 0x03;
const STREAM_ID = '0';
const VIDEO_REFERENCE_COUNT = '12';
const AUDIO_REFERENCE_COUNT = '7';

const CURRENT_SESSIONS = 0x0000;
const SESSION_ID = '0';
const SESSION_PEER_NODE = '1';
const SESSION_PEER_ENDPOINT = '2';
const SESSION_STREAM_USAGE = '3';
const SESSION_VIDEO_STREAM = '4';
const SESSION_AUDIO_STREAM = '5';
const SESSION_VIDEO_STREAMS = '7';
const SESSION_AUDIO_STREAMS = '8';

const LIVE_VIEW = 3;
const H264 = 0;
const OPUS = 0;
const KEY_FRAME_INTERVAL_MS = 4_000;
const AUDIO_BIT_RATE = 64_000;
const UNALLOCATED_STREAM = 0xfffe;
const PACKETS = 50;

const teardown: Closeable[] = [];
const viewers: WebRtcViewer[] = [];
let rig: AdapterRig;
let commissioned: Commissioned;
let capture: NodeCapture;
let activity: NodeActivity;
let tree: EndpointTree;
let exposedBeforeCommissioning: boolean;

type Fields = Record<string, unknown>;

async function value(endpointId: number, clusterId: number, attributeId: number): Promise<unknown> {
  return valueOf(await rig.read(commissioned.nodeId, endpointId, clusterId, [attributeId]), attributeId);
}

async function allocate(commandId: number, fields: Fields): Promise<number> {
  const result = await rig.invoke(commissioned.nodeId, CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, commandId, fields);
  expect(result.success, result.errorMessage).toBe(true);
  const { responseJson } = parseExact(result.payloadJson!) as { responseJson: string };
  return (parseExact(responseJson) as Fields)[STREAM_ID] as number;
}

async function liveViewVideoRequest(): Promise<Fields> {
  const [point] = await value(CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, RATE_DISTORTION_TRADE_OFF_POINTS) as Fields[];
  const resolution = point!['1'] as Fields;
  const pixels = (resolution['0'] as number) * (resolution['1'] as number);
  const pixelRate = await value(CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, MAX_ENCODED_PIXEL_RATE) as number;
  const maxFrameRate = Math.min(120, Math.floor(pixelRate / pixels));
  return {
    '0': LIVE_VIEW, '1': point!['0'], '2': Math.min(30, maxFrameRate), '3': maxFrameRate, '4': resolution, '5': resolution,
    '6': point!['2'], '7': point!['2'], '8': KEY_FRAME_INTERVAL_MS,
  };
}

async function liveViewAudioRequest(): Promise<Fields> {
  const microphone = await value(CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, MICROPHONE_CAPABILITIES) as Fields;
  return {
    '0': LIVE_VIEW, '1': OPUS, '2': 1, '3': Math.max(...(microphone['2'] as number[])), '4': AUDIO_BIT_RATE,
    '5': Math.min(...(microphone['3'] as number[])),
  };
}

const isSignal = (command: string, sessionId: number) => (frame: EmittedFrame): boolean =>
  frame.dataKind === MatterDataKind.CameraSignal && frame.payload['command'] === command
  && frame.payload['sessionId'] === sessionId;

function mediaSection(sdp: string, kind: 'video' | 'audio'): string {
  const sections = sdp.split(/\r\n(?=m=)/);
  const section = sections.find(part => part.startsWith(`m=${kind} `));
  expect(section, `the answer carries a ${kind} section`).toBeDefined();
  return section!;
}

function relayCandidates(sessionId: number, viewer: WebRtcViewer): { lines: string[]; stop: () => Promise<void> } {
  const lines: string[] = [];
  let tail = Promise.resolve();
  const stop = rig.onFrame(frame => {
    if (!isSignal('iceCandidates', sessionId)(frame)) return;
    for (const candidate of frame.payload['candidates'] as Candidate[]) {
      lines.push(candidate.candidate);
      const attribute = candidate.candidate.startsWith(SDK_CANDIDATE_LINE_PREFIX)
        ? candidate.candidate.slice(SDK_CANDIDATE_LINE_PREFIX.length)
        : candidate.candidate;
      tail = tail.then(() => viewer.addCandidate({ ...candidate, candidate: attribute }));
    }
  });
  return {
    lines,
    stop: async () => {
      stop();
      await tail;
    },
  };
}

const streamsOf = (session: Fields, list: string, single: string): unknown =>
  session[list] ?? (session[single] === undefined || session[single] === null ? [] : [session[single]]);

async function openViewer(): Promise<WebRtcViewer> {
  const viewer = new WebRtcViewer();
  viewers.push(viewer);
  return viewer;
}

async function sessions(): Promise<Fields[]> {
  return await value(CAMERA_ENDPOINT, WEB_RTC_TRANSPORT_PROVIDER, CURRENT_SESSIONS) as Fields[];
}

async function referenceCounts(videoStreamId: number, audioStreamId: number): Promise<[unknown, unknown]> {
  const video = (await value(CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, ALLOCATED_VIDEO_STREAMS) as Fields[])
    .find(stream => stream[STREAM_ID] === videoStreamId);
  const audio = (await value(CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, ALLOCATED_AUDIO_STREAMS) as Fields[])
    .find(stream => stream[STREAM_ID] === audioStreamId);
  return [video?.[VIDEO_REFERENCE_COUNT], audio?.[AUDIO_REFERENCE_COUNT]];
}

let videoStreamId: number;
let audioStreamId: number;

async function streams(): Promise<{ videoStreamId: number; audioStreamId: number }> {
  if (videoStreamId === undefined) {
    const featureMap = await value(CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, FEATURE_MAP) as number;
    videoStreamId = await allocate(VIDEO_STREAM_ALLOCATE, {
      ...await liveViewVideoRequest(),
      ...((featureMap & WATERMARK) === 0 ? {} : { '9': false }),
      ...((featureMap & ON_SCREEN_DISPLAY) === 0 ? {} : { '10': false }),
    });
    audioStreamId = await allocate(AUDIO_STREAM_ALLOCATE, await liveViewAudioRequest());
  }
  return { videoStreamId, audioStreamId };
}

beforeAll(async () => {
  const device = await ChipDevice.start({
    app: 'chip-camera-app',
    args: ['--camera-test-videosrc', '--camera-test-audiosrc'],
  });
  teardown.push({ what: `the CHIP device ${device.container}`, close: () => device.remove() });
  rig = await AdapterRig.start(teardown, { acceptsInboundSessions: true });
  teardown.push({ what: 'the WebRTC viewers', close: async () => { await Promise.all(viewers.map(viewer => viewer.close())); } });
  exposedBeforeCommissioning = fabricExposesWebRtcProvider(rig.node.peers);
  commissioned = await rig.commission(device);
  capture = new NodeCapture(rig, commissioned.nodeId);
  activity = await capture.activity();
  tree = await capture.tree(ROOT_ENDPOINT);
});

beforeEach(({ onTestFailed }) => {
  onTestFailed(() => capture.noteFailure());
});

afterAll(async () => {
  await closeAll(teardown);
  capture?.writeIfRequested('chip-camera-app', [ROOT_NODE_ENTRY, CAMERA_ENTRY]);
}, 120_000);

describe('the SDK camera app, through the adapter handlers', () => {
  it('is a Camera serving the clusters its device type requires (Device Library: Camera)', async () => {
    const camera = specDeviceType('Camera').id;
    expect(deviceTypesIn(tree.get(CAMERA_ENDPOINT)!)).toContain(camera);
    expect(serversIn(tree.get(CAMERA_ENDPOINT)!)).toEqual(expect.arrayContaining(requiredServersOf(camera, activity)));
    await capture.record(ROOT_NODE_ENTRY, new Map([[ROOT_ENDPOINT, tree.get(ROOT_ENDPOINT)!]]));
    await capture.record(CAMERA_ENTRY, await capture.tree(CAMERA_ENDPOINT));
  });

  it('answers a read of every attribute its clusters list, but for the SDK deviations (Core: Global Elements, AttributeList)', async () => {
    expect((await unreadableAttributes(rig, commissioned.nodeId, tree)).sort(),
      'the attributes the SDK example lists but fails to read; drop what the SDK fixes')
      .toEqual([...SDK_UNREADABLE_ATTRIBUTES].sort());
  });

  it('lists the mandatory global attributes in every AttributeList (Core: Global Elements)', async () => {
    const missing: string[] = [];
    for (const clusterId of serversIn(tree.get(CAMERA_ENDPOINT)!)) {
      const listed = await value(CAMERA_ENDPOINT, clusterId, ATTRIBUTE_LIST) as number[];
      missing.push(...GLOBAL_ATTRIBUTES.filter(id => !listed.includes(id)).map(id => `${CAMERA_ENDPOINT}/${clusterId}/${id}`));
    }
    expect(missing).toEqual([]);
  });

  it('carries every FeatureMap as a 32-bit map, but for the cluster the controller decodes without its bits (Core: FeatureMap)', async () => {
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

  it('is seen by the fabric predicate behind the inbound listener once it joins (WebRTC Transport Provider)', () => {
    expect(exposedBeforeCommissioning).toBe(false);
    expect(fabricExposesWebRtcProvider(rig.node.peers)).toBe(true);
  });

  it('refuses a video stream allocation that leaves out the watermark and on-screen display settings its features make mandatory (Camera AV Stream Management: VideoStreamAllocate)', async () => {
    const featureMap = await value(CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, FEATURE_MAP) as number;
    expect(featureMap & (WATERMARK | ON_SCREEN_DISPLAY)).toBe(WATERMARK | ON_SCREEN_DISPLAY);
    const result = await rig.invoke(commissioned.nodeId, CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT,
      VIDEO_STREAM_ALLOCATE, await liveViewVideoRequest());
    expect(result.success).toBe(false);
    expect(result.errorMessage).toMatch(/INVALID_COMMAND/);
  });

  it('allocates a live view video and audio stream from its published capabilities and lists them unreferenced (VideoStreamAllocate, AudioStreamAllocate, AllocatedVideoStreams, AllocatedAudioStreams)', async () => {
    const allocated = await streams();
    const video = (await value(CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, ALLOCATED_VIDEO_STREAMS) as Fields[])
      .find(stream => stream[STREAM_ID] === allocated.videoStreamId);
    expect(video).toMatchObject({ '1': LIVE_VIEW, '2': H264, [VIDEO_REFERENCE_COUNT]: 0 });
    const audio = (await value(CAMERA_ENDPOINT, CAMERA_AV_STREAM_MANAGEMENT, ALLOCATED_AUDIO_STREAMS) as Fields[])
      .find(stream => stream[STREAM_ID] === allocated.audioStreamId);
    expect(audio).toMatchObject({ '1': LIVE_VIEW, '2': OPUS, [AUDIO_REFERENCE_COUNT]: 0 });
  });

  it('refuses an offer naming a video stream it never allocated (WebRTC Transport Provider: ProvideOffer)', async () => {
    const { audioStreamId: audio } = await streams();
    const viewer = await openViewer();
    const result = await rig.provideOffer({
      nodeId: commissioned.nodeId, endpointId: CAMERA_ENDPOINT, sdp: await viewer.offerWithCandidates(),
      streamUsage: LIVE_VIEW, videoStreamId: UNALLOCATED_STREAM, audioStreamId: audio,
    });
    expect(result.success).toBe(false);
    expect(result.errorMessage).toMatch(/DYNAMIC_CONSTRAINT_ERROR/);
    expect(await sessions()).toEqual([]);
  });

  it('answers an offer through the requestor endpoint and streams H264 video and Opus audio to the viewer, until EndSession (ProvideOffer, Answer, EndSession)', async () => {
    const allocated = await streams();
    const viewer = await openViewer();
    const mark = rig.frames.length;
    const offered = await rig.provideOffer({
      nodeId: commissioned.nodeId, endpointId: CAMERA_ENDPOINT, sdp: await viewer.offerWithCandidates(),
      streamUsage: LIVE_VIEW, ...allocated,
    });
    expect(offered.success, offered.errorMessage).toBe(true);
    const sessionId = (parseExact(offered.payloadJson!) as Fields)['webRtcSessionId'] as number;
    const relay = relayCandidates(sessionId, viewer);

    const answer = await rig.waitForFrame(isSignal('answer', sessionId), 'the camera Answer', mark);
    expect(answer.payload['peerNodeId']).toBe(String(commissioned.nodeId));
    const sdp = answer.payload['sdp'] as string;
    expect(mediaSection(sdp, 'video')).toMatch(/a=sendonly[\s\S]*a=rtpmap:\d+ H264\/90000|a=rtpmap:\d+ H264\/90000[\s\S]*a=sendonly/);
    expect(mediaSection(sdp, 'audio')).toMatch(/a=rtpmap:\d+ opus\/48000/i);
    await viewer.accept(sdp);
    await viewer.receives('video', PACKETS);
    await viewer.receives('audio', PACKETS);
    await relay.stop();

    const controllers = await controllerNodeIds(rig, commissioned.nodeId);
    const [session] = (await sessions()).filter(entry => entry[SESSION_ID] === sessionId);
    expect(controllers).toContain(BigInt(session![SESSION_PEER_NODE] as number | bigint));
    expect(session).toMatchObject({
      [SESSION_PEER_ENDPOINT]: rig.node.parts.get('webrtc-requestor')!.number,
      [SESSION_STREAM_USAGE]: LIVE_VIEW,
    });
    expect(streamsOf(session!, SESSION_VIDEO_STREAMS, SESSION_VIDEO_STREAM)).toEqual([allocated.videoStreamId]);
    expect(streamsOf(session!, SESSION_AUDIO_STREAMS, SESSION_AUDIO_STREAM)).toEqual([allocated.audioStreamId]);
    expect(await referenceCounts(allocated.videoStreamId, allocated.audioStreamId)).toEqual([1, 1]);

    const ended = await rig.endSession({
      nodeId: commissioned.nodeId, endpointId: CAMERA_ENDPOINT, webRtcSessionId: sessionId, reason: 'userHangup',
    });
    expect(ended.success, ended.errorMessage).toBe(true);
    expect((await sessions()).filter(entry => entry[SESSION_ID] === sessionId)).toEqual([]);
    expect(await referenceCounts(allocated.videoStreamId, allocated.audioStreamId)).toEqual([0, 0]);
  });

  it('streams when the viewer trickles its candidates after the offer, and trickles its own, but as SDP attribute lines (ProvideOffer, ProvideICECandidates, ICECandidates; RFC 8839: candidate-attribute)', async () => {
    const allocated = await streams();
    const viewer = await openViewer();
    const { sdp: offer, candidates } = await viewer.offerToTrickle();
    expect(offer).not.toMatch(/a=candidate:/);
    const mark = rig.frames.length;
    const offered = await rig.provideOffer({
      nodeId: commissioned.nodeId, endpointId: CAMERA_ENDPOINT, sdp: offer, streamUsage: LIVE_VIEW, ...allocated,
    });
    expect(offered.success, offered.errorMessage).toBe(true);
    const sessionId = (parseExact(offered.payloadJson!) as Fields)['webRtcSessionId'] as number;
    const relay = relayCandidates(sessionId, viewer);

    const answer = await rig.waitForFrame(isSignal('answer', sessionId), 'the camera Answer', mark);
    await viewer.accept(answer.payload['sdp'] as string);
    const trickled = await rig.provideIceCandidates({
      nodeId: commissioned.nodeId, endpointId: CAMERA_ENDPOINT, webRtcSessionId: sessionId, candidates: await candidates(),
    });
    expect(trickled.success, trickled.errorMessage).toBe(true);
    await rig.waitForFrame(isSignal('iceCandidates', sessionId), 'the camera ICECandidates', mark);
    await viewer.receives('video', PACKETS);
    await relay.stop();

    expect(relay.lines.length).toBeGreaterThan(0);
    for (const line of relay.lines) {
      expect(line.startsWith(SDK_CANDIDATE_LINE_PREFIX),
        'the SDK sends an SDP attribute line where RFC 8839 names the candidate-attribute; set the prefix to empty once it is fixed')
        .toBe(true);
      expect(line.slice(SDK_CANDIDATE_LINE_PREFIX.length)).toMatch(CANDIDATE_ATTRIBUTE);
    }

    const ended = await rig.endSession({
      nodeId: commissioned.nodeId, endpointId: CAMERA_ENDPOINT, webRtcSessionId: sessionId, reason: 'userHangup',
    });
    expect(ended.success, ended.errorMessage).toBe(true);
  });

  it('refuses candidates and an end for a session it does not hold (ProvideICECandidates, EndSession)', async () => {
    const unknown = 0xfff0;
    const trickled = await rig.provideIceCandidates({
      nodeId: commissioned.nodeId, endpointId: CAMERA_ENDPOINT, webRtcSessionId: unknown,
      candidates: [{ candidate: 'candidate:1 1 udp 2130706431 127.0.0.1 9 typ host', sdpMid: '0', sdpMLineIndex: 0 }],
    });
    expect(trickled.success).toBe(false);
    expect(trickled.errorMessage).toMatch(/NOT_FOUND/);
    const ended = await rig.endSession({
      nodeId: commissioned.nodeId, endpointId: CAMERA_ENDPOINT, webRtcSessionId: unknown, reason: 'userHangup',
    });
    expect(ended.success).toBe(false);
    expect(ended.errorMessage).toMatch(/NOT_FOUND/);
  });
});
