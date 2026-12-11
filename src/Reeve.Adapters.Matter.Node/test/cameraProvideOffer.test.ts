import { describe, expect, it } from 'vitest';

import type { MatterController } from '../src/matter/MatterController.js';
import type { MatterCommandHandler } from '../src/session/MatterSessionOwner.js';
import type { CameraSignalling, TrackedSession } from '../src/matter/webrtcRequestor.js';
import { createCameraProvideOfferHandler } from '../src/session/handlers/cameraProvideOffer.js';

const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;
const PROVIDE_OFFER = 0x02;

type Invocation = {
  nodeId: bigint;
  endpointId: number;
  clusterId: number;
  commandId: number;
  fields: Record<string, unknown>;
};

function controllerThat(
  answer: () => { response: unknown; statuses: { status: string }[] },
): { controller: MatterController; calls: Invocation[] } {
  const calls: Invocation[] = [];
  const controller = {
    invokeCommand: async (
      nodeId: bigint,
      endpointId: number,
      clusterId: number,
      commandId: number,
      fields: Record<string, unknown>,
    ) => {
      calls.push({ nodeId, endpointId, clusterId, commandId, fields });
      return answer();
    },
  } as unknown as MatterController;
  return { controller, calls };
}

function signallingAt(endpoint: number | undefined): {
  signalling: CameraSignalling;
  tracked: TrackedSession[];
  inFlight: { peerNodeId: bigint; settled: boolean; trackedBeforeSettling: number }[];
} {
  const tracked: TrackedSession[] = [];
  const inFlight: { peerNodeId: bigint; settled: boolean; trackedBeforeSettling: number }[] = [];
  return {
    tracked,
    inFlight,
    signalling: {
      requestorEndpoint: () => endpoint,
      offerInFlight: peerNodeId => {
        const entry = { peerNodeId, settled: false, trackedBeforeSettling: 0 };
        inFlight.push(entry);
        return () => {
          entry.settled = true;
          entry.trackedBeforeSettling = tracked.length;
        };
      },
      trackSession: async session => {
        tracked.push(session);
      },
    },
  };
}

const accepted = () => ({ response: { '0': 42 }, statuses: [{ status: 'SUCCESS' }] });

const OFFER_SDP = 'v=0\r\no=- 1 1 IN IP4 0.0.0.0\r\n';

function frame(payload: Record<string, unknown>) {
  return {
    correlationId: 'c-1',
    kind: 'matter.camera.provide-offer',
    payloadJson: JSON.stringify({ correlationId: 'c-1', ...payload }),
  } as never;
}

const request = (extra: Record<string, unknown> = {}) =>
  frame({ nodeId: '7', endpointId: 1, sdp: OFFER_SDP, videoStreamId: 3, ...extra });

const invoker =
  (handler: MatterCommandHandler) =>
  (command: Parameters<MatterCommandHandler>[0]) =>
    Promise.resolve(handler(command, new AbortController().signal));

describe('camera provide-offer', () => {
  it('hands the sdp to the camera provider cluster', async () => {
    const { controller, calls } = controllerThat(accepted);
    const { signalling } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    await handle(request());

    expect(calls).toHaveLength(1);
    expect(calls[0]!.clusterId).toBe(WEB_RTC_TRANSPORT_PROVIDER);
    expect(calls[0]!.commandId).toBe(PROVIDE_OFFER);
    expect(calls[0]!.fields['1']).toBe(OFFER_SDP);
  });

  it('asks for a new session rather than naming one', async () => {
    const { controller, calls } = controllerThat(accepted);
    const { signalling } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    await handle(request());

    expect(calls[0]!.fields['0']).toBeNull();
  });

  it('names the endpoint the camera has to answer on', async () => {
    const { controller, calls } = controllerThat(accepted);
    const { signalling } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    await handle(request());

    expect(calls[0]!.fields['3']).toBe(4);
  });

  it('carries the relays and the policy the host chose', async () => {
    const { controller, calls } = controllerThat(accepted);
    const { signalling } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    await handle(
      request({
        iceServers: [{ urls: ['turn:relay.invalid:3478'], username: 'who', credential: 'secret' }],
        iceTransportPolicy: 'relay',
      }),
    );

    expect(calls[0]!.fields['6']).toEqual([
      { '0': ['turn:relay.invalid:3478'], '1': 'who', '2': 'secret' },
    ]);
    expect(calls[0]!.fields['7']).toBe('relay');
  });

  it('leaves the relay fields off when the host named none', async () => {
    const { controller, calls } = controllerThat(accepted);
    const { signalling } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    await handle(request());

    expect(calls[0]!.fields).not.toHaveProperty('6');
    expect(calls[0]!.fields).not.toHaveProperty('7');
  });

  it('registers the session before it answers', async () => {
    const { controller } = controllerThat(accepted);
    const { signalling, tracked } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    const response = await handle(request());

    expect(tracked).toHaveLength(1);
    expect(tracked[0]!.id).toBe(42);
    expect(tracked[0]!.peerNodeId).toBe(7n);
    expect(tracked[0]!.videoStreams).toEqual([3]);
    expect(JSON.parse(response.payloadJson!).webRtcSessionId).toBe(42);
  });

  it('sends nothing when no callback endpoint is installed', async () => {
    const { controller, calls } = controllerThat(accepted);
    const { signalling } = signallingAt(undefined);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    const response = await handle(request());

    expect(calls).toEqual([]);
    expect(response.success).toBe(false);
  });

  it('sends nothing when no stream is named', async () => {
    const { controller, calls } = controllerThat(accepted);
    const { signalling } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    const response = await handle(frame({ nodeId: '7', endpointId: 1, sdp: OFFER_SDP }));

    expect(calls).toEqual([]);
    expect(response.success).toBe(false);
  });

  it('reports the camera turning the offer down', async () => {
    const { controller } = controllerThat(() => ({
      response: undefined,
      statuses: [{ status: 'RESOURCE_EXHAUSTED' }],
    }));
    const { signalling, tracked } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    const response = await handle(request());

    expect(response.success).toBe(false);
    expect(response.errorMessage).toContain('RESOURCE_EXHAUSTED');
    expect(tracked).toEqual([]);
  });

  it('holds the camera’s signals from the moment it offers until the session is registered, because the Answer can overtake the response', async () => {
    const { controller } = controllerThat(accepted);
    const { signalling, inFlight } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    await handle(request());

    expect(inFlight).toEqual([{ peerNodeId: 7n, settled: true, trackedBeforeSettling: 1 }]);
  });

  it('releases the camera’s signals when the offer fails too', async () => {
    const { controller } = controllerThat(() => {
      throw new Error('the camera went away');
    });
    const { signalling, inFlight } = signallingAt(4);
    const handle = invoker(createCameraProvideOfferHandler(() => controller, () => signalling));

    const response = await handle(request());

    expect(response.success).toBe(false);
    expect(inFlight).toEqual([{ peerNodeId: 7n, settled: true, trackedBeforeSettling: 0 }]);
  });
});
