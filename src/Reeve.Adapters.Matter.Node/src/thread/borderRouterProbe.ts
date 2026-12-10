import { isIP } from 'node:net';

import { parseCidr, type Cidr } from '../matter/cidr.js';
import type { HostInterfaces } from '../matter/mdnsInterface.js';
import type { BorderRouterPayload } from './meshcop.js';

export const REST_PROBE_PORT = 8081;
export const REST_PROBE_TIMEOUT_MS = 2_000;
const MAX_PROBED_ADDRESSES = 3;
const MAX_BODY_BYTES = 256;

export type ProbeFetch = (url: string, init: RequestInit) => Promise<Response>;

export interface ProbeScope {
  readonly own: ReadonlySet<string>;
  readonly onLink: readonly Cidr[];
}

export function probeScopeOf(interfaces: HostInterfaces, mdnsInterface: string | undefined): ProbeScope {
  const own = new Set<string>();
  const onLink: Cidr[] = [];
  for (const [name, addresses] of Object.entries(interfaces)) {
    for (const entry of addresses ?? []) {
      own.add(entry.address);
      if (entry.family !== 'IPv4' || entry.internal || (mdnsInterface !== undefined && name !== mdnsInterface)) continue;
      const cidr = parseCidr(entry.cidr ?? '');
      if (!('refused' in cidr)) onLink.push(cidr);
    }
  }
  return { own, onLink };
}

function isProbeable(address: string, scope: ProbeScope): boolean {
  if (scope.own.has(address)) return false;
  if (isIP(address) === 4) {
    const [a, b] = address.split('.').map(Number) as [number, number];
    return !(a === 0 || a === 127 || a >= 224 || (a === 169 && b === 254)) && scope.onLink.some(subnet => subnet.contains(address));
  }
  const lower = address.toLowerCase();
  const first = Number.parseInt(lower.split(':', 1)[0] || '0', 16);
  return !(lower === '::' || lower === '::1' || lower.startsWith('::ffff:') || (first & 0xffc0) === 0xfe80 || (first & 0xff00) === 0xff00);
}

export function probeUrls(addresses: readonly string[], scope: ProbeScope): string[] {
  const usable = addresses.filter(a => isIP(a) !== 0 && isProbeable(a, scope));
  const ordered = [...usable.filter(a => isIP(a) === 4), ...usable.filter(a => isIP(a) === 6)];
  return ordered.slice(0, MAX_PROBED_ADDRESSES).map(a => {
    const host = isIP(a) === 6 ? `[${a}]` : a;
    return `http://${host}:${REST_PROBE_PORT}`;
  });
}

export function matchesBorderAgentId(body: string, advertisedId: string): boolean {
  try {
    const parsed: unknown = JSON.parse(body);
    return typeof parsed === 'string' && parsed !== '' && parsed.toLowerCase() === advertisedId.toLowerCase();
  } catch {
    return false;
  }
}

async function boundedText(response: Response): Promise<string | undefined> {
  const reader = response.body?.getReader();
  if (reader === undefined) return '';
  const chunks: Uint8Array[] = [];
  let size = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    size += value.length;
    if (size > MAX_BODY_BYTES) {
      await reader.cancel().catch(() => undefined);
      return undefined;
    }
    chunks.push(value);
  }
  return Buffer.concat(chunks).toString('utf8');
}

type Probeable = Pick<BorderRouterPayload, 'addresses'> & { readonly borderAgentId?: string };

export async function probeRestUrl(router: Probeable, scope: ProbeScope, doFetch: ProbeFetch = fetch): Promise<string | undefined> {
  if (router.borderAgentId === undefined) return undefined;
  for (const base of probeUrls(router.addresses, scope)) {
    try {
      const response = await doFetch(`${base}/node/ba-id`, {
        method: 'GET',
        redirect: 'error',
        signal: AbortSignal.timeout(REST_PROBE_TIMEOUT_MS),
      });
      if (response.status !== 200) {
        await response.body?.cancel().catch(() => undefined);
        continue;
      }
      const body = await boundedText(response);
      if (body !== undefined && matchesBorderAgentId(body, router.borderAgentId)) return base;
    } catch {
    }
  }
  return undefined;
}
