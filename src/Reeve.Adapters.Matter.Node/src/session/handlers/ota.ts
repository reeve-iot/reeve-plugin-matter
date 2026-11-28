import { statfs } from 'node:fs/promises';

import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { OtaAvailability, OtaFacade } from '../../matter/softwareUpdate.js';
import { parsePayload, readBigInt, readString, readUint } from '../../protocol/matterPayloadJson.js';
import {
  encodeResponsePayload,
  type ResponseField,
  type ResponseObject,
} from '../../protocol/matterResponseJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { HandlerErrorCode, invalidPayload, peerFailureCode, safeMessage, typedFailure } from './common.js';

export const OtaErrorCode = {
  DclUnreachable: 'dcl_unreachable',
  StorageFull: 'storage_full',
  AlreadyInProgress: 'already_in_progress',
  NotApplicable: 'not_applicable',
  Timeout: 'timeout',
} as const;

type OtaIdentity = Readonly<Record<string, ResponseField>>;
const AVAILABLE_ARRAYS: OtaIdentity = { updates: [] };
const STATUS_ARRAYS: OtaIdentity = { nodes: [], outcomes: [] };
const NO_ARRAYS: OtaIdentity = {};

const DEFAULT_CHECK_TIMEOUT_SECONDS = 120;

const DCL_PROBE_TIMEOUT_MS = 5000;

const OTA_FREE_SPACE_FLOOR = 32 * 1024 * 1024;

export interface OtaProbes {
  readonly reachDcl: () => Promise<boolean>;
  readonly freeImageBytes: () => Promise<number>;
  readonly imagePath: () => string;
}

export function buildAvailabilityPayload(update: OtaAvailability): ResponseObject {
  return {
    nodeId: update.nodeId,
    currentSoftwareVersion: update.currentSoftwareVersion,
    currentSoftwareVersionString: update.currentSoftwareVersionString,
    availableSoftwareVersion: update.availableSoftwareVersion,
    availableSoftwareVersionString: update.availableSoftwareVersionString,
    releaseNotesUrl: update.releaseNotesUrl,
    source: update.source,
    imageSizeBytes: update.imageSizeBytes,
  };
}

export function createOtaAvailableHandler(getFacade: () => OtaFacade | undefined): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint | undefined;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = optionalNodeId(payload);
    } catch (error) {
      return invalidPayload(command, error, 'ota.available', startedAt);
    }

    const facade = getFacade();
    if (facade === undefined) {
      return notReady(correlationId, AVAILABLE_ARRAYS, startedAt);
    }

    try {
      const updates = await facade.availability(nodeId);
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          updates: updates.map(buildAvailabilityPayload),
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return failure(correlationId, AVAILABLE_ARRAYS, error, 'the known updates could not be read', startedAt);
    }
  };
}

export function createOtaCheckHandler(
  getFacade: () => OtaFacade | undefined,
  probes: OtaProbes,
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
      timeoutSeconds =
        payload['timeoutSeconds'] === undefined || payload['timeoutSeconds'] === null
          ? DEFAULT_CHECK_TIMEOUT_SECONDS
          : readUint(payload, 'timeoutSeconds', 3600);
    } catch (error) {
      return invalidPayload(command, error, 'ota.check', startedAt);
    }

    const facade = getFacade();
    if (facade === undefined) {
      return notReady(correlationId, NO_ARRAYS, startedAt);
    }

    try {
      const update = await withDeadline(facade.check(nodeId), timeoutSeconds);
      if (update === undefined) {
        const reason = await explainEmptyAnswer(probes);
        if (reason !== undefined) {
          return typedFailure(correlationId, NO_ARRAYS, reason.code, reason.message, startedAt);
        }
      }
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          updateAvailable: update !== undefined,
          ...(update === undefined ? {} : { update: buildAvailabilityPayload(update) }),
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      if (error instanceof DeadlineError) {
        return typedFailure(
          correlationId,
          NO_ARRAYS,
          OtaErrorCode.Timeout,
          `the check did not finish within ${timeoutSeconds}s; it continues and its result will show as available`,
          startedAt,
        );
      }
      return failure(correlationId, NO_ARRAYS, error, 'the ledger could not be checked', startedAt);
    }
  };
}

export function createOtaStartHandler(getFacade: () => OtaFacade | undefined): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    let targetSoftwareVersion: number;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
      targetSoftwareVersion = readUint(payload, 'targetSoftwareVersion', 0xffffffff);
    } catch (error) {
      return invalidPayload(command, error, 'ota.start', startedAt);
    }

    const facade = getFacade();
    if (facade === undefined) {
      return notReady(correlationId, NO_ARRAYS, startedAt);
    }

    try {
      const outcome = await facade.start(nodeId, targetSoftwareVersion);
      if (outcome === 'not_applicable') {
        return typedFailure(
          correlationId,
          NO_ARRAYS,
          OtaErrorCode.NotApplicable,
          `node ${nodeId} is not currently applicable for OTA updates`,
          startedAt,
        );
      }
      if (outcome === 'already_in_progress') {
        return typedFailure(
          correlationId,
          NO_ARRAYS,
          OtaErrorCode.AlreadyInProgress,
          'an update is already running for this node',
          startedAt,
        );
      }
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({ correlationId, success: true }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return failure(correlationId, NO_ARRAYS, error, 'the update could not be started', startedAt);
    }
  };
}

