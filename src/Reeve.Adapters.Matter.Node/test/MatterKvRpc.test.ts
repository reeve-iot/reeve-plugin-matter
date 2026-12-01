import { randomBytes } from 'node:crypto';
import { gunzipSync, gzipSync } from 'node:zlib';

import { describe, expect, it } from 'vitest';

import {
  MatterKvErrorCode,
  MatterKvOp,
  MatterReverseCommandKind,
  type MatterKvRequest,
} from '../src/protocol/matterSessionFrames.js';
import {
  EMPTY_GUID,
  MAX_INFLATED_STORE_BYTES,
  MatterKvConflictError,
  MatterKvRpc,
  MatterKvTransientError,
  MatterKvUnavailableError,
} from '../src/storage/MatterKvRpc.js';
import type { InterceptorReplyChannel } from '../src/session/MatterSessionTransport.js';

interface Harness {
  readonly rpc: MatterKvRpc;
  readonly sent: MatterKvRequest[];
  readonly replies: unknown[];
  reply(body: Record<string, unknown>, overrideRequestId?: string): boolean;
}

function harness(options: { deliver?: boolean; timeoutMs?: number } = {}): Harness {
  const sent: MatterKvRequest[] = [];
  const replies: unknown[] = [];
  const channel: InterceptorReplyChannel = {
    sendEnvelope: async envelope => {
      replies.push(envelope);
    },
  };
  const rpc = new MatterKvRpc({
    sendRequest: async payload => {
      sent.push(payload);
      return options.deliver ?? true;
    },
    timeoutMs: options.timeoutMs ?? 200,
  });
  return {
    rpc,
    sent,
    replies,
    reply(body, overrideRequestId) {
      const requestId = overrideRequestId ?? sent.at(-1)!.requestId;
      return rpc.intercept(
        {
          messageId: 'm-1',
          type: 'command',
          payload: {
            commandKind: MatterReverseCommandKind.KvResponse,
            correlationId: requestId,
            payloadJson: JSON.stringify({ requestId, ...body }),
          },
        },
        channel,
      );
    },
  };
}

