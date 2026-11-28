import { afterEach, describe, expect, it, vi } from 'vitest';
import { Environment, StorageService } from '@matter/main';
import { DclCertificateService } from '@matter/main/protocol';
import { ReeveKvStore } from '../src/storage/ReeveKvStorageDriver.js';
import type { MatterKvRpc } from '../src/storage/MatterKvRpc.js';

import {
  closeDclCertificateService,
  closeMatterEnvironment,
  createMatterEnvironment,
  ensureDclCertificateService,
  openMatterStorage,
} from '../src/matter/environment.js';

describe('storage bootstrap environment cleanup', () => {
  afterEach(async () => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
    await closeDclCertificateService();
  });

  it('releases each failed attempt and creates a healthy DCL service after storage recovers', async () => {
    vi.useFakeTimers();
    vi.stubGlobal('fetch', vi.fn(async () => { throw new Error('offline'); }));
    let loads = 0;
    const store = {
      load: vi.fn(async () => {
        loads++;
        if (loads === 1) throw new Error('temporary storage failure');
        return { generation: 1, writerId: 'test', store: undefined };
      }),
      save: vi.fn(async () => undefined),
    };
    const options = {
      store: store as never,
      storagePath: '/tmp/reeve-matter-test',
      attestationMode: 'production' as const,
      log: () => undefined,
    };
    const baselineTimers = vi.getTimerCount();
    const first = createMatterEnvironment(options);
    try {
      await openMatterStorage(first);
      throw new Error('first storage load should fail');
    } catch (error) {
      expect(String(error)).toContain('temporary storage failure');
    }
    await closeMatterEnvironment(first);
    expect(first.owns(StorageService)).toBe(false);
    expect(vi.getTimerCount()).toBe(baselineTimers);

    for (let attempt = 0; attempt < 19; attempt++) {
      const failed = createMatterEnvironment(options);
      await closeMatterEnvironment(failed);
      expect(vi.getTimerCount()).toBe(baselineTimers);
    }

    const recovered = createMatterEnvironment(options);
    await openMatterStorage(recovered);
    ensureDclCertificateService(options);
    const dcl = Environment.default.get(DclCertificateService);
    await dcl.construction.ready;
    expect(store.load).toHaveBeenCalledTimes(2);
    await closeMatterEnvironment(recovered);
    await closeDclCertificateService();
    expect(vi.getTimerCount()).toBe(baselineTimers);
  });

  it('keeps production DCL certificates out of the persisted reeve-kv store', async () => {
    vi.useFakeTimers();
    vi.stubGlobal('fetch', vi.fn(async () => { throw new Error('offline'); }));
    let persisted: Uint8Array | undefined;
    const rpc = {
      load: vi.fn(async () => ({ generation: 0, writerId: 'test', store: undefined })),
      check: vi.fn(async () => undefined),
      save: vi.fn(async (_generation: number, bytes: Uint8Array) => {
        persisted = bytes;
        return 1;
      }),
    } as unknown as MatterKvRpc;
    const store = new ReeveKvStore({ rpc, commitDelayMs: 5 });
    const options = {
      store,
      storagePath: `/tmp/reeve-matter-dcl-${process.pid}`,
      attestationMode: 'production' as const,
      log: () => undefined,
    };
    const environment = createMatterEnvironment(options);
    try {
      const manager = await openMatterStorage(environment);
      manager.createContext('dcl-isolation').set('initialized', true);
      ensureDclCertificateService(options);
      const dcl = Environment.default.get(DclCertificateService);
      await dcl.construction.ready;
      manager.createContext('dcl-isolation').set('after-startup', true);
      await store.flush();

      expect(persisted, 'the reeve-kv driver must persist its store').toBeInstanceOf(Uint8Array);
      const envelope = JSON.parse(new TextDecoder().decode(persisted)) as {
        namespaces: Record<string, unknown>;
      };
      expect(envelope.namespaces).not.toHaveProperty('certificates');
    } finally {
      await closeMatterEnvironment(environment);
      await store.close();
    }
  });
});
