import { createHash } from 'node:crypto';

import {
  MemoryStorageDriver,
  StorageDriver,
  StorageError,
  fromJson,
  toJson,
  type SupportedStorageTypes,
} from '@matter/main';

import {
  MatterKvConflictError,
  MatterKvUnavailableError,
  type MatterKvRpc,
} from './MatterKvRpc.js';

export const REEVE_KV_DRIVER_ID = 'reeve-kv';

export const REEVE_KV_SCHEMA = 1;

const PEER_ATTRIBUTE_CACHE_CONTEXT = /^nodes\.[^.]+\.endpoints\.\d+\.\d+$/;

export const INCIDENTAL_KEYS: ReadonlyMap<string, ReadonlySet<string>> = new Map([
  ['root.generalDiagnostics', new Set(['totalOperationalHoursCounter'])],
]);

interface PersistedEnvelope {
  readonly schema: number;
  readonly namespaces: Record<string, Record<string, Record<string, SupportedStorageTypes>>>;
}

export interface ReeveKvStoreOptions {
  readonly rpc: MatterKvRpc;
  readonly commitDelayMs?: number;
  readonly probeIntervalMs?: number;
  readonly retryDelaysMs?: readonly number[];
  readonly onFatal?: (error: Error) => void;
  readonly log?: (level: 'info' | 'warn' | 'error', message: string, fields?: Record<string, unknown>) => void;
}

export class ReeveKvStore {
  private readonly namespaces = new Map<string, MemoryStorageDriver>();
  private readonly commitDelayMs: number;
  private readonly retryDelaysMs: readonly number[];

  private generation = 0;
  private loaded = false;
  private loading: Promise<void> | undefined;
  private dirty = false;
  private persisted: { readonly full: string; readonly significant: string } | undefined;
  private closing = false;
  private closed = false;
  private fatal: Error | undefined;
  private commitTimer: NodeJS.Timeout | undefined;
  private probeTimer: NodeJS.Timeout | undefined;
  private probeQueued = false;
  private commitChain: Promise<void> = Promise.resolve();

  constructor(private readonly options: ReeveKvStoreOptions) {
    this.commitDelayMs = options.commitDelayMs ?? 1_000;
    this.retryDelaysMs = options.retryDelaysMs ?? [250, 1_000, 4_000, 15_000];
  }

  get currentGeneration(): number {
    return this.generation;
  }

  get fatalError(): Error | undefined {
    return this.fatal;
  }

  get isLoaded(): boolean {
    return this.loaded;
  }

  async load(): Promise<void> {
    if (this.loaded) {
      return;
    }
    this.loading ??= this.loadOnce();
    try {
      await this.loading;
    } finally {
      this.loading = undefined;
    }
  }

  private async loadOnce(): Promise<void> {
    if (this.loaded) {
      return;
    }
    const result = await this.options.rpc.load();
    this.generation = result.generation;

    if (result.store === undefined) {
      this.options.log?.('info', 'matter storage is empty — starting a fresh store', {
        generation: this.generation,
      });
    } else {
      const envelope = decodeEnvelope(result.store);
      for (const [namespace, data] of Object.entries(envelope.namespaces)) {
        this.namespaces.set(namespace, hydrate(data));
      }
      this.persisted = this.dirty ? undefined : this.digests(this.encode());
      this.options.log?.('info', 'matter storage loaded', {
        generation: this.generation,
        bytes: result.store.byteLength,
        namespaces: Object.keys(envelope.namespaces).length,
        lastWriter: result.writerId,
      });
    }
    this.loaded = true;
    if (!this.closing) {
      this.probeTimer = setInterval(() => this.queueProbe(), this.options.probeIntervalMs ?? 300_000);
      this.probeTimer.unref();
    }
    if (this.dirty) {
      this.markDirty();
    }
  }

  memoryFor(namespace: string): MemoryStorageDriver {
    let memory = this.namespaces.get(namespace);
    if (memory === undefined) {
      memory = new MemoryStorageDriver();
      memory.initialize();
      this.namespaces.set(namespace, memory);
    }
    return memory;
  }