describe('MatterKvRpc', () => {
  it('mints one writer id per instance, not per request', async () => {
    const h = harness();
    const load = h.rpc.load();
    h.reply({ success: true, generation: 3, writerId: h.rpc.writerId });
    await load;

    const save = h.rpc.save(3, new Uint8Array([1]));
    h.reply({ success: true, generation: 4 });
    await save;

    expect(h.sent.map(r => r.writerId)).toEqual([h.rpc.writerId, h.rpc.writerId]);
    expect(h.rpc.writerId).not.toBe(EMPTY_GUID);
  });

  it('decodes a load payload from base64 and reports an absent store as undefined', async () => {
    const h = harness();
    const first = h.rpc.load();
    h.reply({ success: true, generation: 2, store: Buffer.from([9, 8, 7]).toString('base64') });
    await expect(first).resolves.toMatchObject({ generation: 2 });
    expect([...(await first).store!]).toEqual([9, 8, 7]);

    const second = h.rpc.load();
    h.reply({ success: true, generation: 0 });
    expect((await second).store).toBeUndefined();
  });

  it('sends the store compressed and as base64, because the C# side declares it byte[]', async () => {
    const h = harness();
    const store = new TextEncoder().encode(JSON.stringify({ nodes: Array.from({ length: 200 }, (_, i) => ({ peer: i, label: 'kitchen light' })) }));
    const save = h.rpc.save(1, store);
    h.reply({ success: true, generation: 2 });
    await save;

    const sent = h.sent.at(-1)!;
    expect(sent.op).toBe(MatterKvOp.Save);
    expect(sent.expectedGeneration).toBe(1);
    const wire = Buffer.from(sent.store!, 'base64');
    expect(wire.byteLength).toBeLessThan(store.byteLength / 4);
    expect(new Uint8Array(gunzipSync(wire))).toEqual(store);
  });

  it('loads back what it saved, compressed or not', async () => {
    const h = harness();
    const store = new TextEncoder().encode('{"schema":1,"namespaces":{}}');
    const save = h.rpc.save(1, store);
    h.reply({ success: true, generation: 2 });
    await save;
    const saved = h.sent.at(-1)!.store;

    const compressed = h.rpc.load();
    h.reply({ success: true, generation: 2, store: saved });
    expect((await compressed).store).toEqual(store);

    const plain = h.rpc.load();
    h.reply({ success: true, generation: 2, store: Buffer.from(store).toString('base64') });
    expect((await plain).store).toEqual(store);
  });

  it('refuses a loaded store that inflates past the cap instead of running out of memory', async () => {
    const h = harness();
    const bomb = gzipSync(Buffer.alloc(MAX_INFLATED_STORE_BYTES + 1));
    expect(bomb.byteLength).toBeLessThan(1024 * 1024);

    const load = h.rpc.load();
    h.reply({ success: true, generation: 2, store: bomb.toString('base64') });

    await expect(load).rejects.toThrow();
  });

  it('refuses a save larger than a load accepts, without sending it', async () => {
    const h = harness();

    await expect(h.rpc.save(1, new Uint8Array(MAX_INFLATED_STORE_BYTES + 1))).rejects.toBeInstanceOf(
      MatterKvUnavailableError,
    );
    expect(h.sent).toEqual([]);
  });

  it('refuses a save whose frame the gateway would close the session on, without sending it', async () => {
    const h = harness();
    const incompressible = new Uint8Array(randomBytes(1024 * 1024));

    await expect(h.rpc.save(1, incompressible)).rejects.toBeInstanceOf(MatterKvUnavailableError);
    expect(h.sent).toEqual([]);
  });

  it('answers a check without sending the store', async () => {
    const h = harness();
    const current = h.rpc.check(4);
    h.reply({ success: true, generation: 4 });
    await expect(current).resolves.toBeUndefined();
    expect(h.sent.at(-1)!.store).toBeUndefined();

    const stale = h.rpc.check(4);
    h.reply({ success: false, generation: 5, errorCode: MatterKvErrorCode.GenerationConflict });
    await expect(stale).rejects.toBeInstanceOf(MatterKvConflictError);
  });

  it('rejects a check the plugin refuses as malformed with an unavailable-storage error', async () => {
    const h = harness();
    const refused = h.rpc.check(4);
    h.reply({ success: false, generation: 0, errorCode: MatterKvErrorCode.MalformedRequest, errorMessage: 'bad' });

    await expect(refused).rejects.toBeInstanceOf(MatterKvUnavailableError);
  });

  it('maps a generation conflict to a TERMINAL error carrying both generations and the other writer', async () => {
    const h = harness();
    const save = h.rpc.save(4, new Uint8Array([1]));
    h.reply({
      success: false,
      generation: 9,
      writerId: 'ffffffff-0000-0000-0000-000000000009',
      errorCode: MatterKvErrorCode.GenerationConflict,
    });

    const error = await save.catch((e: unknown) => e);
    expect(error).toBeInstanceOf(MatterKvConflictError);
    expect((error as MatterKvConflictError).expectedGeneration).toBe(4);
    expect((error as MatterKvConflictError).actualGeneration).toBe(9);
    expect((error as MatterKvConflictError).actualWriterId).toBe('ffffffff-0000-0000-0000-000000000009');
  });

  it('splits plugin errors into TERMINAL and RETRYABLE, and never retries what cannot change', async () => {
    const h = harness();

    for (const code of [MatterKvErrorCode.StorageUnavailable, MatterKvErrorCode.MalformedRequest]) {
      const pending = h.rpc.load();
      h.reply({ success: false, errorCode: code, errorMessage: 'nope' });
      await expect(pending, code).rejects.toBeInstanceOf(MatterKvUnavailableError);
    }

    for (const code of [
      MatterKvErrorCode.MigrationInProgress,
      MatterKvErrorCode.Internal,
      'something-a-newer-plugin-invented',
    ]) {
      const pending = h.rpc.load();
      h.reply({ success: false, errorCode: code });
      await expect(pending, code).rejects.toBeInstanceOf(MatterKvTransientError);
    }
  });

  it('treats "no live session" as retryable rather than losing the write', async () => {
    const h = harness({ deliver: false });
    await expect(h.rpc.load()).rejects.toBeInstanceOf(MatterKvTransientError);
    expect(h.rpc.inFlight, 'an undelivered request must not stay pending').toBe(0);
  });

  it('times out an unanswered request instead of waiting forever', async () => {
    const h = harness({ timeoutMs: 50 });
    await expect(h.rpc.load()).rejects.toBeInstanceOf(MatterKvTransientError);
  });

  it('fails in-flight requests immediately when the session drops', async () => {
    const h = harness({ timeoutMs: 60_000 });
    const pending = h.rpc.load();
    expect(h.rpc.inFlight).toBe(1);

    h.rpc.failAllInFlight('the session faulted');

    await expect(pending).rejects.toBeInstanceOf(MatterKvTransientError);
    expect(h.rpc.inFlight).toBe(0);
  });

  it('ignores frames that are not a kv reply, so the client still sees them', () => {
    const h = harness();
    const channel: InterceptorReplyChannel = { sendEnvelope: async () => {} };

    expect(
      h.rpc.intercept({ messageId: 'm', type: 'heartbeat' }, channel),
      'a heartbeat must reach the client — swallowing it would stop the liveness answer',
    ).toBe(false);
    expect(
      h.rpc.intercept(
        {
          messageId: 'm',
          type: 'command',
          payload: { commandKind: 'matter.cluster.read', correlationId: 'c' },
        },
        channel,
      ),
      'an ordinary Matter op must reach the owner',
    ).toBe(false);
  });

  it('consumes a malformed kv reply rather than passing it on, and still answers the frame', async () => {
    const h = harness({ timeoutMs: 50 });
    const pending = h.rpc.load();
    const consumed = h.reply({}, 'not-a-known-request');
    expect(consumed).toBe(true);
    await expect(pending).rejects.toBeInstanceOf(MatterKvTransientError);

    const types = h.replies.map(r => (r as { type: string }).type);
    expect(types).toContain('ack');
    expect(types).toContain('commandResponse');
  });

  it('reports an unmatched reply as unsuccessful so the backend is not told it landed', async () => {
    const h = harness();
    h.reply({ success: true, generation: 1 }, 'ffffffff-ffff-ffff-ffff-ffffffffffff');

    const response = h.replies.find(r => (r as { type: string }).type === 'commandResponse') as {
      payload: { success: boolean; errorCode?: string };
    };
    expect(response.payload.success).toBe(false);
    expect(response.payload.errorCode).toBe('no_pending_kv_request');
  });
});
