import { AsyncObservable, DnsMessageType, DnsRecordClass, DnsRecordType, DnssdNames, Entropy, Environment, Seconds } from '@matter/main';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { discoverOffers, openSharingCodeSource } from '../src/matter/sharingCodeSource.js';

const CODE_TYPE = '_meshcop-e._udp.local';
const BR_TYPE = '_meshcop._udp.local';
const HOST = 'acme-hub.local';

const record = (name: string, recordType: DnsRecordType, value: unknown, ttl = 4500) => ({
  name,
  recordType,
  recordClass: DnsRecordClass.IN,
  ttl: Seconds(ttl),
  value,
});

const xp = Buffer.from('0102030405060708', 'hex');
const xa = Buffer.from('1112131415161718', 'hex');

function advertisement(options: { instance?: string; port?: number; host?: string; withSibling?: boolean; siblingHost?: string; addresses?: string[]; txt?: boolean } = {}) {
  const instance = options.instance ?? 'Acme Hub';
  const host = options.host ?? HOST;
  const codeName = `${instance}.${CODE_TYPE}`;
  const brName = `${instance}.${BR_TYPE}`;
  const siblingHost = options.siblingHost ?? host;
  return {
    messageType: DnsMessageType.Response,
    transactionId: 0,
    queries: [],
    authorities: [],
    sourceIntf: 'eth0',
    answers: [record(CODE_TYPE, DnsRecordType.PTR, codeName), ...(options.withSibling === false ? [] : [record(BR_TYPE, DnsRecordType.PTR, brName)])],
    additionalRecords: [
      record(codeName, DnsRecordType.SRV, { priority: 0, weight: 0, port: options.port ?? 49153, target: host }, 120),
      ...(options.withSibling === false ? [] : [record(brName, DnsRecordType.SRV, { priority: 0, weight: 0, port: 49152, target: siblingHost }, 120)]),
      ...(options.addresses ?? ['192.0.2.20', 'fd00::20']).map(address =>
        record(host, address.includes(':') ? DnsRecordType.AAAA : DnsRecordType.A, address, 120)),
      ...(siblingHost === host ? [] : [record(siblingHost, DnsRecordType.A, '192.0.2.99', 120)]),
      ...(options.txt === true ? [record(brName, DnsRecordType.TXT, [Buffer.concat([Buffer.from('nn=Nest Mesh')]), Buffer.concat([Buffer.from('xp='), xp]), Buffer.concat([Buffer.from('xa='), xa])], 120)] : []),
    ],
  };
}

function open() {
  const receipt = new AsyncObservable<[message: unknown], void>();
  const sent: { queries: { name: string; recordType: DnsRecordType }[]; answers: unknown[] }[] = [];
  const noop = () => undefined;
  const socket = {
    receipt,
    registerRelevantNames: noop,
    addRelevantName: noop,
    removeRelevantName: noop,
    unregisterRelevantNames: noop,
    send: async (message: (typeof sent)[number]) => { sent.push(message); },
  };
  const names = new DnssdNames({ socket: socket as never, entropy: Environment.default.get(Entropy) });
  const source = openSharingCodeSource(names, () => undefined);
  return { names, source, sent, hear: (message: unknown) => receipt.emit(message) };
}

let opened: ReturnType<typeof open> | undefined;
afterEach(async () => {
  opened?.source.close();
  await opened?.names.close();
  opened = undefined;
  vi.useRealTimers();
});

