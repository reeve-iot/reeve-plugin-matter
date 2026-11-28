import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { MatterController } from '../../matter/MatterController.js';
import {
  MatterPayloadError,
  UINT16_MAX,
  UINT32_MAX,
  parsePayload,
  readBigInt,
  readOptionalUintArray,
  readString,
  readUint,
} from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import { encodeAttributeValues, type MatterValue } from '../../protocol/matterValueJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { HandlerErrorCode, peerFailureCode, safeMessage } from './common.js';

export const ClusterReadErrorCode = {
  InvalidPayload: 'invalid_payload',
  UnknownNode: 'unknown_node',
  ReadFailed: 'read_failed',
  NotReady: HandlerErrorCode.NotReady,
} as const;

type LogFn = (level: 'info' | 'warn' | 'error', message: string, fields?: Record<string, unknown>) => void;

export function createClusterReadHandler(
  getController: () => MatterController | undefined,
  log: LogFn = () => {},
): MatterCommandHandler {
  return async (command: AdapterCommand, signal: AbortSignal): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    let endpointId: number;
    let clusterId: number;
    let attributeIds: readonly number[] | undefined;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
      endpointId = readUint(payload, 'endpointId', UINT16_MAX);
      clusterId = readUint(payload, 'clusterId', UINT32_MAX);
      attributeIds = readOptionalUintArray(payload, 'attributeIds', UINT32_MAX);
    } catch (error) {
      return {
        correlationId: command.correlationId,
        success: false,
        errorCode: ClusterReadErrorCode.InvalidPayload,
        errorMessage:
          error instanceof MatterPayloadError ? error.message : 'cluster.read request could not be deserialised',
        durationMs: performance.now() - startedAt,
      };
    }

    const controller = getController();
    if (controller === undefined) {
      return failure(
        correlationId,
        nodeId,
        endpointId,
        clusterId,
        ClusterReadErrorCode.NotReady,
        'the Matter controller is not ready yet',
        startedAt,
      );
    }

    try {
      const outcome = await controller.readCluster(nodeId, endpointId, clusterId, attributeIds, signal);

      const values = new Map<number, MatterValue>();
      for (const [attributeId, value] of outcome.values) {
        values.set(attributeId, value as MatterValue);
      }

      const statuses =
        outcome.statuses.length === 0
          ? undefined
          : `{${outcome.statuses
              .map(entry => `${JSON.stringify(String(entry.attributeId))}:${JSON.stringify(entry.status)}`)
              .join(',')}}`;

      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          nodeId,
          endpointId,
          clusterId,
          attributeValuesJson: encodeAttributeValues(values, (attributeId, encodeError) => {
            log('warn', 'attribute dropped from a read: its value has no JSON encoding', {
              nodeId: String(nodeId),
              clusterId,
              attributeId,
              error: encodeError instanceof Error ? encodeError.message : String(encodeError),
            });
          }),
          attributeStatusesJson: statuses,
          durationMs: performance.now() - startedAt,
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return failure(
        correlationId,
        nodeId,
        endpointId,
        clusterId,
        peerFailureCode(error, ClusterReadErrorCode.ReadFailed),
        safeMessage(error, 'the read failed'),
        startedAt,
      );
    }
  };
}

function failure(
  correlationId: string,
  nodeId: bigint,
  endpointId: number,
  clusterId: number,
  errorCode: string,
  errorMessage: string,
  startedAt: number,
): AdapterCommandResponse {
  const durationMs = performance.now() - startedAt;
  return {
    correlationId,
    success: false,
    errorCode,
    errorMessage,
    payloadJson: encodeResponsePayload({
      correlationId,
      success: false,
      nodeId,
      endpointId,
      clusterId,
      errorCode,
      errorMessage,
      durationMs,
    }),
    durationMs,
  };
}
