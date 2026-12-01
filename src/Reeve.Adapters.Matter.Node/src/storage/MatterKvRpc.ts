import { randomUUID } from 'node:crypto';
import { gunzipSync, gzipSync } from 'node:zlib';

import type { SessionEnvelope } from '@reeve-iot/workload-client';
import { SessionProtocol } from '@reeve-iot/workload-client';

import {
  MatterDataKind,
  MatterKvErrorCode,
  MatterKvOp,
  MatterReverseCommandKind,
  type MatterKvRequest,
  type MatterKvResponse,
} from '../protocol/matterSessionFrames.js';
import type { InboundInterceptor, InterceptorReplyChannel } from '../session/MatterSessionTransport.js';

export const EMPTY_GUID = '00000000-0000-0000-0000-000000000000';

const GATEWAY_FRAME_LIMIT_BYTES = 1024 * 1024;

const FRAME_ENVELOPE_ALLOWANCE_BYTES = 16 * 1024;

const GZIP_MAGIC = [0x1f, 0x8b] as const;

/**
 * The most a stored fabric may inflate to. A frame carries at most 1 MiB of gzip, which can inflate a thousandfold, so
 * an unbounded gunzip of a corrupt or hostile reply could take the adapter past its memory limit. A real fabric store is
 * a few megabytes even with hundreds of nodes.
 */
export const MAX_INFLATED_STORE_BYTES = 64 * 1024 * 1024;

export interface KvLoadResult {
  readonly generation: number;
  readonly writerId: string;
  readonly store: Uint8Array | undefined;
}

export class MatterKvConflictError extends Error {
  constructor(
    readonly expectedGeneration: number,
    readonly actualGeneration: number,
    readonly actualWriterId: string,
  ) {
    super(
      `The Matter store was written by another adapter process: expected generation ` +
        `${expectedGeneration}, the plugin holds ${actualGeneration} written by ${actualWriterId}. ` +
        `Two adapter replicas cannot share one fabric; this process must stop writing.`,
    );
    this.name = 'MatterKvConflictError';
  }
}

export class MatterKvUnavailableError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'MatterKvUnavailableError';
  }
}

export class MatterKvTransientError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'MatterKvTransientError';
  }
}

export interface MatterKvRpcOptions {
  readonly sendRequest: (payload: MatterKvRequest) => Promise<boolean>;
  readonly timeoutMs?: number;
  readonly log?: (level: 'info' | 'warn' | 'error', message: string, fields?: Record<string, unknown>) => void;
}

export class MatterKvRpc implements InboundInterceptor {
  readonly writerId: string = randomUUID();

  private readonly pending = new Map<string, (response: MatterKvResponse) => void>();
  private readonly timeoutMs: number;

  constructor(private readonly options: MatterKvRpcOptions) {
    this.timeoutMs = options.timeoutMs ?? 15_000;
  }

  get inFlight(): number {
    return this.pending.size;
  }

  async load(): Promise<KvLoadResult> {
    const response = await this.exchange({
      requestId: randomUUID(),
      op: MatterKvOp.Load,
      expectedGeneration: 0,
      writerId: this.writerId,
    });
    return {
      generation: response.generation,
      writerId: response.writerId ?? EMPTY_GUID,
      store: decodeStore(response.store),
    };
  }

  async save(expectedGeneration: number, store: Uint8Array): Promise<number> {
    if (store.byteLength > MAX_INFLATED_STORE_BYTES) {
      throw new MatterKvUnavailableError(
        `the Matter store is ${store.byteLength} bytes, more than the ${MAX_INFLATED_STORE_BYTES} bytes a load accepts; ` +
          'refusing a save that could not be loaded back',
      );
    }
    const encoded = gzipSync(store).toString('base64');
    if (encoded.length > GATEWAY_FRAME_LIMIT_BYTES - FRAME_ENVELOPE_ALLOWANCE_BYTES) {
      throw new MatterKvUnavailableError(
        `the Matter store compresses to ${encoded.length} bytes of base64, more than one frame to the gateway can ` +
          `carry (${GATEWAY_FRAME_LIMIT_BYTES} bytes); refusing a save the gateway would close the session on`,
      );
    }
    const response = await this.exchange({
      requestId: randomUUID(),
      op: MatterKvOp.Save,
      expectedGeneration,
      writerId: this.writerId,
      store: encoded,
    });
    return response.generation;
  }

  async check(expectedGeneration: number): Promise<void> {
    const request: MatterKvRequest = {
      requestId: randomUUID(),
      op: MatterKvOp.Check,
      expectedGeneration,
      writerId: this.writerId,
    };
    const response = await this.roundTrip(request);
    if (!response.success) {
      throw toError(request, response);
    }
  }

