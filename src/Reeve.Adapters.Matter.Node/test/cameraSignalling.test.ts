import { describe, expect, it } from 'vitest';
import { MatterModel } from '@matter/model';

import type { MatterController } from '../src/matter/MatterController.js';
import type { MatterCommandHandler } from '../src/session/MatterSessionOwner.js';
import { asElement, clusterFor } from '../src/matter/modelElement.js';
import { END_REASONS } from '../src/matter/webrtcEndReasons.js';
import { createCameraEndSessionHandler } from '../src/session/handlers/cameraEndSession.js';
import { createCameraProvideIceCandidatesHandler } from '../src/session/handlers/cameraIceCandidates.js';

const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;
const PROVIDE_ICE_CANDIDATES = 0x05;
const END_SESSION = 0x06;

type Invocation = { clusterId: number; commandId: number; fields: Record<string, unknown> };

function controllerThat(status = 'SUCCESS'): { controller: MatterController; calls: Invocation[] } {
  const calls: Invocation[] = [];
  const controller = {
    invokeCommand: async (
      _nodeId: bigint,
      _endpointId: number,
      clusterId: number,
      commandId: number,
      fields: Record<string, unknown>,
    ) => {
      calls.push({ clusterId, commandId, fields });
      return { response: undefined, statuses: [{ status }] };
    },
  } as unknown as MatterController;
  return { controller, calls };
}

function frame(kind: string, payload: Record<string, unknown>) {
  return {
    correlationId: 'c-1',
    kind,
    payloadJson: JSON.stringify({ correlationId: 'c-1', nodeId: '7', endpointId: 1, ...payload }),
  } as never;
}

const CANDIDATE = 'candidate:1 1 UDP 1 192.0.2.1 1 typ host';

const invoker =
  (handler: MatterCommandHandler) =>
  (command: Parameters<MatterCommandHandler>[0]) =>
    Promise.resolve(handler(command, new AbortController().signal));

describe('camera ice candidates', () => {
  it('trickles a candidate to the session the camera holds', async () => {
    const { controller, calls } = controllerThat();
    const handle = invoker(createCameraProvideIceCandidatesHandler(() => controller));

    await handle(
      frame('matter.camera.provide-ice-candidates', {
        webRtcSessionId: 42,
        candidates: [{ candidate: CANDIDATE, sdpMid: '0', sdpMLineIndex: 0 }],
      }),
    );

    expect(calls).toHaveLength(1);
    expect(calls[0]!.clusterId).toBe(WEB_RTC_TRANSPORT_PROVIDER);
    expect(calls[0]!.commandId).toBe(PROVIDE_ICE_CANDIDATES);
    expect(calls[0]!.fields['0']).toBe(42);
    expect(calls[0]!.fields['1']).toEqual([{ '0': CANDIDATE, '1': '0', '2': 0 }]);
  });

  it('writes the nulls a candidate without a media line still owes', async () => {
    const { controller, calls } = controllerThat();
    const handle = invoker(createCameraProvideIceCandidatesHandler(() => controller));

    await handle(
      frame('matter.camera.provide-ice-candidates', {
        webRtcSessionId: 42,
        candidates: [{ candidate: CANDIDATE }],
      }),
    );

    expect(calls[0]!.fields['1']).toEqual([{ '0': CANDIDATE, '1': null, '2': null }]);
  });

  it('sends nothing when there is no candidate to send', async () => {
    const { controller, calls } = controllerThat();
    const handle = invoker(createCameraProvideIceCandidatesHandler(() => controller));

    const response = await handle(
      frame('matter.camera.provide-ice-candidates', { webRtcSessionId: 42, candidates: [] }),
    );

    expect(calls).toEqual([]);
    expect(response.success).toBe(false);
  });

  it('reports the camera refusing the candidate', async () => {
    const { controller } = controllerThat('NOT_FOUND');
    const handle = invoker(createCameraProvideIceCandidatesHandler(() => controller));

    const response = await handle(
      frame('matter.camera.provide-ice-candidates', {
        webRtcSessionId: 42,
        candidates: [{ candidate: CANDIDATE }],
      }),
    );

    expect(response.success).toBe(false);
    expect(response.errorMessage).toContain('NOT_FOUND');
  });
});

describe('camera end session', () => {
  it('ends the session the viewer was watching', async () => {
    const { controller, calls } = controllerThat();
    const handle = invoker(createCameraEndSessionHandler(() => controller));

    await handle(frame('matter.camera.end-session', { webRtcSessionId: 42, reason: 'userHangup' }));

    expect(calls).toHaveLength(1);
    expect(calls[0]!.clusterId).toBe(WEB_RTC_TRANSPORT_PROVIDER);
    expect(calls[0]!.commandId).toBe(END_SESSION);
    expect(calls[0]!.fields['0']).toBe(42);
    expect(calls[0]!.fields['1']).toBe(2);
  });

  it('ends the session anyway when the reason means nothing here', async () => {
    const { controller, calls } = controllerThat();
    const handle = invoker(createCameraEndSessionHandler(() => controller));

    await handle(frame('matter.camera.end-session', { webRtcSessionId: 42, reason: 'because' }));

    expect(calls[0]!.fields['1']).toBe(END_REASONS['unknownReason']);
  });

  it('reports the camera refusing to end it', async () => {
    const { controller } = controllerThat('NOT_FOUND');
    const handle = invoker(createCameraEndSessionHandler(() => controller));

    const response = await handle(
      frame('matter.camera.end-session', { webRtcSessionId: 42, reason: 'userHangup' }),
    );

    expect(response.success).toBe(false);
    expect(response.errorMessage).toContain('NOT_FOUND');
  });
});

describe('the end reasons match the data model', () => {
  it('names every reason the spec defines, at the number the spec gives it', () => {
    const namespace = asElement(MatterModel.standard).children.find(
      child => child.name === 'WebRtcTransportDefinitions',
    );
    const reasons = namespace?.children.find(child => child.name === 'WebRTCEndReasonEnum');
    const fromModel = Object.fromEntries(
      (reasons?.children ?? []).map(entry => [
        entry.name[0]!.toLowerCase() + entry.name.slice(1),
        entry.id,
      ]),
    );

    expect(fromModel['userHangup']).toBe(2);
    expect(END_REASONS).toEqual(fromModel);
  });

  it('is asked for as an enum by the end command', () => {
    const endSession = asElement(clusterFor(WEB_RTC_TRANSPORT_PROVIDER)).children.find(
      child => child.id === END_SESSION && child.name === 'EndSession',
    );
    const reason = endSession?.children.find(field => field.name === 'Reason');

    expect(reason?.effectiveMetatype).toBe('enum');
  });
});