  markDirty(significant = true): void {
    if (!significant || this.fatal !== undefined) {
      return;
    }
    this.dirty = true;
    if (this.closing || this.closed) {
      return;
    }
    if (this.commitTimer !== undefined) {
      return;
    }
    this.commitTimer = setTimeout(() => {
      this.commitTimer = undefined;
      void this.enqueueCommit();
    }, this.commitDelayMs);
    this.commitTimer.unref();
  }

  async flush(): Promise<void> {
    if (this.commitTimer !== undefined) {
      clearTimeout(this.commitTimer);
      this.commitTimer = undefined;
    }
    await this.enqueueCommit();
  }

  async close(): Promise<void> {
    this.closing = true;
    clearInterval(this.probeTimer);
    if (this.persisted !== undefined && this.fatal === undefined) {
      this.dirty = true;
    }
    await this.flush();
    this.closed = true;
    if (this.dirty) {
      this.options.log?.('error', 'matter storage closed with unpersisted changes; they are lost', {
        generation: this.generation,
      });
    }
  }

  private enqueueCommit(): Promise<void> {
    return this.enqueue(() => this.commit());
  }

  private enqueue(step: () => Promise<void>): Promise<void> {
    const attempt = this.commitChain.then(step);
    this.commitChain = attempt.catch(error => {
      this.options.log?.('error', 'kv commit threw; persistence continues on the next write', {
        error: String(error),
      });
      this.dirty = true;
    });
    return attempt;
  }

  private async commit(): Promise<void> {
    if (!this.dirty || this.fatal !== undefined || !this.loaded) {
      return;
    }

    for (let attempt = 0; ; attempt++) {
      if ((await this.saveAttempt(attempt)) === 'finished') {
        return;
      }
    }
  }

  private async saveAttempt(attempt: number): Promise<'finished' | 'again'> {
    this.dirty = false;
    const significant = sha256(this.encode(withoutIncidentalKeys));
    if (!this.closing && significant === this.persisted?.significant) {
      return 'finished';
    }
    const bytes = this.encode();
    const digests = { full: sha256(bytes), significant };
    if (this.closing && digests.full === this.persisted?.full) {
      return 'finished';
    }
    try {
      this.generation = await this.options.rpc.save(this.generation, bytes);
      this.persisted = digests;
      return this.closing && this.dirty ? 'again' : 'finished';
    } catch (error) {
      this.dirty = true;
      this.persisted = undefined;

      const next = this.onSaveFailed(error, attempt);
      if (next === 'stop') {
        return 'finished';
      }
      if (next !== 'again') {
        await sleep(next);
      }
      return 'again';
    }
  }

  private onSaveFailed(error: unknown, attempt: number): 'stop' | 'again' | number {
    if (error instanceof MatterKvConflictError) {
      return this.onSaveConflict(error);
    }

    if (error instanceof MatterKvUnavailableError) {
      this.raiseFatal(error);
      return 'stop';
    }

    const delay = this.retryDelaysMs[Math.min(attempt, this.retryDelaysMs.length - 1)] ?? 15_000;
    this.options.log?.('warn', 'kv save failed; retrying', {
      attempt: attempt + 1,
      delayMs: delay,
      error: String(error),
    });
    if (this.closing) {
      this.options.log?.('error', 'kv save still failing at shutdown; the last changes are lost', {
        error: String(error),
      });
      return 'stop';
    }
    return delay;
  }

  private onSaveConflict(error: MatterKvConflictError): 'stop' | 'again' {
    if (sameGuid(error.actualWriterId, this.options.rpc.writerId)) {
      this.options.log?.('warn', 'kv save conflicted with our own earlier write; adopting generation', {
        from: error.expectedGeneration,
        to: error.actualGeneration,
      });
      this.generation = error.actualGeneration;
      return 'again';
    }
    this.raiseFatal(error);
    return 'stop';
  }

  private queueProbe(): void {
    if (this.probeQueued) {
      return;
    }
    this.probeQueued = true;
    void this.enqueue(() => this.probe().finally(() => (this.probeQueued = false)));
  }

