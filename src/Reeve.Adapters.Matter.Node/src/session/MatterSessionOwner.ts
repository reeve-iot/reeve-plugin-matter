import type {
  AdapterCommand,
  AdapterCommandResponse,
  SnapshotPayload,
  WorkloadSessionOwner,
} from '@reeve-iot/workload-client';

import { redactCommissioningSecrets } from '../matter/errors.js';
import { MATTER_COMMAND_KINDS } from '../protocol/matterSessionFrames.js';

export type MatterCommandHandler = (
  command: AdapterCommand,
  signal: AbortSignal,
) => Promise<AdapterCommandResponse> | AdapterCommandResponse;

export const OwnerErrorCode = {
  NotImplemented: 'not_implemented',
  UnknownCommandKind: 'unknown_command_kind',
  HandlerFault: 'handler_fault',
} as const;

export interface CommandOutcome {
  readonly success: boolean;
  readonly errorCode: string | undefined;
  readonly errorMessage: string | undefined;
  readonly durationMs: number;
}

export interface MatterSessionOwnerOptions {
  readonly buildSnapshot?: (signal: AbortSignal) => Promise<SnapshotPayload> | SnapshotPayload;
  readonly onCommand?: (kind: string, correlationId: string, command: AdapterCommand) => void;
  readonly onCommandCompleted?: (kind: string, correlationId: string, outcome: CommandOutcome, command: AdapterCommand) => void;
  readonly onHandlerFault?: (kind: string, error: unknown) => void;
}

export class MatterSessionOwner implements WorkloadSessionOwner {
  private readonly handlers = new Map<string, MatterCommandHandler>();
  private readonly knownKinds: ReadonlySet<string> = new Set(MATTER_COMMAND_KINDS);

  constructor(private readonly options: MatterSessionOwnerOptions = {}) {}

  register(kind: string, handler: MatterCommandHandler): this {
    if (!this.knownKinds.has(kind)) {
      throw new Error(`Refusing to register a handler for unknown command kind "${kind}"`);
    }
    this.handlers.set(kind, handler);
    return this;
  }

  get implementedKinds(): readonly string[] {
    return MATTER_COMMAND_KINDS.filter(kind => this.handlers.has(kind));
  }

  buildSnapshot(signal: AbortSignal): Promise<SnapshotPayload> | SnapshotPayload {
    return this.options.buildSnapshot?.(signal) ?? { devices: [], states: [] };
  }

  async handleCommand(command: AdapterCommand, signal: AbortSignal): Promise<AdapterCommandResponse> {
    const startedAt = performance.now();
    this.options.onCommand?.(command.commandKind, command.correlationId, command);

    const handler = this.handlers.get(command.commandKind);
    if (handler === undefined) {
      const known = this.knownKinds.has(command.commandKind);
      return this.fail(
        command,
        known ? OwnerErrorCode.NotImplemented : OwnerErrorCode.UnknownCommandKind,
        known
          ? `The Matter op "${command.commandKind}" is not implemented by this adapter build.`
          : `Unrecognized command kind "${command.commandKind}".`,
        startedAt,
      );
    }

    try {
      return this.report(command, await handler(command, signal), startedAt);
    } catch (error) {
      this.options.onHandlerFault?.(command.commandKind, error);
      return this.fail(
        command,
        OwnerErrorCode.HandlerFault,
        error instanceof Error ? error.message : 'The handler faulted.',
        startedAt,
      );
    }
  }

  private fail(
    command: AdapterCommand,
    errorCode: string,
    errorMessage: string,
    startedAt: number,
  ): AdapterCommandResponse {
    return this.report(
      command,
      {
        correlationId: command.correlationId,
        success: false,
        errorCode,
        errorMessage,
      },
      startedAt,
    );
  }

  private report(
    command: AdapterCommand,
    response: AdapterCommandResponse,
    startedAt: number,
  ): AdapterCommandResponse {
    const durationMs = response.durationMs ?? performance.now() - startedAt;
    this.options.onCommandCompleted?.(command.commandKind, command.correlationId, {
      success: response.success,
      errorCode: response.errorCode,
      errorMessage:
        response.errorMessage === undefined ? undefined : redactCommissioningSecrets(response.errorMessage),
      durationMs,
    }, command);
    return { ...response, durationMs };
  }
}
