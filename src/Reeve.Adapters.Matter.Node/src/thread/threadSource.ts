import type { BorderRouterClient, BorderRouterFailure, BorderRouterTransport } from './borderRouterClient.js';
import { validateDataset } from './datasetTlv.js';
import { createHttpsBorderRouterClient } from './httpsBorderRouterClient.js';
import { createRestBorderRouterClient } from './restBorderRouterClient.js';
import { createProxyBorderRouterClient, validateProxyHeader } from './proxyBorderRouterClient.js';
import { createSshBorderRouterClient, type SshBorderRouterOptions } from './sshBorderRouterClient.js';
import { readSshSettings } from './sshSettings.js';
import type { ThreadHeartbeat, ThreadSourceKind } from './threadHeartbeat.js';
import type { ThreadSourceSetting } from '../config.js';

type ProxySetting = Extract<ThreadSourceSetting, { kind: 'borderRouterProxy' }>;

export type ThreadDatasetAnswer =
  | { readonly kind: 'dataset'; readonly operationalDatasetTlv: string; readonly borderAgentId?: string }
  | { readonly kind: 'unavailable'; readonly reason: string }
  | { readonly kind: 'not-configured' };

export interface ThreadSource {
  readonly kind: ThreadSourceKind;
  readDataset(): Promise<ThreadDatasetAnswer>;
  status(): Promise<ThreadHeartbeat>;
  close?(): void;
  setNetwork(dataset: string | null): Promise<ThreadNetworkSetResult>;
}

export const ThreadNetworkErrorCode = {
  SourceConfigured: 'source-configured',
  InvalidDataset: 'invalid-dataset',
} as const;

export type ThreadNetworkErrorCode = (typeof ThreadNetworkErrorCode)[keyof typeof ThreadNetworkErrorCode];
export type ThreadNetworkSetResult =
  | { readonly success: true }
  | { readonly success: false; readonly errorCode: ThreadNetworkErrorCode };

export type ThreadLog = (level: 'debug' | 'info' | 'warn' | 'error', message: string, fields?: Record<string, unknown>) => void;

export interface ThreadSourceDeps {
  readonly log: ThreadLog;
  readonly createClient?: (url: URL, proxy?: ProxyHeader) => BorderRouterClient | undefined;
  readonly createSshClient?: (options: SshBorderRouterOptions) => BorderRouterClient & { close?(): void };
}

const FAILURE_WORDING: Record<BorderRouterTransport, Record<BorderRouterFailure, string>> = {
  rest: { unreachable: 'border router unreachable', unauthorized: 'border router refused the credentials', 'unexpected-response': 'border router answered unexpectedly', untrusted: 'border router certificate not trusted' },
  https: { unreachable: 'border router unreachable', unauthorized: 'border router refused the credentials', 'unexpected-response': 'border router answered unexpectedly', untrusted: 'border router certificate not trusted' },
  proxy: { unreachable: 'border router unreachable', unauthorized: 'border router proxy did not accept the header (refused, or redirected to sign in)', 'unexpected-response': 'border router answered unexpectedly', untrusted: 'border router certificate not trusted' },
  ssh: { unreachable: 'border router unreachable', unauthorized: 'border router refused the SSH key', 'unexpected-response': 'border router answered unexpectedly', untrusted: 'border router host key does not match the pinned fingerprint' },
};

const ATTACHED_ROLES = new Set(['child', 'router', 'leader']);
const DETACHED_ROLES = new Set(['disabled', 'detached']);

const NONE: Omit<ThreadSource, 'setNetwork'> = {
  kind: 'none',
  readDataset: async () => ({ kind: 'not-configured' }),
  status: async () => ({ source: 'none', isOnline: false }),
};

export interface ProxyHeader {
  readonly headerName: string;
  readonly headerValue: string;
}

function defaultClient(url: URL, proxy: ProxyHeader | undefined, log: ThreadLog): BorderRouterClient | undefined {
  if (url.protocol !== 'http:' && url.protocol !== 'https:') return undefined;
  if (proxy !== undefined) return createProxyBorderRouterClient(url, { ...proxy, log });
  return url.protocol === 'http:' ? createRestBorderRouterClient(url) : createHttpsBorderRouterClient(url);
}

export function createThreadSource(setting: ThreadSourceSetting, deps: ThreadSourceDeps): ThreadSource {
  switch (setting.kind) {
    case 'none': return importedSource();
    case 'dataset': return configuredSource(datasetSource(setting.dataset, deps.log));
    case 'borderRouter':
      return configuredSource(borderRouterSource(
        setting.borderRouterUrl,
        deps,
      ));
    case 'borderRouterProxy': return configuredSource(borderRouterSource(setting.proxyUrl, deps, setting));
    case 'borderRouterSsh': return configuredSource(sshSource(setting, deps));
  }
}

function configuredSource(source: Omit<ThreadSource, 'setNetwork'>): ThreadSource {
  return { ...source, setNetwork: async () => ({ success: false, errorCode: ThreadNetworkErrorCode.SourceConfigured }) };
}

function importedSource(): ThreadSource {
  let current: Omit<ThreadSource, 'setNetwork'> = NONE;
  return {
    get kind() { return current.kind; },
    readDataset: () => current.readDataset(),
    status: () => current.status(),
    async setNetwork(dataset) {
      if (dataset === null) {
        current = NONE;
        return { success: true };
      }
      const checked = validateDataset(dataset);
      if (!checked.valid) return { success: false, errorCode: ThreadNetworkErrorCode.InvalidDataset };
      current = {
        kind: 'imported',
        readDataset: async () => ({ kind: 'dataset', operationalDatasetTlv: checked.hex }),
        status: async () => ({
          source: 'imported', isOnline: true,
          configuredExtendedPanId: checked.extendedPanId,
          ...(checked.networkName === undefined ? {} : { networkName: checked.networkName }),
        }),
      };
      return { success: true };
    },
    close: () => current.close?.(),
  };
}

