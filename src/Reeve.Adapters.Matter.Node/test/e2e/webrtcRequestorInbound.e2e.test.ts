import { Environment, Seconds } from '@matter/main';
import { afterAll, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import {
  cameraSignalling,
  inboundSignals,
  installWebRtcRequestor,
  type CameraSignalArrival,
} from '../../src/matter/webrtcRequestor.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.webrtcRequestorInbound;
const PORT = 0;

const WEB_RTC_TRANSPORT_REQUESTOR = 0x0554;
const OFFER = 0x00;
const ANSWER = 0x01;
const END = 0x03;

const SDP = 'v=0\r\no=- 0 0 IN IP4 0.0.0.0\r\ns=-\r\nt=0 0\r\n';

const teardown: Closeable[] = [];

const forwarded: CameraSignalArrival[] = [];
const arrivalWaiters = new Set<() => void>();

let overtakingAttempts = 0;

async function arrived(command: string, sessionId: number): Promise<void> {
  while (!inboundSignals().some(entry => entry.command === command && entry.sessionId === sessionId)) {
    await new Promise<void>(resolve => {
      const wake = (): void => {
        arrivalWaiters.delete(wake);
        resolve();
      };
      arrivalWaiters.add(wake);
    });
  }
}

afterAll(async () => {
  await closeAll(teardown);
}, 150_000);

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

async function commissionedPair() {
  const ourEnv = new Environment('ours', Environment.default);
  ourEnv.vars.set('storage.path', scratch('ours'));
  const discriminator = nextDiscriminator(SLOT);
  const ours = await createControllerNode({
    environment: ourEnv,
    port: PORT,
    acceptsInboundSessions: true,
    commissioning: { passcode: PASSCODE, discriminator },
    log: () => {},
  });
  const requestorEndpoint = await installWebRtcRequestor({
    node: ours,
    log: () => {
      for (const wake of arrivalWaiters) wake();
    },
    onSignal: signal => forwarded.push(signal),
  });
  await ours.start();
  teardown.push({ what: 'our controller node', close: () => ours.close() });

  const peerEnv = new Environment('peer', Environment.default);
  peerEnv.vars.set('storage.path', scratch('peer'));
  const peerNode = await createControllerNode({ environment: peerEnv, port: PORT, log: () => {} });
  await peerNode.start();
  teardown.push({ what: 'the stand-in camera', close: () => peerNode.close() });

  const peer = await peerNode.peers.commission({
    passcode: PASSCODE,
    longDiscriminator: discriminator,
    timeout: Seconds(60),
  });

  return {
    camera: new MatterController({ node: peerNode, log: () => {} }),
    nodeId: BigInt(peer.peerAddress!.nodeId),
    requestorEndpoint,
  };
}

type Pair = Awaited<ReturnType<typeof commissionedPair>>;
let pair: Pair | undefined;
let pairing: Promise<Pair> | undefined;

beforeEach(async () => {
  pairing ??= commissionedPair().catch((error: unknown) => {
    pairing = undefined;
    throw error;
  });
  pair = await pairing;
});

function commissioned(): NonNullable<typeof pair> {
  if (pair === undefined) throw new Error('the commissioned pair was never built');
  return pair;
}

async function signal(commandId: number, args: Record<string, unknown>): Promise<boolean> {
  const { camera, nodeId, requestorEndpoint } = commissioned();
  try {
    const result = await camera.invokeCommand(
      nodeId,
      requestorEndpoint!,
      WEB_RTC_TRANSPORT_REQUESTOR,
      commandId,
      args,
      undefined,
    );
    return result.statuses.every(s => s.status === 'SUCCESS');
  } catch {
    return false;
  }
}

async function cameraNodeId(): Promise<bigint> {
  await signal(OFFER, { '0': 99, '1': SDP });
  const caller = inboundSignals().at(-1)?.peerNodeId;
  expect(caller, 'the probe Offer reached the endpoint').toBeDefined();
  return BigInt(caller!);
}

describe('the WebRTC callback endpoint, invoked by a remote fabric member', () => {
  it('reports the endpoint number a camera has to be told to call back on', () => {
    expect(commissioned().requestorEndpoint).toBeTypeOf('number');
    expect(commissioned().requestorEndpoint).toBeGreaterThan(0);
  });

  it('records an inbound Offer even though the session is unknown and the command is refused', async () => {
    const before = inboundSignals().length;

    const accepted = await signal(OFFER, { '0': 7, '1': SDP });
    expect(accepted).toBe(false);

    const seen = inboundSignals().slice(before);
    expect(seen.map(s => s.command)).toContain('offer');
    expect(seen.find(s => s.command === 'offer')?.sessionId).toBe(7);
  });

  it('records the other signalling commands too, not just Offer', async () => {
    const before = inboundSignals().length;

    await signal(END, { '0': 9, '1': 0 });

    const seen = inboundSignals().slice(before);
    expect(seen.map(s => s.command)).toContain('end');
    expect(seen.find(s => s.command === 'end')?.sessionId).toBe(9);
  });

  it('ACCEPTS an Offer once the session is registered, which is the whole of the SolicitOffer contract', async () => {
    const caller = await cameraNodeId();

    await cameraSignalling().trackSession({
      id: 5,
      peerNodeId: caller,
      peerEndpointId: 1,
      streamUsage: 3,
      videoStreams: [1],
    });

    const before = forwarded.length;
    expect(await signal(OFFER, { '0': 5, '1': SDP })).toBe(true);
    expect(forwarded.slice(before).map(s => s.sessionId), 'the accepted offer reaches the plugin')
      .toEqual([5]);
  });

  it('accepts an Answer that overtakes the response to our offer, once that offer registers its session', async () => {
    const caller = await cameraNodeId();
    overtakingAttempts += 1;
    const sessionId = 30 + overtakingAttempts;
    const before = forwarded.length;
    const settle = cameraSignalling().offerInFlight(caller);

    const answering = signal(ANSWER, { '0': sessionId, '1': SDP });
    try {
      await arrived('answer', sessionId);
      await cameraSignalling().trackSession({
        id: sessionId,
        peerNodeId: caller,
        peerEndpointId: 1,
        streamUsage: 3,
        videoStreams: [1],
      });
    } finally {
      settle();
    }

    expect(await answering, 'the held Answer is accepted on the wire').toBe(true);
    expect(forwarded.slice(before).map(s => [s.command, s.sessionId])).toEqual([['answer', sessionId]]);
  });

  it('forwards NOTHING for a session the invoking node does not own, though it still records the try', async () => {
    const owner = (await cameraNodeId()) + 1n;
    await cameraSignalling().trackSession({
      id: 21,
      peerNodeId: owner,
      peerEndpointId: 1,
      streamUsage: 3,
      videoStreams: [1],
    });
    const before = forwarded.length;

    expect(await signal(OFFER, { '0': 21, '1': SDP }), 'the invoke is refused on the wire').toBe(false);

    expect(forwarded.slice(before)).toEqual([]);
    expect(inboundSignals().at(-1)?.sessionId, 'the attempt is still diagnosable').toBe(21);
  });

  it('timestamps each arrival, so a callback that came while nobody watched is still datable', async () => {
    await signal(OFFER, { '0': 11, '1': SDP });
    const seen = inboundSignals();
    expect(seen.length).toBeGreaterThan(0);
    for (const entry of seen) {
      expect(Number.isNaN(Date.parse(entry.atUtc))).toBe(false);
    }
  });
});
