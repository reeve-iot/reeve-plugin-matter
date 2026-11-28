import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { MatterController } from '../../matter/MatterController.js';
import { MatterCommandRefusedError, MatterPeerUnknownError } from '../../matter/errors.js';
import { parsePayload, readBigInt, readString } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { commissioningFailure, invalidPayload, safeMessage } from './common.js';

export function createRevokeCommissioningWindowHandler(
  getController: () => MatterController | undefined,
): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
    } catch (error) {
      return invalidPayload(command, error, 'commissioning.revoke-window', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return commissioningFailure(correlationId, 'the Matter controller is not ready yet');
    }

    try {
      await controller.revokeCommissioningWindow(nodeId);
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({ correlationId, success: true }),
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
          : safeMessage(error, 'the commissioning window could not be closed'),
      );
    }
  };
}
