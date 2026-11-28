import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { MatterController } from '../../matter/MatterController.js';
import { parsePayload, readBigInt, readString, readUint } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { END_REASONS } from '../../matter/webrtcEndReasons.js';
import { invalidPayload, safeMessage } from './common.js';

const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;
const END_SESSION = 0x06;

const FIELD_SESSION_ID = '0';
const FIELD_REASON = '1';

const MAX_ENDPOINT = 0xffff;
const MAX_SESSION_ID = 0xffff;

export function createCameraEndSessionHandler(
  getController: () => MatterController | undefined,
): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    let endpointId: number;
    let sessionId: number;
    let reason: number;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
      endpointId = readUint(payload, 'endpointId', MAX_ENDPOINT);
      sessionId = readUint(payload, 'webRtcSessionId', MAX_SESSION_ID);
      reason = readReason(payload['reason']);
    } catch (error) {
      return invalidPayload(command, error, 'camera.end-session', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return failure(correlationId, 'the Matter controller is not ready yet', startedAt);
    }

    try {
      const outcome = await controller.invokeCommand(
        nodeId,
        endpointId,
        WEB_RTC_TRANSPORT_PROVIDER,
        END_SESSION,
        { [FIELD_SESSION_ID]: sessionId, [FIELD_REASON]: reason },
        undefined,
      );

      const refusal = outcome.statuses.find(entry => entry.status !== 'SUCCESS');
      if (refusal !== undefined) {
        return failure(correlationId, `the camera refused to end the session: ${refusal.status}`, startedAt);
      }

      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({ correlationId, success: true }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return failure(correlationId, safeMessage(error, 'the session could not be ended'), startedAt);
    }
  };
}

function readReason(value: unknown): number {
  const named = typeof value === 'string' ? END_REASONS[value] : undefined;
  return named ?? END_REASONS['unknownReason']!;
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
