import {
  MessageDeduplicator,
  SessionProtocol,
  type AdapterCommand,
  type AdapterCommandResponse,
  type SessionEnvelope,
} from '@reeve-iot/workload-client';

import { parsePayload, readBigInt } from '../protocol/matterPayloadJson.js';
import { MatterCommandKind } from '../protocol/matterSessionFrames.js';
import { CommandRefusal } from './LongCommandDispatcher.js';
import { typedFailure } from './handlers/common.js';
import type { MatterSessionOwner } from './MatterSessionOwner.js';
import type { InboundInterceptor, InterceptorReplyChannel } from './MatterSessionTransport.js';

export const NODE_COMMAND_KINDS: readonly string[] = [
  MatterCommandKind.ClusterRead,
  MatterCommandKind.ClusterWrite,
  MatterCommandKind.ClusterInvoke,
  MatterCommandKind.ClusterSubscribe,
  MatterCommandKind.OpenCommissioningWindow,
  MatterCommandKind.RevokeCommissioningWindow,
  MatterCommandKind.CameraProvideOffer,
  MatterCommandKind.CameraProvideIceCandidates,
  MatterCommandKind.CameraEndSession,
  MatterCommandKind.OtaAvailable,
  MatterCommandKind.OtaStart,
  MatterCommandKind.OtaStatus,
  MatterCommandKind.OtaCancel,
];

export const MAX_QUEUED_PER_NODE = 256;

export const MAX_QUEUE_WAIT_MS = 10_000;

const STALE_MESSAGE = 'the command waited too long for its node and was not run';

const QUEUE_FULL_MESSAGE = 'too many commands were already waiting for this node';

interface Lane {
  tail: Promise<void>;
  pending: number;
}

interface Entry {
  readonly command: AdapterCommand;
  readonly controller: AbortController;
  readonly generation: number;
  readonly queuedAt: number;
  started: boolean;
}

export class NodeCommandLanes implements InboundInterceptor {
  private readonly lanes = new Map<string, Lane>();
  private readonly entries = new Set<Entry>();
  private readonly lost: Entry[] = [];
  private deduplicator = new MessageDeduplicator();
  private generation = 0;
  private latestReply: InterceptorReplyChannel | undefined;

  constructor(
    private readonly owner: Pick<MatterSessionOwner, 'handleCommand'>,
    private readonly maxQueuedPerNode: number = MAX_QUEUED_PER_NODE,
    private readonly log: (level: 'info' | 'warn', message: string, fields?: Record<string, unknown>) => void = () => {},
    private readonly maxQueueWaitMs: number = MAX_QUEUE_WAIT_MS,
    private readonly now: () => number = () => performance.now(),
  ) {}

  intercept(envelope: SessionEnvelope, reply: InterceptorReplyChannel): boolean {
    this.adoptSession(reply);
    this.answerLost();
    if (envelope.type !== 'command') return false;
    const read = SessionProtocol.tryReadCommand(envelope);
    if (!read.isSuccess) return false;
    const command = read.payload;
    if (!NODE_COMMAND_KINDS.includes(command.commandKind)) return false;
    const node = nodeOf(command);
    if (node === undefined) return false;

    void reply.sendEnvelope(SessionProtocol.createAck(envelope.messageId)).catch(() => {});
    if (!this.deduplicator.trySee(envelope.messageId)) return true;

    const lane = this.lanes.get(node) ?? { tail: Promise.resolve(), pending: 0 };
    if (lane.pending >= this.maxQueuedPerNode) {
      this.log('warn', 'a node has too many queued commands; the command was refused', { kind: command.commandKind });
      const refusal = typedFailure(command.correlationId, {}, CommandRefusal.Busy, QUEUE_FULL_MESSAGE, performance.now());
      void reply.sendEnvelope(SessionProtocol.createCommandResponse(refusal)).catch(() => {});
      return true;
    }

    const entry: Entry = { command, controller: new AbortController(), generation: this.generation, queuedAt: this.now(), started: false };
    this.entries.add(entry);
    lane.pending += 1;
    this.lanes.set(node, lane);
    lane.tail = lane.tail
      .then(() => this.serve(entry))
      .catch(() => {})
      .finally(() => {
        this.entries.delete(entry);
        lane.pending -= 1;
        if (lane.pending === 0 && this.lanes.get(node) === lane) this.lanes.delete(node);
      });
    return true;
  }

  onTransportEnded(): void {
    this.endSession(undefined);
  }

  private adoptSession(reply: InterceptorReplyChannel): void {
    if (reply !== this.latestReply) this.endSession(reply);
  }

  private endSession(next: InterceptorReplyChannel | undefined): void {
    const previous = this.generation;
    this.latestReply = next;
    this.deduplicator = new MessageDeduplicator();
    this.generation += 1;
    for (const entry of this.entries) {
      if (entry.generation !== previous) continue;
      entry.controller.abort();
      if (!entry.started) this.lost.push(entry);
    }
  }

  private answerLost(): void {
    const reply = this.latestReply;
    for (const entry of this.lost.splice(0)) {
      const response = typedFailure(
        entry.command.correlationId,
        {},
        CommandRefusal.SessionLost,
        'the session ended before this command started',
        performance.now(),
      );
      void reply?.sendEnvelope(SessionProtocol.createCommandResponse(response)).catch(() => {});
    }
  }

  private async serve(entry: Entry): Promise<void> {
    if (entry.generation !== this.generation) return;
    const waited = this.now() - entry.queuedAt;
    if (waited > this.maxQueueWaitMs) {
      this.log('warn', 'a node command waited too long in its lane and was refused', {
        kind: entry.command.commandKind,
        waitedMs: waited,
      });
      await this.send(typedFailure(entry.command.correlationId, {}, CommandRefusal.Busy, STALE_MESSAGE, performance.now()));
      return;
    }
    entry.started = true;
    let response: AdapterCommandResponse;
    try {
      response = await this.owner.handleCommand(entry.command, entry.controller.signal);
    } catch (error) {
      response = {
        correlationId: entry.command.correlationId,
        success: false,
        errorCode: 'handler_error',
        errorMessage: error instanceof Error ? error.message : String(error),
      };
    }
    if (entry.generation !== this.generation) return;
    await this.send(response);
  }

  private async send(response: AdapterCommandResponse): Promise<void> {
    try {
      await this.latestReply?.sendEnvelope(SessionProtocol.createCommandResponse(response));
    } catch (error) {
      this.log('warn', 'a node command response could not be sent', {
        correlationId: response.correlationId,
        error: String(error),
      });
    }
  }
}

function nodeOf(command: AdapterCommand): string | undefined {
  try {
    return String(readBigInt(parsePayload(command.payloadJson), 'nodeId'));
  } catch {
    return undefined;
  }
}
