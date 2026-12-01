import { randomBytes } from 'node:crypto';
import { rm } from 'node:fs/promises';

import { DataNamespace, MemoryStorageDriver, Millis, StorageError } from '@matter/main';
import { GeneralDiagnosticsServer } from '@matter/main/behaviors/general-diagnostics';
import { describe, expect, it, vi } from 'vitest';

import {
  ReeveKvStorageDriver,
  ReeveKvStore,
  REEVE_KV_DRIVER_ID,
} from '../src/storage/ReeveKvStorageDriver.js';
import {
  MatterKvConflictError,
  MatterKvRpc,
  MatterKvTransientError,
  MatterKvUnavailableError,
} from '../src/storage/MatterKvRpc.js';

function fakeRpc(writerId = 'aaaaaaaa-0000-0000-0000-000000000001'): MatterKvRpc & {
  saves: number;
  checks: number;
  generation: number;
  storedBy: string;
  stored?: Uint8Array;
} {
  const state = {
    writerId,
    saves: 0,
    stored: undefined as Uint8Array | undefined,
    generation: 0,
    async load() {
      return { generation: state.generation, writerId, store: state.stored };
    },
    checks: 0,
    storedBy: writerId,
    async check(expected: number) {
      state.checks += 1;
      if (expected !== state.generation) throw new MatterKvConflictError(expected, state.generation, state.storedBy);
    },
    async save(expected: number, bytes: Uint8Array) {
      state.saves += 1;
      if (expected !== state.generation) throw new MatterKvConflictError(expected, state.generation, state.storedBy);
      state.stored = bytes;
      state.generation += 1;
      return state.generation;
    },
  };
  return state as unknown as MatterKvRpc & {
    saves: number;
    checks: number;
    generation: number;
    storedBy: string;
    stored?: Uint8Array;
  };
}

