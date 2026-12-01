import { requireProxyToken } from './ble/proxyAuth.js';
import { decodeNoisePsk } from './esphome/noise.js';
import { parseCidr } from './matter/cidr.js';

export const BLE_PROXY_TRANSPORTS = ['tls', 'plain'] as const;
export type BleProxyTransport = (typeof BLE_PROXY_TRANSPORTS)[number];

export interface BleProxyConfig {
  readonly endpoint: string;
  readonly token: string;
  /** `tls` dials only `wss://`; `plain` is the operator's explicit decision to allow `ws://`. */
  readonly transport: BleProxyTransport;
}

export interface EsphomeRadioConfig {
  readonly host: string;
  readonly port: number;
  readonly encryptionKey?: Uint8Array;
}

export const MATTER_LOG_LEVELS = ['debug', 'info', 'notice', 'warn', 'error', 'fatal'] as const;
export type MatterLogLevelName = (typeof MATTER_LOG_LEVELS)[number];

export const THREAD_SOURCES = ['none', 'dataset', 'borderRouter', 'borderRouterProxy', 'borderRouterSsh'] as const;
export const BLUETOOTH_SOURCES = ['none', 'bleProxy', 'esphome'] as const;
export const MDNS_SCOPES = ['all', 'interface', 'subnet'] as const;

export type ThreadSourceSetting =
  | { readonly kind: 'none' }
  | { readonly kind: 'dataset'; readonly dataset: string }
  | {
      readonly kind: 'borderRouter';
      readonly borderRouterUrl: string;
    }
  | {
      readonly kind: 'borderRouterProxy';
      readonly proxyUrl: string;
      readonly proxyHeaderName: string;
      readonly proxyHeaderValue: string;
    }
  | {
      readonly kind: 'borderRouterSsh';
      readonly host: string;
      readonly port: string;
      readonly user: string;
      readonly privateKey: string;
      readonly hostKey: string;
    };

export type BleRadioConfig =
  | { readonly kind: 'proxy'; readonly proxy: BleProxyConfig }
  | { readonly kind: 'esphome'; readonly esphome: EsphomeRadioConfig };

export type MdnsScopeSetting =
  | { readonly kind: 'all' }
  | { readonly kind: 'interface'; readonly interface: string }
  | { readonly kind: 'subnet'; readonly subnet: string };

export const BootstrapEnvVars = {
  GatewayUrl: 'REEVE_GATEWAY_URL',
  WorkloadToken: 'REEVE_WORKLOAD_TOKEN',
  SpecHash: 'REEVE_SPEC_HASH',
  InstanceId: 'REEVE_INSTANCE_ID',
  AppVersion: 'REEVE_APP_VERSION',
  ApiSchema: 'REEVE_API_SCHEMA',
} as const;

export interface AdapterConfig {
  readonly gatewayUrl: string;
  readonly workloadToken: string;
  readonly instanceId: string;
  readonly appVersion: string;
  readonly specHash: string;
  readonly apiSchema?: string;
  readonly healthIntervalMs: number;
  readonly nodeReachabilityIntervalMs: number;
  readonly storagePath: string;
  readonly kvRequestTimeoutMs: number;
  readonly controllerPort: number;
  readonly attestationMode: 'test' | 'production';
  readonly softwareUpdateCheck: 'automatic' | 'off';
  readonly bleRadio?: BleRadioConfig;
  readonly captureReadPayloads: boolean;
  readonly matterLogLevel: MatterLogLevelName;
  readonly mdns: MdnsScopeSetting;
  readonly thread: ThreadConfig;
}

export interface ThreadConfig {
  readonly source: ThreadSourceSetting;
  readonly statusIntervalSeconds: number;
}

const OTA_IMAGE_MOUNT_PATH = '/var/lib/reeve-matter-ota';

export class ConfigError extends Error {}

export function normalizeCredential(raw: string | undefined): string | undefined {
  if (raw === undefined) {
    return undefined;
  }
  const trimmed = raw.trim();
  return trimmed === '' ? undefined : trimmed;
}

function required(env: NodeJS.ProcessEnv, name: string): string {
  const value = env[name];
  if (value === undefined || value.trim() === '') {
    throw new ConfigError(`Missing required environment variable ${name}`);
  }
  return value.trim();
}

function attestationMode(env: NodeJS.ProcessEnv): 'test' | 'production' {
  const raw = optional(env, 'MATTER_ATTESTATION_MODE');
  if (raw === undefined) {
    return 'test';
  }
  const normalized = raw.toLowerCase();
  if (normalized !== 'test' && normalized !== 'production') {
    throw new ConfigError(
      `MATTER_ATTESTATION_MODE must be "test" or "production", got "${raw}"`,
    );
  }
  return normalized;
}

function softwareUpdateCheck(env: NodeJS.ProcessEnv): 'automatic' | 'off' {
  const raw = optional(env, 'MATTER_SOFTWARE_UPDATE_CHECK');
  if (raw === undefined) {
    return 'automatic';
  }
  const normalized = raw.toLowerCase();
  if (normalized !== 'automatic' && normalized !== 'off') {
    throw new ConfigError(
      `MATTER_SOFTWARE_UPDATE_CHECK must be "automatic" or "off", got "${raw}"`,
    );
  }
  return normalized;
}

