import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { MatterController } from '../../matter/MatterController.js';
import type { CameraSignalling } from '../../matter/webrtcRequestor.js';
import {
  parsePayload,
  readBigInt,
  readOptionalUint,
  readString,
  readUint,
} from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { invalidPayload, safeMessage } from './common.js';

const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;
const PROVIDE_OFFER = 0x02;

const FIELD_SESSION_ID = '0';
const FIELD_SDP = '1';
const FIELD_STREAM_USAGE = '2';
const FIELD_ORIGINATING_ENDPOINT = '3';
const FIELD_VIDEO_STREAM = '4';
const FIELD_AUDIO_STREAM = '5';
const FIELD_ICE_SERVERS = '6';
const FIELD_ICE_TRANSPORT_POLICY = '7';

const ICE_URLS = '0';
const ICE_USERNAME = '1';
const ICE_CREDENTIAL = '2';

const RESPONSE_SESSION_ID = '0';
const RESPONSE_VIDEO_STREAM = '1';
const RESPONSE_AUDIO_STREAM = '2';

const LIVE_VIEW = 3;
const MAX_STREAM_USAGE = 3;
const MAX_ENDPOINT = 0xffff;
const MAX_STREAM_ID = 0xffff;

const POLICIES = new Set(['relay', 'all']);

export function createCameraProvideOfferHandler(
  getController: () => MatterController | undefined,
  getSignalling: () => CameraSignalling,
): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    let endpointId: number;
    let sdp: string;
    let streamUsage: number;
    let videoStreamId: number | undefined;
    let audioStreamId: number | undefined;
    let iceServers: Record<string, unknown>[];
    let policy: string | undefined;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
      endpointId = readUint(payload, 'endpointId', MAX_ENDPOINT);
      sdp = readString(payload, 'sdp');
      streamUsage = readOptionalUint(payload, 'streamUsage', MAX_STREAM_USAGE, LIVE_VIEW);
      videoStreamId = optionalStreamId(payload, 'videoStreamId');
      audioStreamId = optionalStreamId(payload, 'audioStreamId');
      iceServers = readIceServers(payload['iceServers']);
      policy = readPolicy(payload['iceTransportPolicy']);
    } catch (error) {
      return invalidPayload(command, error, 'camera.provide-offer', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return failure(correlationId, 'the Matter controller is not ready yet', startedAt);
    }

    const signalling = getSignalling();
    const originatingEndpoint = signalling.requestorEndpoint();
    if (originatingEndpoint === undefined) {
      return failure(
        correlationId,
        'the camera callback endpoint is not installed, so the answer could not be received',
        startedAt,
      );
    }

    if (videoStreamId === undefined && audioStreamId === undefined) {
      return failure(
        correlationId,
        'no video or audio stream was named, and a session carrying neither cannot be registered',
        startedAt,
      );
    }

    const offerSettled = signalling.offerInFlight(nodeId);
    try {
      const outcome = await controller.invokeCommand(
        nodeId,
        endpointId,
        WEB_RTC_TRANSPORT_PROVIDER,
        PROVIDE_OFFER,
        {
          [FIELD_SESSION_ID]: null,
          [FIELD_SDP]: sdp,
          [FIELD_STREAM_USAGE]: streamUsage,
          [FIELD_ORIGINATING_ENDPOINT]: originatingEndpoint,
          ...(videoStreamId === undefined ? {} : { [FIELD_VIDEO_STREAM]: videoStreamId }),
          ...(audioStreamId === undefined ? {} : { [FIELD_AUDIO_STREAM]: audioStreamId }),
          ...(iceServers.length === 0 ? {} : { [FIELD_ICE_SERVERS]: iceServers }),
          ...(policy === undefined ? {} : { [FIELD_ICE_TRANSPORT_POLICY]: policy }),
        },
        undefined,
      );

      const refusal = outcome.statuses.find(entry => entry.status !== 'SUCCESS');
      if (refusal !== undefined) {
        return failure(correlationId, `the camera refused the offer: ${refusal.status}`, startedAt);
      }

      const answer = outcome.response as Record<string, unknown> | undefined;
      const sessionId = answer?.[RESPONSE_SESSION_ID];
      if (typeof sessionId !== 'number') {
        return failure(
          correlationId,
          'the camera answered without a session id, so no session could be registered',
          startedAt,
        );
      }

      await signalling.trackSession({
        id: sessionId,
        peerNodeId: nodeId,
        peerEndpointId: endpointId,
        streamUsage,
        videoStreams: streamList(answer?.[RESPONSE_VIDEO_STREAM], videoStreamId),
        audioStreams: streamList(answer?.[RESPONSE_AUDIO_STREAM], audioStreamId),
      });

      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({ correlationId, success: true, webRtcSessionId: sessionId }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return failure(correlationId, safeMessage(error, 'the camera could not be offered a session'), startedAt);
    } finally {
      offerSettled();
    }
  };
}

function readIceServers(value: unknown): Record<string, unknown>[] {
  if (value === undefined || value === null) return [];
  if (!Array.isArray(value)) throw new Error('iceServers must be a list');
  return value.map(entry => {
    const server = entry as Record<string, unknown> | null;
    const urls = server?.['urls'];
    if (!Array.isArray(urls) || urls.some(url => typeof url !== 'string')) {
      throw new Error('every ice server must carry a list of url strings');
    }
    const username = server?.['username'];
    const credential = server?.['credential'];
    return {
      [ICE_URLS]: urls as string[],
      ...(typeof username === 'string' ? { [ICE_USERNAME]: username } : {}),
      ...(typeof credential === 'string' ? { [ICE_CREDENTIAL]: credential } : {}),
    };
  });
}

function readPolicy(value: unknown): string | undefined {
  if (value === undefined || value === null) return undefined;
  if (typeof value !== 'string' || !POLICIES.has(value)) {
    throw new Error('iceTransportPolicy must be "relay" or "all"');
  }
  return value;
}

function streamList(answered: unknown, asked: number | undefined): number[] {
  if (typeof answered === 'number') return [answered];
  return asked === undefined ? [] : [asked];
}

function optionalStreamId(payload: Record<string, unknown>, field: string): number | undefined {
  if (payload[field] === undefined || payload[field] === null) return undefined;
  return readUint(payload, field, MAX_STREAM_ID);
}

function failure(correlationId: string, errorMessage: string, startedAt: number): AdapterCommandResponse {
  return {
    correlationId,
    success: false,
    errorMessage,
    payloadJson: encodeResponsePayload({ correlationId, success: false, errorMessage }),
    durationMs: performance.now() - startedAt,
  };
}
