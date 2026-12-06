import { DnsMessageType, DnsRecordClass, DnsRecordType, type DnsRecord, type DnssdName, type DnssdNames } from '@matter/main';

import type { MeshcopSource } from '../thread/borderRouterBrowser.js';
import { MESHCOP_SERVICE, type MeshcopService } from '../thread/meshcop.js';

const INSTANCE_SUFFIX = '._meshcop._udp.local';
const REFRESH_MS = 40_000;
const STARTUP_RETRIES_MS = [2_000, 6_000];

const isInstanceRecord = (record: DnsRecord): boolean => {
  const name = record.name.toLowerCase();
  return name === MESHCOP_SERVICE || name.endsWith(INSTANCE_SUFFIX);
};

function addressesOf(names: DnssdNames, name: DnssdName): string[] {
  const srv = [...name.records].find(record => record.recordType === DnsRecordType.SRV);
  if (srv === undefined) return [];
  const host = names.maybeGet((srv.value as { target: string }).target);
  if (host === undefined) return [];
  return [...host.records]
    .filter(record => record.recordType === DnsRecordType.A || record.recordType === DnsRecordType.AAAA)
    .map(record => String(record.value));
}

export function openMeshcopSource(names: DnssdNames, log: (level: 'warn', message: string, fields?: Record<string, unknown>) => void): MeshcopSource {
  const abort = new AbortController();
  names.filters.add(isInstanceRecord, [MESHCOP_SERVICE]);

  const type = names.get(MESHCOP_SERVICE);
  const hold = (): void => undefined;
  type.on(hold);
  const refresh = (): void => {
    void names.socket.send({
      messageType: DnsMessageType.Query,
      queries: [{ name: MESHCOP_SERVICE, recordClass: DnsRecordClass.IN, recordType: DnsRecordType.PTR }],
      answers: [],
    }).catch((error: unknown) => {
      if (!abort.signal.aborted) log('warn', 'border router refresh failed', { error: String(error) });
    });
  };
  refresh();
  const startup = STARTUP_RETRIES_MS.map(delay => setTimeout(refresh, delay));
  const timer = setInterval(refresh, REFRESH_MS);

  return {
    services(): MeshcopService[] {
      const found: MeshcopService[] = [];
      for (const name of names.discoveredNames) {
        if (!name.qname.toLowerCase().endsWith(INSTANCE_SUFFIX)) continue;
        const addresses = addressesOf(names, name);
        if (addresses.length === 0) continue;
        const txt = new Map<string, Uint8Array>();
        for (const key of name.parameters.keys()) {
          const value = name.parameters.raw(key);
          if (value !== undefined) txt.set(key, new Uint8Array(value));
        }
        found.push({
          instance: name.qname.slice(0, -INSTANCE_SUFFIX.length),
          txt,
          addresses,
        });
      }
      return found;
    },

    close() {
      abort.abort();
      clearInterval(timer);
      for (const handle of startup) clearTimeout(handle);
      names.filters.delete(isInstanceRecord);
      type.off(hold);
    },
  };
}