function captureReadPayloads(env: NodeJS.ProcessEnv): boolean {
  return flag(env, 'MATTER_CAPTURE_READ_PAYLOADS');
}

function flag(env: NodeJS.ProcessEnv, name: string): boolean {
  const raw = optional(env, name);
  if (raw === undefined) {
    return false;
  }
  const normalized = raw.toLowerCase();
  if (normalized === 'true' || normalized === '1') {
    return true;
  }
  if (normalized === 'false' || normalized === '0') {
    return false;
  }
  throw new ConfigError(`${name} must be "true" or "false", got "${raw}"`);
}

function matterLogLevel(env: NodeJS.ProcessEnv): MatterLogLevelName {
  const raw = optional(env, 'MATTER_LOG_LEVEL');
  if (raw === undefined) {
    return 'notice';
  }
  const normalized = raw.toLowerCase();
  if ((MATTER_LOG_LEVELS as readonly string[]).includes(normalized)) {
    return normalized as MatterLogLevelName;
  }
  throw new ConfigError(
    `MATTER_LOG_LEVEL must be one of ${MATTER_LOG_LEVELS.join(', ')}, got "${raw}"`,
  );
}

function bleProxy(env: NodeJS.ProcessEnv): BleProxyConfig {
  const endpoint = optional(env, 'MATTER_BLE_PROXY_ENDPOINT');
  if (endpoint === undefined) throw new ConfigError('MATTER_BLE_SOURCE is bleProxy but MATTER_BLE_PROXY_ENDPOINT is empty');
  if (!/^wss?:\/\/[^\s]+$/i.test(endpoint) || !URL.canParse(endpoint)) {
    throw new ConfigError(`MATTER_BLE_PROXY_ENDPOINT must be a WebSocket URL such as wss://radio-host:8460, got "${endpoint}"`);
  }
  return {
    endpoint,
    token: requireProxyToken(optional(env, 'MATTER_BLE_PROXY_TOKEN'), 'MATTER_BLE_PROXY_TOKEN'),
    transport: sourceSwitch(env, 'MATTER_BLE_PROXY_TRANSPORT', BLE_PROXY_TRANSPORTS, 'tls'),
  };
}

function esphomeRadio(env: NodeJS.ProcessEnv): EsphomeRadioConfig {
  const raw = optional(env, 'MATTER_BLE_ESPHOME_HOST');
  if (raw === undefined) throw new ConfigError('MATTER_BLE_SOURCE is esphome but MATTER_BLE_ESPHOME_HOST is empty');
  const match = /^([^\s:/]+)(?::(\d{1,5}))?$/.exec(raw);
  if (match === null) {
    throw new ConfigError(
      `MATTER_BLE_ESPHOME_HOST must be a host or host:port such as esp32-ble.example.net:6053, got "${raw}"`,
    );
  }
  const port = match[2] === undefined ? ESPHOME_DEFAULT_PORT : Number(match[2]);
  if (port < 1 || port > 65_535) {
    throw new ConfigError(`MATTER_BLE_ESPHOME_HOST names port ${port}, which is not a port`);
  }
  const key = optional(env, 'MATTER_BLE_ESPHOME_KEY');
  return {
    host: match[1]!,
    port,
    ...(key === undefined ? {} : { encryptionKey: decodeNoisePsk(key) }),
  };
}

const ESPHOME_DEFAULT_PORT = 6053;

function sourceSwitch<T extends string>(env: NodeJS.ProcessEnv, name: string, values: readonly T[], fallback: T): T {
  const raw = optional(env, name);
  if (raw === undefined) return fallback;
  const selected = values.find(value => value.toLowerCase() === raw.toLowerCase());
  if (selected === undefined) throw new ConfigError(`${name} must be one of ${values.join(', ')}, got "${raw}"`);
  return selected;
}

function bleRadio(env: NodeJS.ProcessEnv): BleRadioConfig | undefined {
  switch (sourceSwitch(env, 'MATTER_BLE_SOURCE', BLUETOOTH_SOURCES, 'none')) {
    case 'none': return undefined;
    case 'bleProxy': return { kind: 'proxy', proxy: bleProxy(env) };
    case 'esphome': return { kind: 'esphome', esphome: esphomeRadio(env) };
  }
}

function integer(
  env: NodeJS.ProcessEnv,
  name: string,
  fallback: number,
  { min = 0, max = 2_147_483_647 }: { min?: number; max?: number } = {},
): number {
  const raw = env[name];
  if (raw === undefined || raw.trim() === '') {
    return fallback;
  }
  const parsed = Number(raw);
  if (!Number.isInteger(parsed) || parsed < min || parsed > max) {
    throw new ConfigError(`${name} must be an integer between ${min} and ${max}, got "${raw}"`);
  }
  return parsed;
}

function optional(env: NodeJS.ProcessEnv, name: string): string | undefined {
  const value = env[name];
  return value === undefined || value.trim() === '' ? undefined : value.trim();
}