export function createOtaStatusHandler(getFacade: () => OtaFacade | undefined): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint | undefined;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = optionalNodeId(payload);
    } catch (error) {
      return invalidPayload(command, error, 'ota.status', startedAt);
    }

    const facade = getFacade();
    if (facade === undefined) {
      return notReady(correlationId, STATUS_ARRAYS, startedAt);
    }

    try {
      const snapshot = await facade.status(nodeId);
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          nodes: snapshot.nodes.map(node => ({
            nodeId: node.nodeId,
            status: node.status,
            phase: node.phase,
            targetSoftwareVersion: node.targetSoftwareVersion,
            transferredBytes: node.transferredBytes,
            totalBytes: node.totalBytes,
            lastProgressUtc: node.lastProgressUtc,
          })),
          outcomes: snapshot.outcomes.map(outcome => ({
            nodeId: outcome.nodeId,
            outcome: outcome.outcome,
            lastPhase: outcome.lastPhase,
            lastTransferredBytes: outcome.lastTransferredBytes,
            lastTotalBytes: outcome.lastTotalBytes,
            completedUtc: outcome.completedUtc,
          })),
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return failure(correlationId, STATUS_ARRAYS, error, 'the update status could not be read', startedAt);
    }
  };
}

export function createOtaCancelHandler(getFacade: () => OtaFacade | undefined): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
    } catch (error) {
      return invalidPayload(command, error, 'ota.cancel', startedAt);
    }

    const facade = getFacade();
    if (facade === undefined) {
      return notReady(correlationId, NO_ARRAYS, startedAt);
    }

    try {
      const result = await facade.cancel(nodeId);
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({ correlationId, success: true, result }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return failure(correlationId, NO_ARRAYS, error, 'the update could not be cancelled', startedAt);
    }
  };
}

export function defaultProbes(imagePath: () => string): OtaProbes {
  return {
    reachDcl: async () => {
      try {
        await fetch('https://on.dcl.csa-iot.org/dcl/model/models', {
          method: 'HEAD',
          signal: AbortSignal.timeout(DCL_PROBE_TIMEOUT_MS),
        });
        return true;
      } catch {
        return false;
      }
    },
    freeImageBytes: async () => {
      const stats = await statfs(imagePath());
      return Number(stats.bsize) * Number(stats.bavail);
    },
    imagePath,
  };
}

async function explainEmptyAnswer(
  probes: OtaProbes,
): Promise<{ code: string; message: string } | undefined> {
  try {
    if (!(await probes.reachDcl())) {
      return {
        code: OtaErrorCode.DclUnreachable,
        message: 'the CSA distributed compliance ledger could not be reached',
      };
    }
    const free = await probes.freeImageBytes();
    if (free < OTA_FREE_SPACE_FLOOR) {
      return {
        code: OtaErrorCode.StorageFull,
        message: `${probes.imagePath()} has ${free} bytes free, too little to download a firmware image into`,
      };
    }
  } catch {
    return undefined;
  }
  return undefined;
}

class DeadlineError extends Error {}

async function withDeadline<R>(work: Promise<R>, seconds: number): Promise<R> {
  let timer: NodeJS.Timeout | undefined;
  try {
    return await Promise.race([
      work,
      new Promise<never>((_resolve, reject) => {
        timer = setTimeout(() => reject(new DeadlineError()), seconds * 1000);
      }),
    ]);
  } finally {
    if (timer !== undefined) {
      clearTimeout(timer);
    }
  }
}

function optionalNodeId(payload: Record<string, unknown>): bigint | undefined {
  const raw = payload['nodeId'];
  return raw === undefined || raw === null ? undefined : readBigInt(payload, 'nodeId');
}

function notReady(
  correlationId: string,
  identity: OtaIdentity,
  startedAt: number,
): AdapterCommandResponse {
  return typedFailure(
    correlationId,
    identity,
    HandlerErrorCode.NotReady,
    'the controller has not finished starting',
    startedAt,
  );
}

function failure(
  correlationId: string,
  identity: OtaIdentity,
  error: unknown,
  fallback: string,
  startedAt: number,
): AdapterCommandResponse {
  const message = safeMessage(error, fallback);
  let code = peerFailureCode(error, HandlerErrorCode.Unmodelled);
  if (code === HandlerErrorCode.Unmodelled && message.includes('not currently applicable for OTA updates')) {
    code = OtaErrorCode.NotApplicable;
  }
  return typedFailure(correlationId, identity, code, message, startedAt);
}