describe('browsing _meshcop-e._udp through matter.js', () => {
  it('lists nothing before a hub offers a code, and queries nothing until asked', async () => {
    opened = open();
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(opened.source.offers()).toEqual([]);
    expect(opened.sent).toEqual([]);
  });

  it('asks for both services with no known answers when refreshed', async () => {
    opened = open();
    opened.source.refresh();
    await new Promise(resolve => setTimeout(resolve, 20));
    const queries = opened.sent.flatMap(message => message.queries);
    expect(queries).toContainEqual(expect.objectContaining({ name: CODE_TYPE, recordType: DnsRecordType.PTR }));
    expect(queries).toContainEqual(expect.objectContaining({ name: BR_TYPE, recordType: DnsRecordType.PTR }));
    expect(opened.sent.every(message => message.answers.length === 0)).toBe(true);
  });

  it('turns an advertisement into an offer with the code port and the host\'s addresses', async () => {
    opened = open();
    await opened.hear(advertisement());
    expect(opened.source.offers()).toEqual([
      { instance: 'Acme Hub', port: 49153, addresses: ['192.0.2.20', 'fd00::20'] },
    ]);
  });

  it('names the mesh its _meshcop._udp sibling advertises, and leaves it out when the TXT record is silent', async () => {
    opened = open();
    await opened.hear(advertisement({ txt: true }));
    expect(opened.source.offers()).toEqual([
      { instance: 'Acme Hub', port: 49153, addresses: ['192.0.2.20', 'fd00::20'], networkName: 'Nest Mesh', extendedPanId: '0102030405060708' },
    ]);
    await opened.hear(advertisement({ instance: 'Plain', host: 'plain-hub.local', addresses: ['192.0.2.21'] }));
    expect(opened.source.offers().find(offer => offer.instance === 'Plain')).not.toHaveProperty('extendedPanId');
  });

  it('lists a hub only when its _meshcop._udp sibling of the same name is on the same host', async () => {
    opened = open();
    await opened.hear(advertisement({ instance: 'Alone', withSibling: false }));
    expect(opened.source.offers()).toEqual([]);
    await opened.hear(advertisement({ instance: 'Other', host: 'other-hub.local', siblingHost: 'impostor.local', addresses: ['192.0.2.30'] }));
    expect(opened.source.offers()).toEqual([]);
  });

  it('drops a hub once its records expire, since the code window closed', async () => {
    vi.useFakeTimers();
    opened = open();
    await opened.hear(advertisement());
    expect(opened.source.offers()).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(130_000);
    expect(opened.source.offers()).toEqual([]);
  });

  it('ignores records of any other service', async () => {
    opened = open();
    await opened.hear({
      ...advertisement(),
      answers: [record('_matterc._udp.local', DnsRecordType.PTR, 'x._matterc._udp.local')],
      additionalRecords: [record('x._matterc._udp.local', DnsRecordType.TXT, [Buffer.from('D=1')])],
    });
    expect(opened.source.offers()).toEqual([]);
  });

  it('stops listening and lists nothing once closed', async () => {
    opened = open();
    await opened.hear(advertisement());
    opened.source.close();
    expect(opened.source.offers()).toEqual([]);
    expect(opened.names.filters.size).toBe(0);
    opened.sent.length = 0;
    opened.source.refresh();
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(opened.sent).toEqual([]);
  });
});

describe('waiting for a hub to answer', () => {
  it('asks again part-way through, so one lost query does not hide a hub', async () => {
    vi.useFakeTimers();
    opened = open();
    const pending = discoverOffers(opened.source, { windowMs: 4_000, settleMs: 1_000, pollMs: 250, retryAtMs: 1_500 });
    await vi.advanceTimersByTimeAsync(4_100);
    await pending;
    const asks = opened.sent.filter(message => message.queries.some(query => query.name === CODE_TYPE));
    expect(asks).toHaveLength(2);
  });

  it('returns early once an offer has stayed unchanged for the settle time', async () => {
    vi.useFakeTimers();
    opened = open();
    const started = Date.now();
    const pending = discoverOffers(opened.source, { windowMs: 4_000, settleMs: 1_000, pollMs: 250, retryAtMs: 1_500 });
    await vi.advanceTimersByTimeAsync(300);
    await opened.hear(advertisement());
    await vi.advanceTimersByTimeAsync(1_300);
    const offers = await pending;
    expect(offers.map(offer => offer.instance)).toEqual(['Acme Hub']);
    expect(Date.now() - started).toBeLessThan(2_500);
  });

  it('keeps waiting while a second hub is still arriving', async () => {
    vi.useFakeTimers();
    opened = open();
    const pending = discoverOffers(opened.source, { windowMs: 4_000, settleMs: 1_000, pollMs: 250, retryAtMs: 1_500 });
    await opened.hear(advertisement());
    await vi.advanceTimersByTimeAsync(800);
    await opened.hear(advertisement({ instance: 'Second', host: 'second-hub.local', addresses: ['192.0.2.21'] }));
    await vi.advanceTimersByTimeAsync(3_500);
    expect((await pending).map(offer => offer.instance).sort()).toEqual(['Acme Hub', 'Second']);
  });

  it('gives up with an empty list when no hub offers a code', async () => {
    vi.useFakeTimers();
    opened = open();
    const pending = discoverOffers(opened.source, { windowMs: 4_000, settleMs: 1_000, pollMs: 250, retryAtMs: 1_500 });
    await vi.advanceTimersByTimeAsync(4_100);
    expect(await pending).toEqual([]);
  });
});
