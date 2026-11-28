import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { MatterController } from '../../matter/MatterController.js';
import { parsePayload, readBigInt, readString, readUint } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { invalidPayload, safeMessage } from './common.js';

const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;
const PROVIDE_ICE_CANDIDATES = 0x05;

const FIELD_SESSION_ID = '0';
const FIELD_CANDIDATES = '1';

const CANDIDATE_TEXT = '0';
const CANDIDATE_MID = '1';
const CANDIDATE_LINE = '2';

const MAX_ENDPOINT = 0xffff;
const MAX_SESSION_ID = 0xffff;
const MAX_LINE_INDEX = 0xffff;


export function createCameraProvideIceCandidatesHandler(
  getController: () => MatterController | undefined,
): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    let endpointId: number;
    let sessionId: number;
    let candidates: Record<string, unknown>[];
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
      endpointId = readUint(payload, 'endpointId', MAX_ENDPOINT);
      sessionId = readUint(payload, 'webRtcSessionId', MAX_SESSION_ID);
      candidates = readCandidates(payload['candidates']);
    } catch (error) {
      return invalidPayload(command, error, 'camera.provide-ice-candidates', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return failure(correlationId, 'the Matter controller is not ready yet', startedAt);
    }

    if (candidates.length === 0) {
      return failure(correlationId, 'no candidate was given, and an empty list carries nothing', startedAt);
    }

    try {
      const outcome = await controller.invokeCommand(
        nodeId,
        endpointId,
        WEB_RTC_TRANSPORT_PROVIDER,
        PROVIDE_ICE_CANDIDATES,
        { [FIELD_SESSION_ID]: sessionId, [FIELD_CANDIDATES]: candidates },
        undefined,
      );

      const refusal = outcome.statuses.find(entry => entry.status !== 'SUCCESS');
      if (refusal !== undefined) {
        return failure(correlationId, `the camera refused the candidate: ${refusal.status}`, startedAt);
      }

      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({ correlationId, success: true }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return failure(correlationId, safeMessage(error, 'the candidate could not be sent'), startedAt);
    }
  };
}

function readCandidates(value: unknown): Record<string, unknown>[] {
  if (value === undefined || value === null) return [];
  if (!Array.isArray(value)) throw new Error('candidates must be a list');
  return value.map(entry => {
    const candidate = entry as Record<string, unknown> | null;
    const text = candidate?.['candidate'];
    if (typeof text !== 'string' || text.length === 0) {
      throw new Error('every candidate must carry its candidate line');
    }
    const mid = candidate?.['sdpMid'];
    const line = candidate?.['sdpMLineIndex'];
    return {
      [CANDIDATE_TEXT]: text,
      [CANDIDATE_MID]: typeof mid === 'string' ? mid : null,
      [CANDIDATE_LINE]:
        typeof line === 'number' && Number.isInteger(line) && line >= 0 && line <= MAX_LINE_INDEX
          ? line
          : null,
    };
  });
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