describe('ReeveKvStorageDriver', () => {
  it('keys namespaces by their IDENTIFIER, not by String(namespace)', async () => {
    expect(String(new DataNamespace('reeve-matter'))).toBe('[object Object]');

    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    const impl = ReeveKvStorageDriver.implementation(store);

    const a = await impl.create(new DataNamespace('alpha') as never, { kind: REEVE_KV_DRIVER_ID });
    const b = await impl.create(new DataNamespace('beta') as never, { kind: REEVE_KV_DRIVER_ID });

    a.set(['ctx'], 'k', 'from-alpha');
    b.set(['ctx'], 'k', 'from-beta');

    expect(a.get(['ctx'], 'k')).toBe('from-alpha');
    expect(b.get(['ctx'], 'k'), 'beta must not read alpha through a shared bucket').toBe('from-beta');
  });

  it('refuses a namespace it cannot identify rather than sharing a bucket', async () => {
    const store = new ReeveKvStore({ rpc: fakeRpc(), commitDelayMs: 5 });
    const impl = ReeveKvStorageDriver.implementation(store);

    await expect(impl.create({} as never, { kind: REEVE_KV_DRIVER_ID })).rejects.toBeInstanceOf(
      StorageError,
    );
  });

  it('says a corrupt store is unreadable without quoting the text around the fault, which is key material', async () => {
    const rpc = fakeRpc();
    rpc.stored = new TextEncoder().encode('{"schema":1,"namespaces":{"k":"00112233445566778899aabbccddeeff",@}}');
    rpc.generation = 1;
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });

    const failure = await store.load().then(
      () => undefined,
      (error: unknown) => error,
    );

    expect(failure).toBeInstanceOf(StorageError);
    expect(String(failure)).toContain('not readable');
    expect(String(failure)).not.toMatch(/[0-9a-f]{6}/);
  });

  it('survives a commit that throws — the chain must not stay rejected', async () => {
    const rpc = fakeRpc();
    const log = vi.fn();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5, log });

    await store.load();
    const memory = store.memoryFor('reeve-matter');
    memory.set(['ctx'], 'ok', 1);
    store.markDirty();
    await store.flush();
    expect(rpc.saves).toBe(1);

    const broken = { toJSON() { throw new Error('encode blew up'); } };
    memory.set(['ctx'], 'bad', broken as never);
    store.markDirty();
    await store.flush().catch(() => undefined);

    memory.delete(['ctx'], 'bad');
    memory.set(['ctx'], 'after', 2);
    store.markDirty();
    await store.flush();

    expect(rpc.saves, 'a later commit must still reach the plugin').toBeGreaterThan(1);
  });

  it('hydrates ONCE even when two callers race the in-flight round trip', async () => {
    const rpc = fakeRpc();
    let release: () => void = () => {};
    const gate = new Promise<void>(resolve => (release = resolve));
    const loadSpy = vi.spyOn(rpc, 'load').mockImplementation(async () => {
      await gate;
      return { generation: 0, writerId: 'x', store: undefined };
    });

    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    const both = Promise.all([store.load(), store.load()]);
    release();
    await both;

    expect(loadSpy).toHaveBeenCalledTimes(1);
  });

  it('does not re-read the store on a second namespace open', async () => {
    const rpc = fakeRpc();
    const loadSpy = vi.spyOn(rpc, 'load');
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    const impl = ReeveKvStorageDriver.implementation(store);

    await impl.create(new DataNamespace('alpha') as never, { kind: REEVE_KV_DRIVER_ID });
    await impl.create(new DataNamespace('beta') as never, { kind: REEVE_KV_DRIVER_ID });

    expect(loadSpy).toHaveBeenCalledTimes(1);
  });

  it('round-trips every namespace through one persisted object', async () => {
    const rpc = fakeRpc();
    const first = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    const impl = ReeveKvStorageDriver.implementation(first);
    const a = await impl.create(new DataNamespace('alpha') as never, { kind: REEVE_KV_DRIVER_ID });
    const b = await impl.create(new DataNamespace('beta') as never, { kind: REEVE_KV_DRIVER_ID });
    a.set(['ctx'], 'k', 1n);
    b.set(['ctx'], 'k', new Uint8Array([7]));
    await first.flush();

    const second = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await second.load();
    expect(second.memoryFor('alpha').get(['ctx'], 'k')).toBe(1n);
    expect([...(second.memoryFor('beta').get(['ctx'], 'k') as Uint8Array)]).toEqual([7]);
  });

  it('keys the persisted store by a STABLE identifier, not by anything environmental', async () => {
    const { createMatterEnvironment, openMatterStorage } = await import('../src/matter/environment.js');
    const seen: string[] = [];

    for (const storagePath of ['/tmp/reeve-kv-ns-a', '/tmp/reeve-kv-ns-b']) {
      const rpc = fakeRpc();
      const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
      const environment = createMatterEnvironment({ store, storagePath, log: () => {} });
      const manager = await openMatterStorage(environment);
      manager.createContext('ctx').set('k', 'v');
      await store.flush();

      const envelope = JSON.parse(new TextDecoder().decode(rpc.stored!)) as {
        namespaces: Record<string, unknown>;
      };
      seen.push(...Object.keys(envelope.namespaces));
    }

    expect(seen).toEqual(['reeve-matter', 'reeve-matter']);
  });

  it('▶ PERSISTS a write that lands during the shutdown flush', async () => {
    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await store.load();

    const closing = store.close();
    store.memoryFor('reeve-matter').set(['nodes'], 'late', 'commissioned');
    store.markDirty();
    await closing;

    expect(rpc.saves, 'the late write must reach the plugin').toBeGreaterThan(0);
    const persisted = JSON.parse(new TextDecoder().decode(rpc.stored!)) as {
      namespaces: Record<string, Record<string, Record<string, unknown>>>;
    };
    expect(JSON.stringify(persisted.namespaces)).toContain('commissioned');
  });

  it('▶ PERSISTS a write that lands while the shutdown save is in flight', async () => {
    const rpc = fakeRpc();
    const lines: [string, string][] = [];
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5, log: (level, message) => lines.push([level, message]) });
    await store.load();
    store.memoryFor('reeve-matter').set(['nodes'], 'peer', 'commissioned');
    store.markDirty();

    const save = rpc.save.bind(rpc);
    let raced = false;
    rpc.save = async (expected, bytes) => {
      if (!raced) {
        raced = true;
        store.memoryFor('reeve-matter').set(['nodes'], 'late', 'in-flight');
        store.markDirty();
      }
      return save(expected, bytes);
    };
    await store.close();

    expect(new TextDecoder().decode(rpc.stored!)).toContain('in-flight');
    expect(lines.filter(([level]) => level === 'error')).toEqual([]);
  });

  it('▶ REPORTS the loss when the shutdown flush cannot land at all', async () => {
    const rpc = fakeRpc();
    rpc.save = async () => {
      throw new Error('the plugin is gone');
    };
    const lines: [string, string][] = [];
    const store = new ReeveKvStore({
      rpc,
      commitDelayMs: 5,
      retryDelaysMs: [1],
      log: (level, message) => lines.push([level, message]),
    });
    await store.load();

    store.memoryFor('reeve-matter').set(['nodes'], 'doomed', 'value');
    store.markDirty();
    await store.close();

    expect(
      lines.some(([level, message]) => level === 'error' && /unpersisted/i.test(message)),
      'a write that could not be persisted at shutdown must be reported',
    ).toBe(true);
  });

  it('does not send the plugin a store it already holds', async () => {
    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await store.load();
    const memory = store.memoryFor('reeve-matter');
    memory.set(['nodes'], 'peer', 'commissioned');
    store.markDirty();
    await store.flush();

    memory.set(['nodes'], 'peer', 'commissioned');
    store.markDirty();
    await store.flush();

    expect(rpc.saves).toBe(1);
  });

  it('does not write back a loaded store that nothing changed, not even at shutdown', async () => {
    const rpc = fakeRpc();
    const first = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await first.load();
    first.memoryFor('reeve-matter').set(['nodes'], 'peer', 1n);
    first.markDirty();
    await first.flush();

    const second = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await second.load();
    second.memoryFor('reeve-matter').set(['nodes'], 'peer', 1n);
    second.markDirty();
    await second.close();

    expect(rpc.saves).toBe(1);
  });

  it('lets a peer attribute report ride with the next real change instead of saving on its own', async () => {
    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await store.load();
    const memory = store.memoryFor('reeve-matter');
    memory.set(['nodes', 'peer1', 'endpoints', '0', 'commissioning'], 'addresses', ['fe80::1']);
    store.markDirty();
    await store.flush();
    expect(rpc.saves).toBe(1);

    memory.set(['nodes', 'peer1', 'endpoints', '1', '8'], 'currentLevel', 10);
    store.markDirty();
    await store.flush();
    expect(rpc.saves, 'a cache matter.js fills for the first time is saved at once').toBe(2);

    for (const level of [20, 30]) {
      memory.set(['nodes', 'peer1', 'endpoints', '1', '8'], 'currentLevel', level);
      store.markDirty();
      await store.flush();
    }
    expect(rpc.saves, 'a later attribute report alone must not ship the store').toBe(2);

    memory.set(['nodes', 'peer1', 'endpoints', '1', '8'], 'onLevel', 254);
    store.markDirty();
    await store.flush();
    expect(rpc.saves, 'an attribute the cache did not hold before is saved at once').toBe(3);

    memory.set(['nodes', 'peer2', 'endpoints', '0', 'commissioning'], 'addresses', ['fe80::2']);
    store.markDirty();
    await store.flush();

    expect(rpc.saves).toBe(4);
    const saved = new TextDecoder().decode(rpc.stored!);
    expect(saved).toContain('fe80::2');
    expect(saved, 'the attribute cache rides along, so matter.js finds it after a restart').toContain('"currentLevel":30');
  });

  it('does not re-encode the store for attribute reports and counter ticks alone', async () => {
    vi.useFakeTimers();
    try {
      const rpc = fakeRpc();
      const store = new ReeveKvStore({ rpc, commitDelayMs: 1_000 });
      const driver = await ReeveKvStorageDriver.implementation(store).create('reeve-matter' as never, {
        kind: REEVE_KV_DRIVER_ID,
      });
      driver.set(['nodes', 'peer1', 'endpoints', '1', '8'], { currentLevel: 10 });
      driver.set(['root', 'generalDiagnostics'], 'totalOperationalHoursCounter', 1);
      await vi.advanceTimersByTimeAsync(1_000);
      expect(rpc.saves).toBe(1);
      const encodes = vi.spyOn(TextEncoder.prototype, 'encode');

      for (let level = 11; level < 20; level++) {
        driver.set(['nodes', 'peer1', 'endpoints', '1', '8'], 'currentLevel', level);
        driver.set(['root', 'generalDiagnostics'], 'totalOperationalHoursCounter', level);
        await vi.advanceTimersByTimeAsync(1_000);
      }
      expect(encodes, 'nothing the plugin must hold changed, so nothing is encoded').not.toHaveBeenCalled();

      driver.set(['nodes', 'peer1', 'endpoints', '1', '8'], 'onLevel', 254);
      await vi.advanceTimersByTimeAsync(1_000);
      expect(rpc.saves, 'a new attribute still saves, carrying the values that rode along').toBe(2);
      expect(new TextDecoder().decode(rpc.stored!)).toContain('"currentLevel":19');
      encodes.mockRestore();
    } finally {
      vi.useRealTimers();
    }
  });

  it('saves at once when an attribute or a whole cache disappears', async () => {
    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await store.load();
    const memory = store.memoryFor('reeve-matter');
    memory.set(['nodes', 'peer1', 'endpoints', '1', '8'], { currentLevel: 10, onLevel: 254 });
    memory.set(['nodes', 'peer1', 'endpoints', '1', '6'], 'onOff', true);
    store.markDirty();
    await store.flush();
    expect(rpc.saves).toBe(1);

    memory.delete(['nodes', 'peer1', 'endpoints', '1', '8'], 'onLevel');
    store.markDirty();
    await store.flush();
    expect(rpc.saves, 'an attribute leaving the cache is saved at once').toBe(2);

    memory.clearAll(['nodes', 'peer1', 'endpoints', '1', '6']);
    store.markDirty();
    await store.flush();
    expect(rpc.saves, 'a cache leaving the store is saved at once').toBe(3);
    expect(new TextDecoder().decode(rpc.stored!)).not.toContain('onOff');
  });

  it('persists an attribute-only change at shutdown, where there is no next change to ride with', async () => {
    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await store.load();
    const memory = store.memoryFor('reeve-matter');
    memory.set(['nodes', 'peer1', 'endpoints', '0', 'commissioning'], 'addresses', ['fe80::1']);
    store.markDirty();
    await store.flush();
    memory.set(['nodes', 'peer1', 'endpoints', '1', '6'], 'onOff', false);
    store.markDirty();
    await store.flush();
    memory.set(['nodes', 'peer1', 'endpoints', '1', '6'], 'onOff', true);
    store.markDirty();
    await store.flush();
    expect(rpc.saves).toBe(2);

    await store.close();

    expect(rpc.saves).toBe(3);
    expect(new TextDecoder().decode(rpc.stored!)).toContain('"onOff":true');
  });

  it('stops on a store too large for one frame instead of sending it', async () => {
    const sent: unknown[] = [];
    const wire = new MatterKvRpc({
      sendRequest: async payload => {
        sent.push(payload);
        return true;
      },
    });
    const rpc = Object.assign(fakeRpc(), { save: (expected: number, bytes: Uint8Array) => wire.save(expected, bytes) });
    const fatal = vi.fn();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5, onFatal: fatal });
    await store.load();

    store.memoryFor('reeve-matter').set(['nodes'], 'blob', randomBytes(1024 * 1024).toString('base64'));
    store.markDirty();
    await store.flush();

    expect(sent, 'the oversized save must never reach the wire').toEqual([]);
    expect(fatal).toHaveBeenCalledOnce();
    expect(String(fatal.mock.calls[0]![0])).toContain('compresses to');
  });

  it('lets the operational-hours counter ride with the next real change instead of saving on its own', async () => {
    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await store.load();
    const memory = store.memoryFor('reeve-matter');
    memory.set(['nodes'], 'peer', 'commissioned');
    store.markDirty();
    await store.flush();

    memory.set(['root', 'generalDiagnostics'], 'totalOperationalHoursCounter', 300_000);
    store.markDirty();
    await store.flush();
    expect(rpc.saves, 'the counter alone must not reach the plugin').toBe(1);

    memory.set(['nodes'], 'another', 'commissioned');
    store.markDirty();
    await store.flush();
    expect(rpc.saves).toBe(2);
    expect(new TextDecoder().decode(rpc.stored!)).toContain('300000');
  });

  it('persists a counter-only change at shutdown, where there is no next change to ride with', async () => {
    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await store.load();
    const memory = store.memoryFor('reeve-matter');
    memory.set(['nodes'], 'peer', 'commissioned');
    store.markDirty();
    await store.flush();
    memory.set(['root', 'generalDiagnostics'], 'totalOperationalHoursCounter', 600_000);
    store.markDirty();
    await store.flush();

    await store.close();

    expect(rpc.saves).toBe(2);
    expect(new TextDecoder().decode(rpc.stored!)).toContain('600000');
  });

  it('recognises the counter matter.js itself advances on the controller node as incidental', async () => {
    const { createMatterEnvironment } = await import('../src/matter/environment.js');
    const { createControllerNode } = await import('../src/matter/controllerNode.js');
    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    const storagePath = `/tmp/reeve-kv-incidental-${process.pid}-${Date.now()}`;
    const environment = createMatterEnvironment({ store, storagePath, log: () => {} });
    const node = await createControllerNode({ environment, port: 0, log: () => {} });
    try {
      await node.setStateOf(GeneralDiagnosticsServer, { totalOperationalHoursCounter: Millis(1) });
      await store.flush();
      const before = rpc.saves;
      const writes = vi.spyOn(store, 'markDirty');

      await node.setStateOf(GeneralDiagnosticsServer, { totalOperationalHoursCounter: Millis(123_456_789) });
      await store.flush();

      expect(writes, 'matter.js must have written the counter through the driver').toHaveBeenCalled();
      expect(rpc.saves).toBe(before);
    } finally {
      await node.close();
      await rm(storagePath, { recursive: true, force: true });
    }
  });

  it('saves a write that landed before hydration finished', async () => {
    const rpc = fakeRpc();
    const first = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    await first.load();
    first.memoryFor('alpha').set(['ctx'], 'k', 1);
    first.markDirty();
    await first.flush();

    const second = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    second.memoryFor('beta').set(['ctx'], 'early', 'written before load');
    second.markDirty();
    await second.load();
    await second.flush();

    expect(new TextDecoder().decode(rpc.stored!)).toContain('written before load');
  });

  it('stops on the ownership probe when another writer has taken the store, without saving', async () => {
    const rpc = fakeRpc();
    const onFatal = vi.fn();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5, probeIntervalMs: 5, onFatal });
    await store.load();
    rpc.generation = 3;
    rpc.storedBy = 'bbbbbbbb-0000-0000-0000-000000000002';

    await vi.waitFor(() => expect(onFatal).toHaveBeenCalledOnce());

    expect(onFatal.mock.calls[0]![0]).toBeInstanceOf(MatterKvConflictError);
    expect(rpc.saves).toBe(0);
  });

  it('stops on the ownership probe when the plugin refuses the check, without saving', async () => {
    const rpc = fakeRpc();
    const onFatal = vi.fn();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5, probeIntervalMs: 5, onFatal });
    await store.load();
    rpc.check = async () => {
      throw new MatterKvUnavailableError('the plugin rejected check as malformed: bad');
    };

    await vi.waitFor(() => expect(onFatal).toHaveBeenCalledOnce());

    expect(onFatal.mock.calls[0]![0]).toBeInstanceOf(MatterKvUnavailableError);
    expect(rpc.saves).toBe(0);
  });

  it('adopts the generation when the probe finds its own lost save, and writes the current state over it', async () => {
    const rpc = fakeRpc();
    const onFatal = vi.fn();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5, probeIntervalMs: 5, onFatal });
    await store.load();
    store.memoryFor('reeve-matter').set(['nodes'], 'peer', 'current');
    rpc.generation = 4;

    await vi.waitFor(() => expect(store.currentGeneration).toBe(5));

    expect(onFatal).not.toHaveBeenCalled();
    expect(new TextDecoder().decode(rpc.stored!)).toContain('current');
    await store.close();
  });

  it('saves again after a failed save, even once the state is back to what was stored before it', async () => {
    const rpc = fakeRpc();
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5, retryDelaysMs: [1] });
    await store.load();
    const memory = store.memoryFor('reeve-matter');
    memory.set(['nodes'], 'peer', 'kept');
    store.markDirty();
    await store.flush();

    const save = rpc.save.bind(rpc);
    rpc.save = async (expected, bytes) => {
      rpc.save = save;
      await save(expected, bytes);
      memory.delete(['nodes'], 'abandoned');
      throw new MatterKvTransientError('the save landed; its reply did not');
    };
    memory.set(['nodes'], 'abandoned', 'half-commissioned');
    store.markDirty();
    await store.flush();

    expect(new TextDecoder().decode(rpc.stored!)).not.toContain('half-commissioned');
  });

  it('exposes an empty MemoryStorageDriver for a namespace nobody has written', () => {
    const store = new ReeveKvStore({ rpc: fakeRpc(), commitDelayMs: 5 });
    expect(store.memoryFor('never-used')).toBeInstanceOf(MemoryStorageDriver);
    expect(store.memoryFor('never-used').keys([])).toEqual([]);
  });
});
