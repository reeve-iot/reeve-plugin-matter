import {
  MessageDeduplicator,
  SessionProtocol,
  type AdapterCommand,
  type AdapterCommandResponse,
  type SessionEnvelope,
} from '@reeve-iot/workload-client';

import { parsePayload, readString, requestFields } from '../protocol/matterPayloadJson.js';
import { MatterCommandKind, MatterControlCommandKind } from '../protocol/matterSessionFrames.js';
import { typedFailure } from './handlers/common.js';
import type { MatterSessionOwner } from './MatterSessionOwner.js';
import type { InboundInterceptor, InterceptorReplyChannel } from './MatterSessionTransport.js';

export const CancelRefusal = {
  NotRunning: 'not_running',
  NotCancellable: 'not_cancellable',
} as const;

export const CANCEL_COMMAND_REQUEST_KEYS = ['correlationId', 'targetCorrelationId'] as const;

export const CommandRefusal = {
  Busy: 'busy',
  SessionLost: 'session_lost',
} as const;

export interface LongCommandLanes {
  readonly lanes: Readonly<Record<string, readonly string[]>>;
  readonly cancellable: readonly string[];
  readonly survivesSessionLoss: readonly string[];
  readonly alsoTakes: Readonly<Record<string, readonly string[]>>;
  readonly maxQueueWaitMs: number;
}

export const DEFAULT_LONG_COMMAND_LANES: LongCommandLanes = {
  lanes: {
    pairing: [MatterCommandKind.Discover, MatterCommandKind.Commission, MatterCommandKind.CommissionByAddress],
    fabric: [MatterCommandKind.FabricReset, MatterCommandKind.Decommission, MatterCommandKind.ForgetNode],
    ota: [MatterCommandKind.OtaCheck],
    threadSharing: [MatterCommandKind.ReadSharedThreadDataset, MatterCommandKind.ListSharingCodeOffers],
  },
  cancellable: [MatterCommandKind.Commission, MatterCommandKind.CommissionByAddress],
  survivesSessionLoss: ['pairing'],
  alsoTakes: { [MatterCommandKind.FabricReset]: ['pairing'] },
  maxQueueWaitMs: 20_000,
};

const BUSY_MESSAGE = 'another pairing was still running on this controller';

const EARLY_CANCEL_TTL_MS = 60_000;

interface Running {
  readonly controller: AbortController;
  readonly kind: string;
  readonly lane: string;
  readonly generation: number;
  readonly queuedAt: number;
  readonly command: AdapterCommand;
  started: boolean;
  answered: boolean;
  busyTimer?: ReturnType<typeof setTimeout>;
}

const MAX_EARLY_CANCELS = 256;

export class LongCommandDispatcher implements InboundInterceptor {
  private readonly laneOf = new Map<string, string>();
  private readonly tails = new Map<string, Promise<void>>();
  private readonly running = new Map<string, Running>();
  private readonly earlyCancels = new Map<string, number>();
  private deduplicator = new MessageDeduplicator();
  private generation = 0;
  private latestReply: InterceptorReplyChannel | undefined;
  private readonly lost: Running[] = [];
  private readonly finished: AdapterCommandResponse[] = [];

  constructor(
    private readonly owner: Pick<MatterSessionOwner, 'handleCommand'>,
    private readonly config: LongCommandLanes = DEFAULT_LONG_COMMAND_LANES,
    private readonly log: (level: 'info' | 'warn', message: string, fields?: Record<string, unknown>) => void = () => {},
    private readonly now: () => number = Date.now,
  ) {
    for (const [lane, kinds] of Object.entries(config.lanes)) {
      for (const kind of kinds) this.laneOf.set(kind, lane);
    }
  }

  intercept(envelope: SessionEnvelope, reply: InterceptorReplyChannel): boolean {
    this.latestReply = reply;
    this.answerLost();
    this.answerFinished();
    if (envelope.type !== 'command') return false;
    const read = SessionProtocol.tryReadCommand(envelope);
    if (!read.isSuccess) return false;
    const command = read.payload;

    if (command.commandKind === MatterControlCommandKind.CancelCommand) {
      this.acknowledge(reply, envelope);
      this.answerCancel(command, reply);
      return true;
    }

    const lane = this.laneOf.get(command.commandKind);
    if (lane === undefined) return false;

    this.acknowledge(reply, envelope);
    if (!this.deduplicator.trySee(envelope.messageId) || this.running.has(command.correlationId)) return true;

    const taken = [lane, ...(this.config.alsoTakes[command.commandKind] ?? [])];
    for (const other of taken.slice(1)) this.preempt(other);

    const controller = new AbortController();
    if (this.takeEarlyCancel(command.correlationId)) controller.abort();
    const entry: Running = {
      controller,
      kind: command.commandKind,
      lane,
      generation: this.generation,
      queuedAt: this.now(),
      command,
      started: false,
      answered: false,
    };
    this.running.set(command.correlationId, entry);
    this.armBusyAnswer(entry);

    const turn = Promise.all(taken.map(name => this.tails.get(name) ?? Promise.resolve()));
    const done = turn.then(() => this.serve(command, entry)).catch(() => {});
    for (const name of taken) this.tails.set(name, done);
    return true;
  }

  onTransportEnded(): void {
    this.latestReply = undefined;
    this.deduplicator = new MessageDeduplicator();
    this.generation += 1;
    this.earlyCancels.clear();
    for (const entry of this.running.values()) {
      if (!this.config.survivesSessionLoss.includes(entry.lane)) entry.controller.abort();
      if (!entry.started && !entry.answered) this.lost.push(entry);
    }
  }

