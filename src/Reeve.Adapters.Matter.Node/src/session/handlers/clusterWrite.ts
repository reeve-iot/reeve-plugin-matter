import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { MatterController } from '../../matter/MatterController.js';
import {
  UINT16_MAX,
  UINT32_MAX,
  parsePayload,
  parseValueJson,
  readBigInt,
  readString,
  readUint,
} from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { HandlerErrorCode, invalidPayload, peerFailureCode, safeMessage, typedFailure } from './common.js';

const WRITE_FAILED = 'write_failed';

export function createClusterWriteHandler(
  getController: () => MatterController | undefined,
): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    let endpointId: number;
    let clusterId: number;
    let attributeId: number;
    let value: unknown;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
      endpointId = readUint(payload, 'endpointId', UINT16_MAX);
      clusterId = readUint(payload, 'clusterId', UINT32_MAX);
      attributeId = readUint(payload, 'attributeId', UINT32_MAX);
      value = parseValueJson(readString(payload, 'valueJson'), 'valueJson');
    } catch (error) {
      return invalidPayload(command, error, 'cluster.write', startedAt);
    }

    const identity = { nodeId, endpointId, clusterId, attributeId };

    const controller = getController();
    if (controller === undefined) {
      return typedFailure(
        correlationId,
        identity,
        HandlerErrorCode.NotReady,
        'the Matter controller is not ready yet',
        startedAt,
      );
    }

    try {
      const refusals = await controller.writeAttribute(nodeId, endpointId, clusterId, attributeId, value);

      if (refusals.length > 0) {
        const [first] = refusals;
        return typedFailure(
          correlationId,
          identity,
          WRITE_FAILED,
          `the device refused the write: ${first!.status}`,
          startedAt,
        );
      }

      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          ...identity,
          durationMs: performance.now() - startedAt,
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return typedFailure(
        correlationId,
        identity,
        peerFailureCode(error, classify(error)),
        safeMessage(error, 'the write failed'),
        startedAt,
      );
    }
  };
}

function classify(error: unknown): string {
  const name = error instanceof Error ? error.name : '';
  if (name === 'MatterUnmodelledElementError') {
    return HandlerErrorCode.Unmodelled;
  }
  if (name === 'MatterValueShapeError' || name === 'MatterUnmodelledBitsError') {
    return HandlerErrorCode.InvalidValue;
  }
  return WRITE_FAILED;
}
