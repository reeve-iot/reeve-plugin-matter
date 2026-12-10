import {
  Environment,
  LogDestination,
  LogFormat,
  LogLevel,
  Logger,
  StorageService,
  type StorageManager,
} from '@matter/main';
import { FileStorageDriver, FlatFileBlobStorageDriver } from '@matter/nodejs';
import { DclCertificateService } from '@matter/main/protocol';

import { ReeveKvStorageDriver, REEVE_KV_DRIVER_ID, type ReeveKvStore } from '../storage/ReeveKvStorageDriver.js';

import type { MatterLogLevelName } from '../config.js';

export const MATTER_STORAGE_NAMESPACE = 'reeve-matter';

export type LogSink = (
  level: 'info' | 'warn' | 'error',
  message: string,
  fields?: Record<string, unknown>,
) => void;

export type BridgeLogSink = (level: 'debug' | 'info' | 'warn' | 'error', message: string, fields?: Record<string, unknown>) => void;

export interface MatterEnvironmentOptions {
  readonly store: ReeveKvStore;
  readonly storagePath: string;
  readonly mdnsNetworkInterface?: string;
  readonly attestationMode?: 'test' | 'production';
  readonly logLevel?: MatterLogLevelName;
  readonly log: BridgeLogSink;
}

let dclEnvironment: Environment | undefined;
let dclService: DclCertificateService | undefined;

function createDclEnvironment(options: MatterEnvironmentOptions): Environment {
  const environment = new Environment('reeve-matter-dcl', Environment.default);
  try {
    environment.root.vars.set('storage.path', options.storagePath);
    environment.vars.set('storage.path', options.storagePath);
    environment.vars.set('storage.driver', FileStorageDriver.id);
    const storage = new StorageService(environment);
    environment.set(StorageService, storage);
    storage.registerDriver(FileStorageDriver);
    storage.registerBlobDriver(FlatFileBlobStorageDriver);
    storage.defaultBlobDriver = 'file';
    storage.configuredDriver = FileStorageDriver.id;
    storage.defaultDriver = FileStorageDriver.id;
    return environment;
  } catch (error) {
    void Promise.resolve(environment.close(StorageService)).catch(() => undefined);
    throw error;
  }
}

export function createMatterEnvironment(options: MatterEnvironmentOptions): Environment {
  installLogBridge(options.log, options.logLevel ?? 'notice');

  const environment = new Environment('reeve-matter', Environment.default);
  try {
    environment.root.vars.set('storage.path', options.storagePath);
    environment.vars.set('storage.path', options.storagePath);
    environment.vars.set('storage.driver', REEVE_KV_DRIVER_ID);
    if (options.mdnsNetworkInterface !== undefined) {
      environment.vars.set('mdns.networkInterface', options.mdnsNetworkInterface);
    }

    if (options.attestationMode === 'production') {
      options.log('info', 'device attestation: production mode — DCL certificate checks enabled');
    } else {
      options.log('info', 'device attestation: test mode — attestation findings are accepted');
    }

    const storage = new StorageService(environment);
    environment.set(StorageService, storage);
    storage.registerDriver(ReeveKvStorageDriver.implementation(options.store));

    storage.registerBlobDriver(FlatFileBlobStorageDriver);
    storage.defaultBlobDriver = 'file';
    storage.configuredDriver = REEVE_KV_DRIVER_ID;
    storage.defaultDriver = REEVE_KV_DRIVER_ID;

    return environment;
  } catch (error) {
    void Promise.resolve(environment.close(StorageService)).catch(() => undefined);
    throw error;
  }
}

export function ensureDclCertificateService(options: MatterEnvironmentOptions): void {
  if (options.attestationMode !== 'production' || Environment.default.has(DclCertificateService)) return;
  dclEnvironment ??= createDclEnvironment(options);
  dclService = new DclCertificateService(dclEnvironment);
}

export async function closeMatterEnvironment(environment: Environment): Promise<void> {
  try {
    await Promise.resolve(environment.close(StorageService));
  } finally {
    environment[Symbol.dispose]();
  }
}

export async function waitForStartupOrTimeout(
  readyPromise: Promise<unknown> | PromiseLike<unknown>,
  timeoutMs: number,
): Promise<void> {
  let timeout: NodeJS.Timeout | undefined;
  try {
    await Promise.race([
      readyPromise.then(() => undefined, () => undefined),
      new Promise<void>(resolve => {
        timeout = setTimeout(resolve, timeoutMs);
        timeout.unref();
      }),
    ]);
  } finally {
    if (timeout !== undefined) clearTimeout(timeout);
  }
}

export async function closeDclCertificateService(): Promise<void> {
  if (dclService !== undefined) {
    try {
      await waitForStartupOrTimeout(dclService.construction.ready, 3_000);
    } finally {
      dclService = undefined;
    }
  }
  await Environment.default.close(DclCertificateService);
  if (dclEnvironment !== undefined) {
    const environment = dclEnvironment;
    dclEnvironment = undefined;
    await Promise.resolve(environment.close(StorageService));
  }
}

