import { AsyncObservable, DnsMessageType, DnsRecordClass, DnsRecordType, DnssdNames, Entropy, Environment, Seconds } from '@matter/main';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { openMeshcopSource } from '../src/matter/meshcopSource.js';
import { parseMeshcopService } from '../src/thread/meshcop.js';
import { BA_ID, XA, XP, sbWithRole } from './support/meshcopServices.js';

const TYPE = '_meshcop._udp.local';
const INSTANCE = `Acme Hub.${TYPE}`;
const HOST = 'acme-hub.local';

const hex = (text: string) => Buffer.from(text, 'hex');
const entry = (key: string, value: Uint8Array) => Uint8Array.from([...Buffer.from(`${key}=`), ...value]);
const record = (name: string, recordType: DnsRecordType, value: unknown, ttl = 4500) => ({
  name,
  recordType,
  recordClass: DnsRecordClass.IN,
  ttl: Seconds(ttl),
  value,
});

const advertisement = {
  messageType: DnsMessageType.Response,
  transactionId: 0,
  queries: [],
  authorities: [],
  sourceIntf: 'eth0',
  answers: [record(TYPE, DnsRecordType.PTR, INSTANCE)],
  additionalRecords: [
    record(INSTANCE, DnsRecordType.SRV, { priority: 0, weight: 0, port: 49152, target: HOST }, 120),
    record(INSTANCE, DnsRecordType.TXT, [
      entry('xa', hex(XA)),
      entry('xp', hex(XP)),
      entry('id', hex(BA_ID)),
      entry('sb', sbWithRole(3)),
      Buffer.from('nn=HomeMesh'),
    ]),
    record(HOST, DnsRecordType.A, '192.0.2.20', 120),
    record(HOST, DnsRecordType.AAAA, 'fd00::20', 120),
  ],
};

function open(respond: (queryIndex: number) => boolean = () => false) {
  const receipt = new AsyncObservable<[message: unknown], void>();
  const sent: { queries: { name: string; recordType: DnsRecordType }[]; answers: unknown[] }[] = [];
  const noop = () => undefined;
  const hear = (message: unknown) => receipt.emit(message);
  const socket = {
    receipt,
    registerRelevantNames: noop,
    addRelevantName: noop,
    removeRelevantName: noop,
    unregisterRelevantNames: noop,
    send: async (message: (typeof sent)[number]) => {
      sent.push(message);
      if (respond(sent.length - 1)) void hear(advertisement);
    },
  };
  const names = new DnssdNames({ socket: socket as never, entropy: Environment.default.get(Entropy) });
  const source = openMeshcopSource(names, () => undefined);
  return { names, source, sent, hear };
}

let opened: ReturnType<typeof open> | undefined;
afterEach(async () => {
  opened?.source.close();
  await opened?.names.close();
  opened = undefined;
  vi.useRealTimers();
});

describe('browsing _meshcop._udp through matter.js', () => {
  it('asks the LAN for border routers', async () => {
    opened = open();
    await new Promise(resolve => setTimeout(resolve, 50));
    expect(opened.sent.flatMap(m => m.queries)).toContainEqual(expect.objectContaining({ name: TYPE, recordType: DnsRecordType.PTR }));
  });

  it('refreshes with no known answers even after records are cached, so silent caches cannot suppress fresh ones', async () => {
    vi.useFakeTimers();
    opened = open();
    await vi.advanceTimersByTimeAsync(10_000);
    await opened.hear(advertisement);
    expect(opened.source.services()).toHaveLength(1);
    opened.sent.length = 0;
    await vi.advanceTimersByTimeAsync(40_000);
    const refreshes = opened.sent.filter(m => m.queries.some(q => q.name === TYPE));
    expect(refreshes).toHaveLength(1);
    expect(refreshes[0]!.answers).toEqual([]);
  });

  it('keeps a live router listed when one refresh answer is lost', async () => {
    vi.useFakeTimers();
    opened = open(index => index !== 3);
    await vi.advanceTimersByTimeAsync(140_000);
    expect(opened.source.services()).toHaveLength(1);
  });

  it('turns an advertisement into the parsed entry, addresses included', async () => {
    opened = open();
    await opened.hear(advertisement);
    const services = opened.source.services();
    expect(services).toHaveLength(1);
    expect(parseMeshcopService(services[0]!)).toMatchObject({
      instanceName: 'Acme Hub',
      extendedAddress: XA,
      extendedPanId: XP,
      borderAgentId: BA_ID,
      networkName: 'HomeMesh',
      role: 'leader',
      addresses: ['192.0.2.20', 'fd00::20'],
    });
  });

  it('drops a silent router when its address records expire and lists it again when it answers', async () => {
    vi.useFakeTimers();
    opened = open();
    await opened.hear(advertisement);
    expect(opened.source.services()).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(130_000);
    expect(opened.source.services()).toEqual([]);
    await opened.hear(advertisement);
    expect(opened.source.services()).toHaveLength(1);
  });

  it('ignores records of any other service, and lists nothing before an advertisement', async () => {
    opened = open();
    expect(opened.source.services()).toEqual([]);
    await opened.hear({
      ...advertisement,
      answers: [record('_matterc._udp.local', DnsRecordType.PTR, 'x._matterc._udp.local')],
      additionalRecords: [record('x._matterc._udp.local', DnsRecordType.TXT, [Buffer.from('D=1')])],
    });
    expect(opened.source.services()).toEqual([]);
  });

  it('stops listening for border routers and refreshing once closed', async () => {
    vi.useFakeTimers();
    opened = open();
    opened.source.close();
    opened.sent.length = 0;
    await vi.advanceTimersByTimeAsync(200_000);
    expect(opened.sent).toEqual([]);
    expect(opened.names.filters.size).toBe(0);
  });
});
