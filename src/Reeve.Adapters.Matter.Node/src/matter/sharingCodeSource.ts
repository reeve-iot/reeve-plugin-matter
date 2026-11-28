import { DnsMessageType, DnsRecordClass, DnsRecordType, type DnsRecord, type DnssdName, type DnssdNames } from '@matter/main';

import { parseMeshcopService } from '../thread/meshcop.js';

const CODE_SERVICE = '_meshcop-e._udp.local';
const BR_SERVICE = '_meshcop._udp.local';
const CODE_SUFFIX = `.${CODE_SERVICE}`;
const BR_SUFFIX = `.${BR_SERVICE}`;

export interface SharingOffer {
  readonly instance: string;
  readonly port: number;
  readonly addresses: readonly string[];
  readonly networkName?: string;
  readonly extendedPanId?: string;
}

export interface SharingCodeSource {
  offers(): readonly SharingOffer[];
  refresh(): void;
  close(): void;
}

export interface DiscoverTiming {
  readonly windowMs: number;
  readonly settleMs: number;
  readonly pollMs: number;
  readonly retryAtMs: number;
}

export const DEFAULT_DISCOVER_TIMING: DiscoverTiming = { windowMs: 4_000, settleMs: 1_000, pollMs: 250, retryAtMs: 1_500 };

const isRelevant = (record: DnsRecord): boolean => {
  const name = record.name.toLowerCase();
  return name === CODE_SERVICE || name === BR_SERVICE || name.endsWith(CODE_SUFFIX) || name.endsWith(BR_SUFFIX);
};

function endpointOf(names: DnssdNames, name: DnssdName): { target: string; port: number; addresses: string[] } | undefined {
  const srv = [...name.records].find(record => record.recordType === DnsRecordType.SRV);
  if (srv === undefined) return undefined;
  const { target, port } = srv.value as { target: string; port: number };
  const host = names.maybeGet(target);
  if (host === undefined) return undefined;
  const addresses = [...host.records]
    .filter(record => record.recordType === DnsRecordType.A || record.recordType === DnsRecordType.AAAA)
    .map(record => String(record.value));
  return addresses.length === 0 ? undefined : { target: target.toLowerCase(), port, addresses };
}

function meshOf(name: DnssdName, addresses: readonly string[]): { networkName?: string; extendedPanId?: string } {
  const txt = new Map<string, Uint8Array>();
  for (const key of name.parameters.keys()) {
    const value = name.parameters.raw(key);
    if (value !== undefined) txt.set(key, new Uint8Array(value));
  }
  const parsed = parseMeshcopService({ instance: name.qname, txt, addresses });
  if (parsed === undefined) return {};
  return { extendedPanId: parsed.extendedPanId, ...(parsed.networkName === undefined ? {} : { networkName: parsed.networkName }) };
}

export function openSharingCodeSource(
  names: DnssdNames,
  log: (level: 'warn', message: string, fields?: Record<string, unknown>) => void,
): SharingCodeSource {
  let closed = false;
  names.filters.add(isRelevant, [CODE_SERVICE, BR_SERVICE]);
  const held = [names.get(CODE_SERVICE), names.get(BR_SERVICE)];
  const hold = (): void => undefined;
  held.forEach(type => type.on(hold));

  return {
    offers() {
      if (closed) return [];
      const siblings = new Map<string, DnssdName>();
      for (const name of names.discoveredNames) {
        const qname = name.qname.toLowerCase();
        if (qname.endsWith(BR_SUFFIX)) siblings.set(qname.slice(0, -BR_SUFFIX.length), name);
      }
      const found: SharingOffer[] = [];
      for (const name of names.discoveredNames) {
        if (!name.qname.toLowerCase().endsWith(CODE_SUFFIX)) continue;
        const instance = name.qname.slice(0, -CODE_SUFFIX.length);
        const own = endpointOf(names, name);
        const sibling = siblings.get(instance.toLowerCase());
        const mesh = sibling === undefined ? undefined : endpointOf(names, sibling);
        if (own === undefined || mesh === undefined) continue;
        if (own.target !== mesh.target && !own.addresses.some(address => mesh.addresses.includes(address))) continue;
        found.push({ instance, port: own.port, addresses: own.addresses, ...meshOf(sibling!, mesh.addresses) });
      }
      return found;
    },

    refresh() {
      if (closed) return;
      void names.socket.send({
        messageType: DnsMessageType.Query,
        queries: [CODE_SERVICE, BR_SERVICE].map(name => ({ name, recordClass: DnsRecordClass.IN, recordType: DnsRecordType.PTR })),
        answers: [],
      }).catch((error: unknown) => {
        if (!closed) log('warn', 'sharing code refresh failed', { error: String(error) });
      });
    },

    close() {
      if (closed) return;
      closed = true;
      names.filters.delete(isRelevant);
      held.forEach(type => type.off(hold));
    },
  };
}

const sleep = (ms: number): Promise<void> => new Promise(resolve => setTimeout(resolve, ms));
const keyOf = (offers: readonly SharingOffer[]): string =>
  offers.map(offer => `${offer.instance}|${offer.port}|${offer.addresses.join(',')}`).sort().join(';');

export async function discoverOffers(source: SharingCodeSource, timing: DiscoverTiming = DEFAULT_DISCOVER_TIMING): Promise<readonly SharingOffer[]> {
  const started = Date.now();
  source.refresh();
  let retried = false;
  let lastKey = '';
  let changedAt = started;
  for (;;) {
    await sleep(timing.pollMs);
    const now = Date.now();
    const offers = source.offers();
    const key = keyOf(offers);
    if (key !== lastKey) {
      lastKey = key;
      changedAt = now;
    }
    if (!retried && now - started >= timing.retryAtMs) {
      retried = true;
      source.refresh();
    }
    if (offers.length > 0 && now - changedAt >= timing.settleMs) return offers;
    if (now - started >= timing.windowMs) return offers;
  }
}