  private async answerUnstarted(entry: Running, errorCode: string, message: string): Promise<void> {
    entry.answered = true;
    if (entry.busyTimer !== undefined) clearTimeout(entry.busyTimer);
    const { command } = entry;
    this.running.delete(command.correlationId);
    const response = typedFailure(command.correlationId, {}, errorCode, message, performance.now());
    await this.latestReply?.sendEnvelope(SessionProtocol.createCommandResponse(response)).catch((error: unknown) => {
      this.log('warn', 'a refusal could not be sent', { kind: entry.kind, error: String(error) });
    });
  }

  private armBusyAnswer(entry: Running): void {
    if (!this.config.cancellable.includes(entry.kind)) return;
    entry.busyTimer = setTimeout(() => {
      if (entry.started || entry.answered || entry.controller.signal.aborted || entry.generation !== this.generation) return;
      this.log('warn', 'a command waited too long for its lane and was refused', { kind: entry.kind });
      void this.answerUnstarted(entry, CommandRefusal.Busy, BUSY_MESSAGE);
    }, this.config.maxQueueWaitMs);
    entry.busyTimer.unref?.();
  }

  private answerLost(): void {
    for (const entry of this.lost.splice(0)) {
      if (entry.answered) continue;
      void this.answerUnstarted(entry, CommandRefusal.SessionLost, 'the session ended before this command started');
    }
  }

  private answerFinished(): void {
    for (const response of this.finished.splice(0)) void this.deliverFinished(response, true);
  }

  private async deliverFinished(response: AdapterCommandResponse, outlivesSession: boolean): Promise<void> {
    const reply = this.latestReply;
    if (reply === undefined) {
      if (outlivesSession) this.finished.push(response);
      return;
    }
    try {
      await reply.sendEnvelope(SessionProtocol.createCommandResponse(response));
    } catch (error) {
      this.log('warn', 'a long command finished but its response could not be sent', {
        correlationId: response.correlationId,
        answeredOnNextSession: outlivesSession,
        error: String(error),
      });
      if (!outlivesSession) return;
      this.finished.push(response);
      if (this.latestReply !== undefined && this.latestReply !== reply) this.answerFinished();
    }
  }

  private preempt(lane: string): void {
    for (const entry of this.running.values()) if (entry.lane === lane) entry.controller.abort();
  }

  private async serve(command: AdapterCommand, entry: Running): Promise<void> {
    if (entry.generation !== this.generation || entry.answered) {
      this.running.delete(command.correlationId);
      return;
    }
    entry.started = true;
    if (entry.busyTimer !== undefined) clearTimeout(entry.busyTimer);

    let response: AdapterCommandResponse;
    try {
      response = await this.answerFor(command, entry);
    } catch (error) {
      response = {
        correlationId: command.correlationId,
        success: false,
        errorCode: 'handler_error',
        errorMessage: error instanceof Error ? error.message : String(error),
      };
    } finally {
      this.running.delete(command.correlationId);
    }
    await this.deliverFinished(response, this.config.survivesSessionLoss.includes(entry.lane));
  }

  private answerFor(command: AdapterCommand, entry: Running): Promise<AdapterCommandResponse> | AdapterCommandResponse {
    const waited = this.now() - entry.queuedAt;
    const stale = this.config.cancellable.includes(entry.kind) && !entry.controller.signal.aborted && waited > this.config.maxQueueWaitMs;
    if (stale) {
      this.log('warn', 'a command waited too long for its lane and was refused', { kind: command.commandKind, waitedMs: waited });
      return typedFailure(
        command.correlationId,
        {},
        CommandRefusal.Busy,
        BUSY_MESSAGE,
        performance.now(),
      );
    }
    return this.owner.handleCommand(command, entry.controller.signal);
  }

  private answerCancel(command: AdapterCommand, reply: InterceptorReplyChannel): void {
    let target: string | undefined;
    try {
      target = readString(requestFields(parsePayload(command.payloadJson), CANCEL_COMMAND_REQUEST_KEYS), 'targetCorrelationId');
    } catch {
      target = undefined;
    }

    const running = target === undefined ? undefined : this.running.get(target);
    let refusal: string | undefined;
    if (running === undefined) {
      if (target !== undefined) this.rememberEarlyCancel(target);
      refusal = CancelRefusal.NotRunning;
    } else if (!this.config.cancellable.includes(running.kind)) {
      refusal = CancelRefusal.NotCancellable;
    } else {
      running.controller.abort();
    }

    void reply
      .sendEnvelope(
        SessionProtocol.createCommandResponse({
          correlationId: command.correlationId,
          success: refusal === undefined,
          ...(refusal === undefined ? {} : { errorCode: refusal }),
        }),
      )
      .catch(() => {});
  }

  private rememberEarlyCancel(correlationId: string): void {
    this.pruneEarlyCancels();
    this.earlyCancels.set(correlationId, this.now() + EARLY_CANCEL_TTL_MS);
    while (this.earlyCancels.size > MAX_EARLY_CANCELS) {
      const oldest = this.earlyCancels.keys().next();
      if (oldest.done) break;
      this.earlyCancels.delete(oldest.value);
    }
  }

  private pruneEarlyCancels(): void {
    const now = this.now();
    for (const [id, expiresAt] of this.earlyCancels) if (expiresAt <= now) this.earlyCancels.delete(id);
  }

  private takeEarlyCancel(correlationId: string): boolean {
    this.pruneEarlyCancels();
    return this.earlyCancels.delete(correlationId);
  }

  private acknowledge(reply: InterceptorReplyChannel, envelope: SessionEnvelope): void {
    void reply.sendEnvelope(SessionProtocol.createAck(envelope.messageId)).catch(() => {});
  }
}
