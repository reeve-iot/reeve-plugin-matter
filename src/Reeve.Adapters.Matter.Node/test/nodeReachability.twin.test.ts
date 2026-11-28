import { describe, expect, it } from 'vitest';

import {
  toNodeReachabilityPayload,
  type ReachabilityPeer,
} from '../src/matter/nodeReachability.js';
import { serializeDataEnvelope } from '../src/session/dataEnvelopeJson.js';
import { pinCases } from './support/wireFixtures.js';

function peer(nodeId: bigint, overrides: Partial<Reachability> = {}): ReachabilityPeer {
  const state: Reachability = {
    addressCount: 2,
    isReachable: true,
    isResolving: false,
    timeOfflineMs: 0,
    ...overrides,
  };
  return {
    address: { nodeId },
    service: {
      addresses: { size: state.addressCount },
      status: { isReachable: state.isReachable, isResolving: state.isResolving },
    },
    timeOffline: state.timeOfflineMs,
    descriptor: { operationalAddress: { ip: 'fd00:db8:0:1::1234' } },
  };
}

interface Reachability {
  addressCount: number;
  isReachable: boolean;
  isResolving: boolean;
  timeOfflineMs: number;
}

describe('the matterNodeReachability payload the C# records are tested against', () => {
  pinCases('node-reachability', {
    nodes: () => toNodeReachabilityPayload([
      peer(0x1122334455667788n, { addressCount: 0, isReachable: false, isResolving: true, timeOfflineMs: 3_600_000 }),
      { ...peer(6n), descriptor: { operationalAddress: undefined } },
    ], '2026-08-15T09:00:00.000Z'),
    emptyFabric: () => toNodeReachabilityPayload([], '2026-08-15T09:00:00.000Z'),
  });

  it('carries the node id as a bigint, because a 19-digit id does not survive Number()', () => {
    const random = 0x1122334455667799n;
    const payload = toNodeReachabilityPayload([peer(random)], 'ts');

    expect(payload.nodes[0]!.nodeId).toBe(random);
    expect(typeof payload.nodes[0]!.nodeId).toBe('bigint');
  });

  it('reports zero known addresses as zero — that is the whole diagnostic', () => {
    const payload = toNodeReachabilityPayload(
      [peer(5n, { addressCount: 0, isReachable: false, isResolving: true, timeOfflineMs: 3_600_000 })],
      'ts',
    );

    expect(payload.nodes[0]).toMatchObject({
      addressCount: 0,
      isReachable: false,
      isResolving: true,
      timeOfflineMs: 3_600_000,
    });
  });

  it('reports the persisted address when the mDNS cache is empty, and omits it when there is none', () => {
    const noCache = peer(5n, { addressCount: 0 });
    const neverLocated = { ...peer(6n, { addressCount: 0 }), descriptor: { operationalAddress: undefined } };

    const [cached, none] = toNodeReachabilityPayload([noCache, neverLocated], 'ts').nodes;

    expect(cached).toMatchObject({ addressCount: 0, lastKnownAddress: 'fd00:db8:0:1::1234' });
    expect('lastKnownAddress' in none!).toBe(false);
  });

  it('reports an empty fabric as an empty list rather than omitting the field', () => {
    const payload = toNodeReachabilityPayload([], 'ts');
    expect(payload.nodes).toEqual([]);
    expect('nodes' in payload).toBe(true);
  });

  it('survives the real envelope encoder with its node ids intact', () => {
    const random = 0x1122334455667799n;
    const bytes = serializeDataEnvelope({
      messageId: 'm1',
      type: 'DATA',
      payload: toNodeReachabilityPayload([peer(random, { addressCount: 0 })], '2026-08-15T09:00:00.000Z'),
      dataKind: 'matterNodeReachability',
    });

    const wire = new TextDecoder().decode(bytes);
    expect(wire).toContain(`"nodeId":${random}`);
    expect(wire).toContain('"addressCount":0');
    expect(wire).not.toContain(`"nodeId":"`);
    expect(JSON.parse(wire).payload.nodes[0].addressCount).toBe(0);
  });

  it('skips a peer with no address rather than inventing node 0', () => {
    const nameless = { ...peer(5n), address: undefined } as unknown as ReachabilityPeer;
    expect(toNodeReachabilityPayload([nameless, peer(7n)], 'ts').nodes.map(n => n.nodeId)).toEqual([7n]);
  });
});
