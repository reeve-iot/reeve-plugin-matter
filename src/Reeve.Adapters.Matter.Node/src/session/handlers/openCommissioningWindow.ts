import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { MatterController } from '../../matter/MatterController.js';
import { MatterCommandRefusedError, MatterPeerUnknownError } from '../../matter/errors.js';
import {
  parsePayload,
  readBigInt,
  readOptionalUint,
  readString,
} from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { commissioningFailure, invalidPayload, safeMessage } from './common.js';

const DEFAULT_WINDOW_SECONDS = 300;
const MAX_WINDOW_SECONDS = 900;

export function createOpenCommissioningWindowHandler(
  getController: () => MatterController | undefined,
): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    let timeoutSeconds: number;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
      timeoutSeconds = readOptionalUint(payload, 'timeoutSeconds', MAX_WINDOW_SECONDS, DEFAULT_WINDOW_SECONDS);
    } catch (error) {
      return invalidPayload(command, error, 'commissioning.open-window', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return commissioningFailure(correlationId, 'the Matter controller is not ready yet');
    }

    try {
      const window = await controller.openCommissioningWindow(nodeId, timeoutSeconds);
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          manualCode: window.manualCode,
          qrCode: window.qrCode,
          discriminator: window.discriminator,
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      if (error instanceof MatterCommandRefusedError) {
        return commissioningFailure(correlationId, error.message, error.refusal, error.clusterStatus);
      }
      return commissioningFailure(
        correlationId,
        error instanceof MatterPeerUnknownError
          ? error.message
          : safeMessage(error, 'the commissioning window could not be opened'),
      );
    }
  };
}

