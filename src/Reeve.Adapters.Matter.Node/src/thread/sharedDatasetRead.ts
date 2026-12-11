import { spawn, type ChildProcess } from 'node:child_process';
import { isIP } from 'node:net';

import { parseCidr, type Cidr } from '../matter/cidr.js';
import type { HostInterfaces } from '../matter/mdnsInterface.js';
import type { SharingOffer } from '../matter/sharingCodeSource.js';

export const SHARING_CODE_OUTCOMES = [
  'sharing-code-malformed',
  'sharing-code-not-offered',
  'sharing-code-rejected',
  'sharing-code-consumed',
  'sharing-code-no-answer',
  'sharing-code-timeout',
] as const;
export type SharingCodeOutcome = (typeof SHARING_CODE_OUTCOMES)[number];

export type SharedDatasetResult =
  | { readonly success: true; readonly dataset: string; readonly offers: readonly string[] }
  | { readonly success: false; readonly errorCode: SharingCodeOutcome; readonly offers: readonly string[] };

export interface ListedSharingOffer {
  readonly instanceName: string;
  readonly networkName?: string;
  readonly extendedPanId?: string;
}

export interface Endpoint {
  readonly host: string;
  readonly port: number;
}

export type EpskcRun =
  | { readonly kind: 'not-started' }
  | { readonly kind: 'exited'; readonly exit: number | null; readonly stdout: string };

export interface SharingScope {
  readonly onLink: readonly Cidr[];
  readonly own: ReadonlySet<string>;
  readonly interfaceName?: string;
}

export interface SharedDatasetDeps {
  discover(): Promise<readonly SharingOffer[]>;
  scope(): SharingScope;
  run(endpoint: Endpoint, code: string, signal?: AbortSignal): Promise<EpskcRun>;
  log(level: 'info' | 'warn', message: string, fields?: Record<string, unknown>): void;
}

const EPSKC_EXECUTABLE = '/usr/local/bin/reeve-epskc';
const HELPER_DEADLINE_MS = 40_000;
const MAX_OUTPUT_CHARS = 4_096;

const runningHelpers = new Set<ChildProcess>();

export function stopEpskcHelpers(): void {
  for (const child of runningHelpers) child.kill('SIGKILL');
}

export function sharingScopeOf(interfaces: HostInterfaces, mdnsInterface: string | undefined): SharingScope {
  const own = new Set<string>();
  const onLink: Cidr[] = [];
  for (const [name, addresses] of Object.entries(interfaces)) {
    for (const entry of addresses ?? []) {
      own.add(entry.address);
      if (entry.internal || (mdnsInterface !== undefined && name !== mdnsInterface)) continue;
      const cidr = parseCidr(entry.cidr ?? '');
      if (!('refused' in cidr)) onLink.push(cidr);
    }
  }
  return { onLink, own, ...(mdnsInterface === undefined ? {} : { interfaceName: mdnsInterface }) };
}

interface RankedHost {
  readonly host: string;
  readonly rank: number;
}

function rankedIPv4(address: string): RankedHost | undefined {
  const [a, b] = address.split('.').map(Number) as [number, number];
  if (a === 0 || a === 127 || a >= 224 || (a === 169 && b === 254)) return undefined;
  return { host: address, rank: 0 };
}

function rankedIPv6(address: string, scope: SharingScope): RankedHost | undefined {
  const lower = address.toLowerCase();
  const first = Number.parseInt(lower.split(':', 1)[0] || '0', 16);
  if (lower === '::' || lower === '::1' || lower.startsWith('::ffff:') || (first & 0xff00) === 0xff00) return undefined;
  if ((first & 0xffc0) !== 0xfe80) return { host: address, rank: 1 };
  if (scope.interfaceName !== undefined) return { host: `${address}%${scope.interfaceName}`, rank: 2 };
  return undefined;
}

function rankedHost(raw: string, scope: SharingScope): RankedHost | undefined {
  const address = raw.split('%')[0]!;
  const version = isIP(address);
  if (version === 0 || scope.own.has(address)) return undefined;
  if (!scope.onLink.some(cidr => cidr.family === (version === 4 ? 'IPv4' : 'IPv6') && cidr.contains(address))) return undefined;
  return version === 4 ? rankedIPv4(address) : rankedIPv6(address, scope);
}

function reachableHost(addresses: readonly string[], scope: SharingScope): string | undefined {
  const ranked: RankedHost[] = [];
  for (const raw of addresses) {
    const candidate = rankedHost(raw, scope);
    if (candidate !== undefined) ranked.push(candidate);
  }
  return ranked.toSorted((a, b) => a.rank - b.rank)[0]?.host;
}

export function outcomeOfExit(exit: number | null): SharingCodeOutcome {
  switch (exit) {
    case 2: return 'sharing-code-malformed';
    case 3: return 'sharing-code-rejected';
    case 4: return 'sharing-code-not-offered';
    case 5:
    case 6: return 'sharing-code-consumed';
    case 8: return 'sharing-code-no-answer';
    default: return 'sharing-code-timeout';
  }
}

