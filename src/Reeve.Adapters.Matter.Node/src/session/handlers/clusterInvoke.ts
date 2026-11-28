import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { MatterController } from '../../matter/MatterController.js';
import { describeRefusal } from '../../matter/clusterRefusal.js';
import {
  UINT16_MAX,
  UINT32_MAX,
  parsePayload,
  parseValueJson,
  readBigInt,
  readOptionalUint,
  readString,
  readUint,
} from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import { encodeMatterValue, type MatterValue } from '../../protocol/matterValueJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { HandlerErrorCode, invalidPayload, peerFailureCode, safeMessage, typedFailure } from './common.js';

const INVOKE_FAILED = 'invoke_failed';

const MAX_TIMED_INVOKE_MS = 0xffff;

export function createClusterInvokeHandler(
  getController: () => MatterController | undefined,
): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    let endpointId: number;
    let clusterId: number;
    let commandId: number;
    let fields: unknown;
    let timedInvokeTimeoutMs: number;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
      endpointId = readUint(payload, 'endpointId', UINT16_MAX);
      clusterId = readUint(payload, 'clusterId', UINT32_MAX);
      commandId = readUint(payload, 'commandId', UINT32_MAX);
      fields = parseValueJson(readString(payload, 'commandJson'), 'commandJson');
      timedInvokeTimeoutMs = readOptionalUint(payload, 'timedInvokeTimeoutMs', MAX_TIMED_INVOKE_MS, 0);
    } catch (error) {
      return invalidPayload(command, error, 'cluster.invoke', startedAt);
    }

    const identity = { nodeId, endpointId, clusterId, commandId };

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
      const outcome = await controller.invokeCommand(
        nodeId,
        endpointId,
        clusterId,
        commandId,
        fields,
        timedInvokeTimeoutMs > 0 ? timedInvokeTimeoutMs : undefined,
      );

      const refusal = outcome.statuses.find(entry => entry.status !== 'SUCCESS');
      if (refusal !== undefined) {
        return typedFailure(
          correlationId,
          identity,
          INVOKE_FAILED,
          `the device refused the command: ${describeRefusal(clusterId, refusal.status, refusal.clusterStatus)}`,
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
          responseJson:
            outcome.response === undefined ? undefined : encodeMatterValue(outcome.response as MatterValue),
          durationMs: performance.now() - startedAt,
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return typedFailure(
        correlationId,
        identity,
        peerFailureCode(error, classify(error)),
        safeMessage(error, 'the invoke failed'),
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
  return INVOKE_FAILED;
}
