import type { AdapterCommand } from '@reeve-iot/workload-client';

import type { CommandOutcome } from './session/MatterSessionOwner.js';
import type { MatterLogLevelName } from './config.js';
import { MatterPayloadError, parsePayload } from './protocol/matterPayloadJson.js';

const VERBOSE_LEVELS: ReadonlySet<MatterLogLevelName> = new Set(['debug', 'info']);

type Log = (level: 'debug' | 'warn', message: string, fields: Record<string, unknown>) => void;

function commandIdentity(payloadJson: string | undefined): Record<string, unknown> {
  if (payloadJson === undefined) return {};
  try {
    const record = parsePayload(payloadJson);
    return {
      ...(typeof record['nodeId'] === 'string' || typeof record['nodeId'] === 'number'
        ? { nodeId: String(record['nodeId']) }
        : {}),
      ...(typeof record['endpointId'] === 'string' || typeof record['endpointId'] === 'number'
        ? { endpointId: record['endpointId'] }
        : {}),
    };
  } catch (error) {
    if (!(error instanceof MatterPayloadError)) throw error;
    return {};
  }
}

export function createCommandLogHooks(level: MatterLogLevelName, log: Log) {
  return {
    onCommand: (kind: string, correlationId: string, command: AdapterCommand) => {
      if (VERBOSE_LEVELS.has(level)) {
        log('debug', 'command received', { kind, correlationId, ...commandIdentity(command.payloadJson) });
      }
    },
    onCommandCompleted: (
      kind: string,
      correlationId: string,
      outcome: CommandOutcome,
      command: AdapterCommand,
    ) => {
      const shouldLogSuccess = !outcome.success || outcome.durationMs >= 5_000 || VERBOSE_LEVELS.has(level);
      if (!shouldLogSuccess) return;
      const fields = {
        kind,
        correlationId,
        ...commandIdentity(command.payloadJson),
        outcome: outcome.success ? 'success' : 'failure',
        durationMs: Math.round(outcome.durationMs),
        ...(outcome.errorCode === undefined ? {} : { errorCode: outcome.errorCode }),
        ...(outcome.errorMessage === undefined ? {} : { error: outcome.errorMessage }),
      };
      if (!outcome.success || outcome.durationMs >= 5_000) {
        log('warn', 'command completed', fields);
      } else {
        log('debug', 'command completed', fields);
      }
    },
  };
}
