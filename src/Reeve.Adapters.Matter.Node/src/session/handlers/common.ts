import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import { MatterPeerUnknownError, MatterSubscriptionNotLiveError, findPeerUnreachable } from '../../matter/errors.js';
import { MatterPayloadError } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload, type ResponseField } from '../../protocol/matterResponseJson.js';

export const HandlerErrorCode = {
  InvalidPayload: 'invalid_payload',
  UnknownNode: 'unknown_node',
  NotReady: 'not_ready',
  Unmodelled: 'unmodelled_element',
  InvalidValue: 'invalid_value',
  PeerUnreachable: 'peer_unreachable',
} as const;

export function invalidPayload(
  command: AdapterCommand,
  error: unknown,
  what: string,
  startedAt: number,
): AdapterCommandResponse {
  return {
    correlationId: command.correlationId,
    success: false,
    errorCode: HandlerErrorCode.InvalidPayload,
    errorMessage:
      error instanceof MatterPayloadError ? error.message : `${what} request could not be deserialised`,
    durationMs: performance.now() - startedAt,
  };
}

export function typedFailure(
  correlationId: string,
  identity: Readonly<Record<string, ResponseField>>,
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
      ...identity,
      errorCode,
      errorMessage,
      durationMs,
    }),
    durationMs,
  };
}

export function safeMessage(error: unknown, fallback: string): string {
  const unreachable = findPeerUnreachable(error);
  if (unreachable !== undefined && (unreachable === error || error?.constructor.name === 'AbortedError')) {
    return unreachable.message;
  }
  return error instanceof Error ? error.message : fallback;
}

export function peerFailureCode(error: unknown, otherwise: string): string {
  if (error instanceof MatterPeerUnknownError) return HandlerErrorCode.UnknownNode;
  if (findPeerUnreachable(error) !== undefined || error instanceof MatterSubscriptionNotLiveError) {
    return HandlerErrorCode.PeerUnreachable;
  }
  return otherwise;
}

export function commissioningFailure(
  correlationId: string,
  errorMessage: string,
  refusal?: string,
  clusterStatus?: number,
): AdapterCommandResponse {
  return {
    correlationId,
    success: false,
    errorMessage,
    payloadJson: encodeResponsePayload({
      correlationId,
      success: false,
      errorMessage,
      refusal,
      clusterStatus,
    }),
  };
}