  private async probe(): Promise<void> {
    if (this.fatal !== undefined || this.closing || this.closed || !this.loaded) {
      return;
    }
    if (this.dirty) {
      this.markDirty();
      return;
    }
    try {
      await this.options.rpc.check(this.generation);
    } catch (error) {
      if (error instanceof MatterKvConflictError && sameGuid(error.actualWriterId, this.options.rpc.writerId)) {
        this.generation = error.actualGeneration;
        this.persisted = undefined;
        this.markDirty();
      } else if (error instanceof MatterKvConflictError || error instanceof MatterKvUnavailableError) {
        this.raiseFatal(error);
      } else {
        this.options.log?.('warn', 'kv ownership probe failed; the next one retries', { error: String(error) });
      }
    }
  }

  private raiseFatal(error: Error): void {
    if (this.fatal !== undefined) {
      return;
    }
    this.fatal = error;
    clearInterval(this.probeTimer);
    this.options.log?.('error', 'matter storage is no longer writable', { error: error.message });
    this.options.onFatal?.(error);
  }

  private digests(bytes: Uint8Array): { readonly full: string; readonly significant: string } {
    return { full: sha256(bytes), significant: sha256(this.encode(withoutIncidentalKeys)) };
  }

  private encode(
    project: (
      contextKey: string,
      values: Record<string, SupportedStorageTypes>,
    ) => Record<string, SupportedStorageTypes> | undefined = (_contextKey, values) => values,
  ): Uint8Array {
    const namespaces: Record<string, Record<string, Record<string, SupportedStorageTypes>>> = {};
    for (const [namespace, memory] of this.namespaces) {
      const data: Record<string, Record<string, SupportedStorageTypes>> = {};
      for (const [contextKey, values] of Object.entries(memory.data)) {
        const projected = project(contextKey, values);
        if (projected !== undefined) {
          data[contextKey] = projected;
        }
      }
      namespaces[namespace] = data;
    }
    const envelope: PersistedEnvelope = { schema: REEVE_KV_SCHEMA, namespaces };
    return new TextEncoder().encode(toJson(envelope));
  }
}

export class ReeveKvStorageDriver extends StorageDriver {
  static readonly id = REEVE_KV_DRIVER_ID;

  #initialized = false;

  constructor(
    private readonly store: ReeveKvStore,
    private readonly namespace: string,
  ) {
    super();
  }

  static implementation(store: ReeveKvStore): StorageDriver.Implementation<StorageDriver.Descriptor> {
    return {
      id: REEVE_KV_DRIVER_ID,
      async create(namespace, _descriptor): Promise<StorageDriver> {
        const driver = new ReeveKvStorageDriver(store, namespaceIdOf(namespace));
        await driver.initialize();
        return driver;
      },
    };
  }

  get initialized(): boolean {
    return this.#initialized;
  }

  override async initialize(): Promise<void> {
    if (this.#initialized) {
      throw new StorageError('Storage already initialized!');
    }
    await this.store.load();
    this.#initialized = true;
  }

  override async close(): Promise<void> {
    if (!this.#initialized) {
      return;
    }
    this.#initialized = false;
    await this.store.flush();
  }

  private get memory(): MemoryStorageDriver {
    return this.store.memoryFor(this.namespace);
  }

  override get(contexts: string[], key: string): SupportedStorageTypes | undefined {
    return this.memory.get(contexts, key);
  }

  override set(contexts: string[], values: Record<string, SupportedStorageTypes>): void;
  override set(contexts: string[], key: string, value: SupportedStorageTypes): void;
  override set(
    contexts: string[],
    keyOrValues: string | Record<string, SupportedStorageTypes>,
    value?: SupportedStorageTypes,
  ): void {
    const memory = this.memory;
    const significant = isSignificantWrite(memory, contexts, typeof keyOrValues === 'string' ? [keyOrValues] : Object.keys(keyOrValues));
    if (typeof keyOrValues === 'string') {
      memory.set(contexts, keyOrValues, value);
    } else {
      memory.set(contexts, keyOrValues);
    }
    this.store.markDirty(significant);
  }

