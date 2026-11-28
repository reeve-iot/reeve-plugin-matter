import { DnsMessageType, DnsRecordClass, DnsRecordType, DnssdNames, Entropy, Environment, Seconds } from '@matter/main';
import { Bytes, DnsCodec, InterfaceType, MdnsSocket, UdpMulticastServer } from '@matter/general';
import { NodeJsNetwork } from '@matter/nodejs';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { openMeshcopSource } from '../src/matter/meshcopSource.js';

interface FakeSocket {
  type: string;
  memberships: unknown[][];
  sent: Uint8Array[];
  listeners: ((data: Uint8Array, remote: { address: string; port: number }) => void)[];
}

const fake = vi.hoisted(() => ({ sockets: [] as FakeSocket[] }));

vi.mock('node:dgram', () => {
  const createSocket = ({ type }: { type: string }) => {
    const socket: FakeSocket = { type, memberships: [], sent: [], listeners: [] };
    fake.sockets.push(socket);
    return {
      on(event: string, listener: FakeSocket['listeners'][number]) { if (event === 'message') socket.listeners.push(listener); },
      removeListener() {}, off() {}, setBroadcast() {}, setMulticastInterface() {},
      bind(_port: number, _host: string | undefined, callback: () => void) { callback(); },
      address() { return { address: '0.0.0.0', port: 5353 }; },
      addMembership(...args: unknown[]) { socket.memberships.push(args); },
      dropMembership() {},
      send(bytes: Uint8Array, _port: number, _address: string, callback: (error?: Error | null) => void) {
        socket.sent.push(bytes);
        callback();
      },
      close(callback?: () => void) { callback?.(); },
    };
  };
  return { createSocket, default: { createSocket } };
});

vi.mock('node:os', async importOriginal => {
  const actual = await importOriginal<typeof import('node:os')>();
  const entry = { netmask: '', mac: '00:00:00:00:00:01', internal: false, cidr: null };
  const networkInterfaces = () => ({
    net1: [
      { ...entry, address: '192.0.2.1', family: 'IPv4' },
      { ...entry, address: 'fe80::1', family: 'IPv6', scopeid: 2 },
    ],
  });
  return { ...actual, networkInterfaces, default: { ...actual, networkInterfaces } };
});

const INTERFACE_IPV4 = '192.0.2.1';

describe('meshcop refresh on matter.js multicast transport', () => {
  afterEach(() => {
    fake.sockets.length = 0;
    vi.restoreAllMocks();
    vi.useRealTimers();
  });

  async function openSeam() {
    vi.useFakeTimers();
    vi.spyOn(NodeJsNetwork.prototype, 'getIpMac').mockReturnValue({ mac: '00:00:00:00:00:01', ipV4: [INTERFACE_IPV4], ipV6: ['fe80::1'] });
    vi.spyOn(NodeJsNetwork.prototype, 'getNetInterfaces').mockReturnValue([{ name: 'net1', type: InterfaceType.Unspecified }]);
    const server = await UdpMulticastServer.create({
      network: new NodeJsNetwork(),
      netInterface: 'net1',
      listeningPort: 5353,
      broadcastAddressIpv4: '224.0.0.251',
      broadcastAddressIpv6: 'ff02::fb',
    });
    const names = new DnssdNames({ socket: new MdnsSocket(server), entropy: Environment.default.get(Entropy) });
    const source = openMeshcopSource(names, () => undefined);
    return {
      source,
      async close() {
        source.close();
        await names.close();
        await server.close();
      },
    };
  }

  const refreshesOn = (family: string) =>
    fake.sockets
      .filter(socket => socket.type === family)
      .flatMap(socket => socket.sent)
      .map(bytes => DnsCodec.decode(Bytes.of(bytes)))
      .filter(message => message?.messageType === DnsMessageType.Query && message.queries.some(query => query.name === '_meshcop._udp.local'));

  const answerOnIpv6 = () => {
    const record = (name: string, recordType: DnsRecordType, value: unknown) => ({ name, recordType, recordClass: DnsRecordClass.IN, ttl: Seconds(120), value });
    const bytes = DnsCodec.encode({
      messageType: DnsMessageType.Response,
      transactionId: 0,
      queries: [],
      authorities: [],
      answers: [record('_meshcop._udp.local', DnsRecordType.PTR, 'Hub._meshcop._udp.local')],
      additionalRecords: [
        record('Hub._meshcop._udp.local', DnsRecordType.SRV, { priority: 0, weight: 0, port: 49152, target: 'hub.local' }),
        record('hub.local', DnsRecordType.AAAA, 'fd00::20'),
      ],
    });
    for (const socket of fake.sockets.filter(candidate => candidate.type === 'udp6')) {
      for (const listener of socket.listeners) listener(bytes, { address: 'fe80::20', port: 5353 });
    }
  };

  it('joins the IPv4 mDNS group on the configured interface address', async () => {
    const seam = await openSeam();
    const ipv4 = fake.sockets.filter(socket => socket.type === 'udp4');
    expect(ipv4.flatMap(socket => socket.memberships)).toContainEqual(['224.0.0.251', INTERFACE_IPV4]);
    await seam.close();
  });

  it('refreshes on the IPv4 and the IPv6 socket with no known answers after a router is cached', async () => {
    const seam = await openSeam();
    await vi.advanceTimersByTimeAsync(10_000);
    answerOnIpv6();
    expect(seam.source.services()).toHaveLength(1);
    for (const socket of fake.sockets) socket.sent.length = 0;
    await vi.advanceTimersByTimeAsync(40_000);
    for (const family of ['udp4', 'udp6']) {
      const queries = refreshesOn(family);
      expect(queries).toHaveLength(1);
      expect(queries[0]!.answers).toEqual([]);
      expect(queries[0]!.queries.map(query => query.recordType)).toEqual([DnsRecordType.PTR]);
    }
    await seam.close();
  });
});
