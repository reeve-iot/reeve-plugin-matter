import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { MatterController } from '../../matter/MatterController.js';
import { parsePayload, readString } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { invalidPayload, safeMessage } from './common.js';

type Get = () => MatterController | undefined;

function fabricResponse(
  correlationId: string,
  success: boolean,
  errorMessage: string | undefined,
): AdapterCommandResponse {
  return {
    correlationId,
    success,
    ...(errorMessage === undefined ? {} : { errorMessage }),
    payloadJson: encodeResponsePayload({ correlationId, success, errorMessage }),
  };
}

export function createFabricResetHandler(getController: Get): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
    } catch (error) {
      return invalidPayload(command, error, 'fabric.reset', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return fabricResponse(correlationId, false, 'the Matter controller is not ready yet');
    }

    try {
      await controller.resetFabric();
      return fabricResponse(correlationId, true, undefined);
    } catch (error) {
      return fabricResponse(correlationId, false, safeMessage(error, 'fabric.reset failed'));
    }
  };
}