export function runEpskc(
  endpoint: Endpoint,
  code: string,
  options: { readonly executable?: string; readonly timeoutMs?: number; readonly signal?: AbortSignal } = {},
): Promise<EpskcRun> {
  return new Promise(resolve => {
    let child: ChildProcess;
    try {
      child = spawn(options.executable ?? EPSKC_EXECUTABLE, [endpoint.host, String(endpoint.port)], { stdio: ['pipe', 'pipe', 'ignore'], env: {} });
    } catch {
      resolve({ kind: 'not-started' });
      return;
    }
    let out = '';
    let flooded = false;
    let settled = false;
    runningHelpers.add(child);
    const abort = (): void => {
      child.kill('SIGKILL');
    };
    const finish = (run: EpskcRun): void => {
      if (settled) return;
      settled = true;
      clearTimeout(deadline);
      runningHelpers.delete(child);
      options.signal?.removeEventListener('abort', abort);
      resolve(run);
    };
    if (options.signal?.aborted === true) abort();
    else options.signal?.addEventListener('abort', abort, { once: true });
    const deadline = setTimeout(() => child.kill('SIGKILL'), options.timeoutMs ?? HELPER_DEADLINE_MS);
    child.stdout!.setEncoding('utf8');
    child.stdout!.on('data', (chunk: string) => {
      if (flooded) return;
      out += chunk;
      if (out.length > MAX_OUTPUT_CHARS) {
        flooded = true;
        out = '';
        child.kill('SIGKILL');
      }
    });
    child.on('error', () => finish({ kind: 'not-started' }));
    child.on('close', exit => finish({ kind: 'exited', exit: flooded ? null : exit, stdout: exit === 0 && !flooded ? out : '' }));
    child.stdin!.on('error', () => undefined);
    child.stdin!.end(`${code}\n`);
  });
}

const datasetOf = (stdout: string): string | undefined => {
  const text = stdout.trim().toLowerCase();
  return /^(?:[0-9a-f]{2})+$/.test(text) ? text : undefined;
};

export async function readSharedDataset(
  deps: SharedDatasetDeps,
  request: { readonly code: string; readonly instance?: string | undefined; readonly signal?: AbortSignal },
): Promise<SharedDatasetResult> {
  const code = request.code.replace(/[\s-]/g, '');
  const refuse = (errorCode: SharingCodeOutcome, offers: readonly string[] = [], fields: Record<string, unknown> = {}): SharedDatasetResult => {
    deps.log('warn', 'shared Thread dataset not read', { outcome: errorCode, ...fields });
    return { success: false, errorCode, offers };
  };
  if (!/^\d{9}$/.test(code)) return refuse('sharing-code-malformed');

  let offers: readonly SharingOffer[];
  let scope: SharingScope;
  try {
    offers = await deps.discover();
    scope = deps.scope();
  } catch {
    return refuse('sharing-code-not-offered');
  }
  const usable = offers.flatMap(offer => {
    const host = reachableHost(offer.addresses, scope);
    return host === undefined ? [] : [{ instance: offer.instance, endpoint: { host, port: offer.port } }];
  });
  const names = usable.map(hub => hub.instance);

  const wanted = request.instance?.toLowerCase();
  const chosen = wanted === undefined ? (usable.length === 1 ? usable[0] : undefined) : usable.find(hub => hub.instance.toLowerCase() === wanted);
  if (chosen === undefined) return refuse('sharing-code-not-offered', names, { hubs: usable.length, named: wanted !== undefined });

  let run: EpskcRun;
  try {
    run = request.signal === undefined ? await deps.run(chosen.endpoint, code) : await deps.run(chosen.endpoint, code, request.signal);
  } catch {
    return refuse('sharing-code-timeout', names, { instance: chosen.instance });
  }
  if (run.kind === 'not-started') return refuse('sharing-code-not-offered', names, { instance: chosen.instance, helper: 'not-started' });
  if (run.exit === 0) {
    const dataset = datasetOf(run.stdout);
    if (dataset !== undefined) {
      deps.log('info', 'shared Thread dataset read', { instance: chosen.instance });
      return { success: true, dataset, offers: names };
    }
    return refuse('sharing-code-timeout', names, { instance: chosen.instance, exit: 0 });
  }
  return refuse(outcomeOfExit(run.exit), names, { instance: chosen.instance, exit: run.exit });
}

export async function listSharingOffers(deps: Pick<SharedDatasetDeps, 'discover' | 'scope' | 'log'>): Promise<readonly ListedSharingOffer[]> {
  try {
    const offers = await deps.discover();
    const scope = deps.scope();
    return offers
      .filter(offer => reachableHost(offer.addresses, scope) !== undefined)
      .map(offer => ({
        instanceName: offer.instance,
        ...(offer.networkName === undefined ? {} : { networkName: offer.networkName }),
        ...(offer.extendedPanId === undefined ? {} : { extendedPanId: offer.extendedPanId }),
      }))
      .sort((a, b) => a.instanceName.localeCompare(b.instanceName));
  } catch {
    deps.log('warn', 'sharing code offers not listed');
    return [];
  }
}