function datasetSource(raw: string, log: ThreadLog): Omit<ThreadSource, 'setNetwork'> {
  const checked = validateDataset(raw);
  if (!checked.valid) {
    const error = `dataset invalid: ${checked.problem}`;
    log('warn', 'the configured Thread dataset is invalid; Thread commissioning is unavailable', { error });
    return {
      kind: 'dataset',
      readDataset: async () => ({ kind: 'unavailable', reason: error }),
      status: async () => ({ source: 'dataset', isOnline: false, error }),
    };
  }
  const { hex, networkName, extendedPanId } = checked;
  return {
    kind: 'dataset',
    readDataset: async () => ({ kind: 'dataset', operationalDatasetTlv: hex }),
    status: async () => ({
      source: 'dataset',
      isOnline: true,
      configuredExtendedPanId: extendedPanId,
      ...(networkName === undefined ? {} : { networkName }),
    }),
  };
}

function brokenSource(error: string, log: ThreadLog): Omit<ThreadSource, 'setNetwork'> {
  log('warn', 'the Thread border router cannot be used', { error });
  return {
    kind: 'border-router',
    readDataset: async () => ({ kind: 'unavailable', reason: error }),
    status: async () => ({ source: 'border-router', isOnline: false, error }),
  };
}

function borderRouterSource(raw: string, deps: ThreadSourceDeps, proxy?: ProxySetting): Omit<ThreadSource, 'setNetwork'> {
  const what = proxy === undefined ? 'border router URL' : 'border router proxy URL';
  if (raw === '') return brokenSource(`${what} is not set`, deps.log);
  let url: URL;
  try {
    if (!raw.includes('://')) throw new TypeError('no scheme');
    url = new URL(raw);
  } catch {
    return brokenSource(`${what} is not valid`, deps.log);
  }
  if (url.username !== '' || url.password !== '') {
    deps.log('warn', `the ${what} carries user info, which this transport does not use; it is dropped`);
    url.username = '';
    url.password = '';
  }
  const header = proxy === undefined ? undefined : { headerName: proxy.proxyHeaderName, headerValue: proxy.proxyHeaderValue };
  if (header !== undefined) {
    try {
      validateProxyHeader(header.headerName, header.headerValue);
    } catch (err) {
      return brokenSource(err instanceof Error ? err.message : 'the proxy header is not valid', deps.log);
    }
  }
  const client = (deps.createClient ?? ((target, credentials) => defaultClient(target, credentials, deps.log)))(url, header);
  if (client === undefined) {
    return brokenSource(`unsupported border router URL scheme: ${url.protocol.replace(/:$/, '')}`, deps.log);
  }
  deps.log('info', 'Thread source: external border router', { transport: client.transport, host: url.host });
  return sourceOver(client);
}

function sshSource(setting: Extract<ThreadSourceSetting, { kind: 'borderRouterSsh' }>, deps: ThreadSourceDeps): Omit<ThreadSource, 'setNetwork'> {
  const read = readSshSettings(setting);
  if (!read.ok) return brokenSource(read.error, deps.log);
  const { target } = read;
  const create = deps.createSshClient ?? createSshBorderRouterClient;
  const client = create({ ...target, log: deps.log });
  deps.log('info', 'Thread source: external border router', { transport: client.transport, host: `${target.host}:${target.port}` });
  return { ...sourceOver(client), close: () => client.close?.() };
}

function sourceOver(client: BorderRouterClient): Omit<ThreadSource, 'setNetwork'> {
  const transport = client.transport;

  return {
    kind: 'border-router',

    async readDataset() {
      const dataset = await client.activeDataset();
      if (!dataset.ok) return { kind: 'unavailable', reason: FAILURE_WORDING[transport]![dataset.failure] };
      if (dataset.value === undefined) return { kind: 'unavailable', reason: 'border router has no active dataset' };
      const checked = validateDataset(dataset.value);
      if (!checked.valid) return { kind: 'unavailable', reason: `dataset invalid: ${checked.problem}` };
      const agent = await client.borderAgentId();
      return { kind: 'dataset', operationalDatasetTlv: checked.hex, ...(agent.ok ? { borderAgentId: agent.value } : {}) };
    },

    async status() {
      const node = await client.nodeState();
      if (!node.ok) return { source: 'border-router', transport, isOnline: false, error: FAILURE_WORDING[transport]![node.failure], ...(node.failure === 'untrusted' ? { errorReason: node.failure } : {}) };
      const state = node.value;
      const isOnline = ATTACHED_ROLES.has(state.role);
      const error = isOnline
        ? undefined
        : DETACHED_ROLES.has(state.role)
          ? 'border router is detached'
          : FAILURE_WORDING[transport]!['unexpected-response'];
      return {
        source: 'border-router',
        transport,
        isOnline,
        role: state.role,
        ...(state.extendedPanId === undefined ? {} : { configuredExtendedPanId: state.extendedPanId }),
        ...(state.borderAgentId === undefined ? {} : { configuredBorderAgentId: state.borderAgentId }),
        ...(state.networkName === undefined ? {} : { networkName: state.networkName }),
        ...(state.routerCount === undefined ? {} : { routerCount: state.routerCount }),
        ...(state.childCount === undefined ? {} : { childCount: state.childCount }),
        ...(state.version === undefined ? {} : { otbrVersion: state.version }),
        ...(error === undefined ? {} : { error }),
      };
    },
  };
}