  override delete(contexts: string[], key: string): void {
    this.memory.delete(contexts, key);
    this.store.markDirty();
  }

  override keys(contexts: string[]): string[] {
    return this.memory.keys(contexts);
  }

  override values(contexts: string[]): Record<string, SupportedStorageTypes> {
    return this.memory.values(contexts);
  }

  override contexts(contexts: string[]): string[] {
    return this.memory.contexts(contexts);
  }

  override clearAll(contexts: string[]): void {
    this.memory.clearAll(contexts);
    this.store.markDirty();
  }
}

function decodeEnvelope(bytes: Uint8Array): PersistedEnvelope {
  let parsed: unknown;
  try {
    parsed = fromJson(new TextDecoder().decode(bytes));
  } catch (error) {
    // Only the error's kind: a JSON parser quotes the text around the fault, and that text is key material.
    const kind = error instanceof Error ? error.name : 'unknown error';
    throw new StorageError(`The persisted Matter store is not readable (${kind}).`);
  }
  if (typeof parsed !== 'object' || parsed === null) {
    throw new StorageError('The persisted Matter store is not an object.');
  }
  const envelope = parsed as Partial<PersistedEnvelope>;
  if (envelope.schema !== REEVE_KV_SCHEMA) {
    throw new StorageError(
      `The persisted Matter store has schema ${String(envelope.schema)}, this build reads ${REEVE_KV_SCHEMA}.`,
    );
  }
  if (typeof envelope.namespaces !== 'object' || envelope.namespaces === null) {
    throw new StorageError('The persisted Matter store carries no namespaces map.');
  }
  return { schema: envelope.schema, namespaces: envelope.namespaces };
}

function namespaceIdOf(namespace: unknown): string {
  if (typeof namespace === 'string') {
    return namespace;
  }
  const declared = (namespace as { namespace?: unknown } | null | undefined)?.namespace;
  if (typeof declared === 'string' && declared !== '') {
    return declared;
  }
  throw new StorageError(
    `Refusing to open Matter storage for a namespace with no identifier (${Object.prototype.toString.call(
      namespace,
    )}). Sharing one bucket between namespaces silently merges two stores.`,
  );
}

function isSignificantWrite(memory: MemoryStorageDriver, contexts: string[], keys: readonly string[]): boolean {
  const contextKey = contexts.join('.');
  if (PEER_ATTRIBUTE_CACHE_CONTEXT.test(contextKey)) {
    return keys.some(key => memory.get(contexts, key) === undefined);
  }
  const incidental = INCIDENTAL_KEYS.get(contextKey);
  return incidental === undefined || keys.some(key => !incidental.has(key));
}

function withoutIncidentalKeys(
  contextKey: string,
  values: Record<string, SupportedStorageTypes>,
): Record<string, SupportedStorageTypes> | undefined {
  if (PEER_ATTRIBUTE_CACHE_CONTEXT.test(contextKey)) {
    return Object.fromEntries(Object.keys(values).map(key => [key, true]));
  }
  const incidental = INCIDENTAL_KEYS.get(contextKey);
  if (incidental === undefined) {
    return values;
  }
  const kept = Object.entries(values).filter(([key]) => !incidental.has(key));
  return kept.length === 0 ? undefined : Object.fromEntries(kept);
}

function sha256(bytes: Uint8Array): string {
  return createHash('sha256').update(bytes).digest('base64');
}

function hydrate(data: Record<string, Record<string, SupportedStorageTypes>>): MemoryStorageDriver {
  const memory = new MemoryStorageDriver(data);
  memory.initialize();
  return memory;
}

function sameGuid(a: string | undefined, b: string | undefined): boolean {
  return a !== undefined && a.toLowerCase() === b?.toLowerCase();
}

function sleep(ms: number): Promise<void> {
  return new Promise(resolve => {
    const timer = setTimeout(resolve, ms);
    timer.unref();
  });
}