function borderRouter(env: NodeJS.ProcessEnv): ThreadSourceSetting {
  return {
    kind: 'borderRouter',
    borderRouterUrl: optional(env, 'MATTER_THREAD_BORDER_ROUTER_URL') ?? '',
  };
}

function proxyBorderRouter(env: NodeJS.ProcessEnv): ThreadSourceSetting {
  return {
    kind: 'borderRouterProxy',
    proxyUrl: optional(env, 'MATTER_THREAD_PROXY_URL') ?? '',
    proxyHeaderName: optional(env, 'MATTER_THREAD_PROXY_HEADER_NAME') ?? 'Authorization',
    proxyHeaderValue: env.MATTER_THREAD_PROXY_HEADER_VALUE ?? '',
  };
}

function sshBorderRouter(env: NodeJS.ProcessEnv): ThreadSourceSetting {
  return {
    kind: 'borderRouterSsh',
    host: optional(env, 'MATTER_THREAD_SSH_HOST') ?? '',
    port: optional(env, 'MATTER_THREAD_SSH_PORT') ?? '',
    user: optional(env, 'MATTER_THREAD_SSH_USER') ?? '',
    privateKey: env.MATTER_THREAD_SSH_KEY ?? '',
    hostKey: optional(env, 'MATTER_THREAD_SSH_HOST_KEY') ?? '',
  };
}

function threadConfig(env: NodeJS.ProcessEnv): ThreadConfig {
  const statusIntervalSeconds = integer(env, 'Matter__ThreadStatusIntervalSeconds', 30, { min: 1 });
  switch (sourceSwitch(env, 'MATTER_THREAD_SOURCE', THREAD_SOURCES, 'none')) {
    case 'none': return { source: { kind: 'none' }, statusIntervalSeconds };
    case 'dataset': return { source: { kind: 'dataset', dataset: optional(env, 'MATTER_THREAD_DATASET') ?? '' }, statusIntervalSeconds };
    case 'borderRouter': return { source: borderRouter(env), statusIntervalSeconds };
    case 'borderRouterProxy': return { source: proxyBorderRouter(env), statusIntervalSeconds };
    case 'borderRouterSsh': return { source: sshBorderRouter(env), statusIntervalSeconds };
  }
}

function mdnsScope(env: NodeJS.ProcessEnv): MdnsScopeSetting {
  switch (sourceSwitch(env, 'MATTER_MDNS_SCOPE', MDNS_SCOPES, 'all')) {
    case 'all': return { kind: 'all' };
    case 'interface': {
      const name = optional(env, 'Matter__MdnsNetworkInterface');
      if (name === undefined) throw new ConfigError('MATTER_MDNS_SCOPE is interface but Matter__MdnsNetworkInterface is empty');
      return { kind: 'interface', interface: name };
    }
    case 'subnet': {
      const raw = optional(env, 'Matter__MdnsNetworkSubnet');
      if (raw === undefined) throw new ConfigError('MATTER_MDNS_SCOPE is subnet but Matter__MdnsNetworkSubnet is empty');
      const parsed = parseCidr(raw);
      if ('refused' in parsed) throw new ConfigError(`Matter__MdnsNetworkSubnet: ${parsed.refused}`);
      return { kind: 'subnet', subnet: raw };
    }
  }
}

export function loadConfig(env: NodeJS.ProcessEnv = process.env): AdapterConfig {
  const instanceId = optional(env, BootstrapEnvVars.InstanceId) ?? 'default';
  const apiSchema = optional(env, BootstrapEnvVars.ApiSchema);
  const mdns = mdnsScope(env);
  const storagePath = optional(env, 'Matter__StoragePath') ?? OTA_IMAGE_MOUNT_PATH;
  const bleRadioValue = bleRadio(env);

  return {
    gatewayUrl: required(env, BootstrapEnvVars.GatewayUrl),
    workloadToken: required(env, BootstrapEnvVars.WorkloadToken),
    instanceId,
    appVersion: optional(env, BootstrapEnvVars.AppVersion) ?? '0.0.0',
    specHash: optional(env, BootstrapEnvVars.SpecHash) ?? '',
    ...(apiSchema === undefined ? {} : { apiSchema }),
    healthIntervalMs: integer(env, 'Matter__HealthIntervalMs', 30_000, { min: 1_000 }),
    nodeReachabilityIntervalMs: integer(env, 'Matter__NodeReachabilityIntervalMs', 30_000, { min: 1_000 }),
    storagePath,
    kvRequestTimeoutMs: integer(env, 'Matter__KvRequestTimeoutMs', 15_000, { min: 100 }),
    controllerPort: integer(env, 'Matter__ControllerPort', 5550, { min: 0, max: 65_535 }),
    attestationMode: attestationMode(env),
    softwareUpdateCheck: softwareUpdateCheck(env),
    captureReadPayloads: captureReadPayloads(env),
    matterLogLevel: matterLogLevel(env),
    ...(bleRadioValue === undefined ? {} : { bleRadio: bleRadioValue }),
    mdns,
    thread: threadConfig(env),
  };
}