  intercept(envelope: SessionEnvelope, reply: InterceptorReplyChannel): boolean {
    if (envelope.type !== 'command') {
      return false;
    }
    const read = SessionProtocol.tryReadCommand(envelope);
    if (!read.isSuccess || read.payload.commandKind !== MatterReverseCommandKind.KvResponse) {
      return false;
    }

    const command = read.payload;
    void this.send(reply, SessionProtocol.createAck(envelope.messageId));

    let resolved = false;
    try {
      const payload = parseResponse(command.payloadJson);
      const waiter = payload === undefined ? undefined : this.pending.get(payload.requestId);
      if (waiter !== undefined && payload !== undefined) {
        this.pending.delete(payload.requestId);
        waiter(payload);
        resolved = true;
      } else {
        this.options.log?.('info', 'kv reply had no waiter (late or redelivered)', {
          correlationId: command.correlationId,
        });
      }
    } finally {
      void this.send(
        reply,
        SessionProtocol.createCommandResponse({
          correlationId: command.correlationId,
          success: resolved,
          ...(resolved ? {} : { errorCode: 'no_pending_kv_request' }),
        }),
      );
    }
    return true;
  }

  onTransportEnded(reason: string): void {
    this.failAllInFlight(reason);
  }

  failAllInFlight(reason: string): void {
    for (const [requestId, waiter] of [...this.pending]) {
      this.pending.delete(requestId);
      waiter({
        requestId,
        success: false,
        generation: 0,
        errorCode: MatterKvErrorCode.Internal,
        errorMessage: reason,
      });
    }
  }

  private async send(reply: InterceptorReplyChannel, envelope: SessionEnvelope): Promise<void> {
    try {
      await reply.sendEnvelope(envelope);
    } catch (error) {
      this.options.log?.('warn', 'kv reply acknowledgement could not be sent', { error: String(error) });
    }
  }

  private async exchange(request: MatterKvRequest): Promise<MatterKvResponse> {
    const response = await this.roundTrip(request);

    if (response.success) {
      return response;
    }
    throw toError(request, response);
  }

  private async roundTrip(request: MatterKvRequest): Promise<MatterKvResponse> {
    const settled = new Promise<MatterKvResponse>(resolve => {
      this.pending.set(request.requestId, resolve);
    });

    let delivered: boolean;
    try {
      delivered = await this.options.sendRequest(request);
    } catch (error) {
      this.pending.delete(request.requestId);
      throw new MatterKvTransientError(`could not send ${request.op}: ${String(error)}`);
    }
    if (!delivered) {
      this.pending.delete(request.requestId);
      throw new MatterKvTransientError(
        `no live session to send ${request.op} on — the frame was dropped`,
      );
    }

    const timer = setTimeout(() => {
      const waiter = this.pending.get(request.requestId);
      if (waiter === undefined) return;
      this.pending.delete(request.requestId);
      waiter({
        requestId: request.requestId,
        success: false,
        generation: 0,
        errorCode: MatterKvErrorCode.Internal,
        errorMessage: `the plugin did not answer ${request.op} within ${this.timeoutMs} ms`,
      });
    }, this.timeoutMs);
    timer.unref();

    try {
      return await settled;
    } finally {
      clearTimeout(timer);
    }
  }
}

export function kvRequestDataKind(): string {
  return MatterDataKind.KvRequest;
}

function decodeStore(base64: string | undefined): Uint8Array | undefined {
  if (base64 === undefined || base64 === '') {
    return undefined;
  }
  const wire = Buffer.from(base64, 'base64');
  const buffer = wire[0] === GZIP_MAGIC[0] && wire[1] === GZIP_MAGIC[1] ? gunzipSync(wire, { maxOutputLength: MAX_INFLATED_STORE_BYTES }) : wire;
  return new Uint8Array(buffer.buffer, buffer.byteOffset, buffer.byteLength);
}

function parseResponse(payloadJson: string | undefined): MatterKvResponse | undefined {
  if (payloadJson === undefined || payloadJson === '') {
    return undefined;
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(payloadJson);
  } catch {
    return undefined;
  }
  if (typeof parsed !== 'object' || parsed === null) {
    return undefined;
  }
  const record = parsed as Record<string, unknown>;
  if (typeof record['requestId'] !== 'string' || typeof record['success'] !== 'boolean') {
    return undefined;
  }
  return {
    requestId: record['requestId'],
    success: record['success'],
    generation: typeof record['generation'] === 'number' ? record['generation'] : 0,
    ...(typeof record['writerId'] === 'string' ? { writerId: record['writerId'] } : {}),
    ...(typeof record['store'] === 'string' ? { store: record['store'] } : {}),
    ...(typeof record['errorCode'] === 'string' ? { errorCode: record['errorCode'] } : {}),
    ...(typeof record['errorMessage'] === 'string' ? { errorMessage: record['errorMessage'] } : {}),
  };
}

function toError(request: MatterKvRequest, response: MatterKvResponse): Error {
  switch (response.errorCode) {
    case MatterKvErrorCode.GenerationConflict:
      return new MatterKvConflictError(request.expectedGeneration, response.generation, response.writerId ?? EMPTY_GUID);
    case MatterKvErrorCode.StorageUnavailable:
      return new MatterKvUnavailableError(
        response.errorMessage ??
          'The Matter plugin cannot persist adapter storage (the `storage` capability may not be granted).',
      );
    case MatterKvErrorCode.MalformedRequest:
      return new MatterKvUnavailableError(
        `the plugin rejected ${request.op} as malformed: ${response.errorMessage ?? '(no detail)'}`,
      );
    default:
      return new MatterKvTransientError(
        `${request.op} failed: ${response.errorCode ?? 'unknown'} ${response.errorMessage ?? ''}`.trim(),
      );
  }
}