export async function openMatterStorage(
  environment: Environment,
  namespace: string = MATTER_STORAGE_NAMESPACE,
): Promise<StorageManager> {
  if (namespace !== MATTER_STORAGE_NAMESPACE) {
    throw new Error(
      `Refusing to open Matter storage under "${namespace}": the namespace is pinned to ` +
        `"${MATTER_STORAGE_NAMESPACE}" because it is the key the fabric is stored under, and a changed ` +
        `namespace silently opens an empty store and orphans every commissioned device.`,
    );
  }
  return environment.get(StorageService).open(namespace);
}

export const MATTER_LOG_LEVEL_BY_NAME: Record<MatterLogLevelName, LogLevel> = {
  debug: LogLevel.DEBUG,
  info: LogLevel.INFO,
  notice: LogLevel.NOTICE,
  warn: LogLevel.WARN,
  error: LogLevel.ERROR,
  fatal: LogLevel.FATAL,
};

export function installLogBridge(log: BridgeLogSink, name: MatterLogLevelName): void {
  const level = MATTER_LOG_LEVEL_BY_NAME[name];
  if (level < LogLevel.INFO) {
    log('warn', 'matter.js logging is raised above info — put MATTER_LOG_LEVEL back to notice once read', {
      configuredLevel: name,
      risk: 'matter.js dumps commissioning options, including key material, below info',
    });
  }
  Logger.destinations['default'] = LogDestination({
    name: 'default',
    level,
    write(text: string, message: { level: LogLevel; facility?: string; values?: unknown[] }) {
      const redacted = withheldCommandLine(message) ?? redactSecrets(text);
      log(bridgedLevelOf(message?.level, redacted), redacted, { source: 'matter.js' });
    },
  });
  Logger.level = level;
  Logger.format = LogFormat.PLAIN;
}

const SECRET_MARKERS = [
  'identityprotectionkey',
  'operationalidentityprotectionkey',
  'ipk',
  'privatekey',
  'rootkeypair',
  'checkinkey',
  'passcode',
  'setuppin',
  'pakepasscodeverifier',
  'wificredentials',
  'wifipassphrase',
  'passphrase',
  'networkkey',
  'operationaldataset',
];

const SECRET_MARKERS_DELIBERATELY_EXCLUDED = ['credentials', 'wifi', 'dataset', 'psk', 'key'] as const;
export const REDACTION_EXCLUDED_MARKERS: readonly string[] = SECRET_MARKERS_DELIBERATELY_EXCLUDED;

export function levelNameOf(level: LogLevel | undefined): 'info' | 'warn' | 'error' {
  if (level === undefined) {
    return 'info';
  }
  if (level >= LogLevel.ERROR) {
    return 'error';
  }
  return level >= LogLevel.WARN ? 'warn' : 'info';
}

const UNREACHABLE_RETRANSMIT = /Error retransmitting.*(network-unreachable|address-unreachable)/;

export function bridgedLevelOf(level: LogLevel | undefined, text: string): 'debug' | 'info' | 'warn' | 'error' {
  const name = levelNameOf(level);
  return name === 'warn' && UNREACHABLE_RETRANSMIT.test(text) ? 'debug' : name;
}

/**
 * The first value of the matter.js lines that print a whole Invoke or Write: the client's outbound request and inbound
 * response, and the server side of commands sent to the controller's own node.
 */
const COMMAND_LINE = /^(Invoke|Write)( \((chunk|final|suppressed)\))?$/;

/**
 * matter.js logs every Invoke and Write at info with its fields, either by name or as raw TLV bytes. Those fields are
 * whatever the command carries — a Wi-Fi passphrase in AddOrUpdateWiFiNetwork, a door-lock PIN in SetCredential, epoch
 * keys in KeySetWrite — and the marker words of {@link redactSecrets} cannot catch hex bytes, so the line is replaced by
 * one that says which interaction it was and nothing of its payload.
 */
export function withheldCommandLine(message: { facility?: string; values?: unknown[] } | undefined): string | undefined {
  const first = leadingValue(message?.values?.[0]);
  const facility = message?.facility ?? 'matter.js';
  if (typeof first !== 'string') return undefined;
  if (COMMAND_LINE.test(first)) {
    return `${facility} ${first} (its paths and fields are withheld from the log: they may carry credentials)`;
  }
  if (first.startsWith(WRITTEN_VALUE_PREFIX)) {
    return `${facility} Writing attribute (its path and value are withheld from the log: they may carry credentials)`;
  }
  return undefined;
}

/** The value written to an attribute of the controller's own node, which matter.js logs at debug. */
const WRITTEN_VALUE_PREFIX = 'Writing attribute ';

/**
 * matter.js also logs lazily, passing a function that returns the line's values, so the first value is read from what
 * the function returns. The formatter calls the same function again; it only builds the values.
 */
function leadingValue(first: unknown): unknown {
  if (typeof first !== 'function') return first;
  try {
    const produced: unknown = (first as () => unknown)();
    return Array.isArray(produced) ? produced[0] : produced;
  } catch {
    return undefined;
  }
}

export function redactSecrets(text: string): string {
  const lowered = text.toLowerCase();
  for (const marker of SECRET_MARKERS) {
    if (lowered.includes(marker)) {
      return `[redacted matter.js log line: it mentions "${marker}" and may carry key material]`;
    }
  }
  return text;
}
