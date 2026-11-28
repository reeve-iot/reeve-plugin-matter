import { isIP } from 'node:net';

export const MESHCOP_SERVICE = '_meshcop._udp.local';
export const MAX_BORDER_ROUTERS = 32;
const MAX_TEXT = 64;
const MAX_ADDRESSES = 8;
const ROLES = ['detached', 'child', 'router', 'leader'] as const;

export interface MeshcopService {
  readonly instance: string;
  readonly txt: ReadonlyMap<string, Uint8Array>;
  readonly addresses: readonly string[];
}

export interface BorderRouterPayload {
  readonly instanceName: string;
  readonly extendedAddress: string;
  readonly extendedPanId: string;
  readonly omrPrefix?: string;
  readonly omrPrefixStatus: 'missing' | 'malformed' | 'present';
  readonly borderAgentId?: string;
  readonly networkName?: string;
  readonly vendorName?: string;
  readonly modelName?: string;
  readonly threadVersion?: string;
  readonly role?: string;
  readonly partitionId?: string;
  readonly hasActiveTimestamp: boolean;
  readonly activeTimestamp?: string;
  readonly addresses: readonly string[];
  readonly restUrl?: string;
}

const hex = (bytes: Uint8Array): string => Buffer.from(bytes).toString('hex');

function clean(raw: string): string | undefined {
  const text = raw.replace(/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/gu, '').trim();
  const clipped = [...text].slice(0, MAX_TEXT).join('');
  return clipped === '' ? undefined : clipped;
}

const textOf = (bytes: Uint8Array | undefined): string | undefined =>
  bytes === undefined ? undefined : clean(new TextDecoder().decode(bytes));

function roleOf(sb: Uint8Array | undefined): string | undefined {
  if (sb === undefined || sb.length !== 4) return undefined;
  const value = ((sb[0]! << 24) | (sb[1]! << 16) | (sb[2]! << 8) | sb[3]!) >>> 0;
  return ROLES[(value >>> 9) & 0b11];
}

function addressesOf(raw: readonly string[]): string[] {
  const unique = new Set<string>();
  for (const candidate of raw) {
    const address = candidate.split('%', 1)[0]!;
    if (isIP(address) !== 0) unique.add(address);
  }
  const all = [...unique];
  return [...all.filter(a => isIP(a) === 4), ...all.filter(a => isIP(a) === 6)].slice(0, MAX_ADDRESSES);
}

function omrPrefixOf(raw: Uint8Array | undefined): { prefix?: string; status: 'missing' | 'malformed' | 'present' } {
  if (raw === undefined) return { status: 'missing' };
  if (raw.length < 2) return { status: 'malformed' };
  const prefixLength = raw[0]!;
  if (prefixLength < 1 || prefixLength > 128 || raw.length < 1 + Math.ceil(prefixLength / 8)) return { status: 'malformed' };
  const bytes = new Uint8Array(16);
  bytes.set(raw.subarray(1, 1 + Math.ceil(prefixLength / 8)));
  const remainingBits = prefixLength % 8;
  if (remainingBits !== 0) bytes[Math.ceil(prefixLength / 8) - 1] &= 0xff << (8 - remainingBits);
  const groups = Array.from({ length: 8 }, (_, index) =>
    ((bytes[index * 2]! << 8) | bytes[index * 2 + 1]!).toString(16).padStart(4, '0'));
  return { prefix: `${groups.join(':')}/${prefixLength}`, status: 'present' };
}

export function parseMeshcopService(service: MeshcopService): BorderRouterPayload | undefined {
  const txt = new Map<string, Uint8Array>();
  for (const [key, value] of service.txt) txt.set(key.toLowerCase(), value);

  const xa = txt.get('xa');
  const xp = txt.get('xp');
  if (xa?.length !== 8 || xp?.length !== 8) return undefined;

  const id = txt.get('id');
  const pt = txt.get('pt');
  const fields = {
    borderAgentId: id?.length === 16 ? hex(id) : undefined,
    networkName: textOf(txt.get('nn')),
    vendorName: textOf(txt.get('vn')),
    modelName: textOf(txt.get('mn')),
    threadVersion: textOf(txt.get('tv')),
    role: roleOf(txt.get('sb')),
    partitionId: pt?.length === 4 ? hex(pt) : undefined,
  };
  const omr = omrPrefixOf(txt.get('omr'));
  const at = txt.get('at');
  return {
    instanceName: clean(service.instance) ?? hex(xa),
    extendedAddress: hex(xa),
    extendedPanId: hex(xp),
    ...(omr.prefix === undefined ? {} : { omrPrefix: omr.prefix }),
    omrPrefixStatus: omr.status,
    ...Object.fromEntries(Object.entries(fields).filter(([, value]) => value !== undefined)),
    hasActiveTimestamp: txt.has('at'),
    ...(at?.length === 8 ? { activeTimestamp: hex(at) } : {}),
    addresses: addressesOf(service.addresses),
  };
}

export function boundBorderRouters(entries: readonly BorderRouterPayload[], configuredExtendedPanId?: string): BorderRouterPayload[] {
  const configured = (entry: BorderRouterPayload): number =>
    configuredExtendedPanId !== undefined && entry.extendedPanId === configuredExtendedPanId.toLowerCase() ? 0 : 1;
  const ordered = [...entries].sort(
    (a, b) =>
      configured(a) - configured(b) ||
      a.extendedAddress.localeCompare(b.extendedAddress) ||
      a.instanceName.localeCompare(b.instanceName),
  );
  const byAddress = new Map<string, BorderRouterPayload>();
  for (const entry of ordered) if (!byAddress.has(entry.extendedAddress)) byAddress.set(entry.extendedAddress, entry);
  return [...byAddress.values()].slice(0, MAX_BORDER_ROUTERS);
}
