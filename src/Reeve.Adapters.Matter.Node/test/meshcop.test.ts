import { describe, expect, it } from 'vitest';

import { MAX_BORDER_ROUTERS, boundBorderRouters, parseMeshcopService } from '../src/thread/meshcop.js';
import { BA_ID, XA, XP, service } from './support/meshcopServices.js';

describe('reading a _meshcop._udp record', () => {
  it('keeps identity, display fields, role, partition and addresses', () => {
    expect(parseMeshcopService(service({ role: 3, addresses: ['192.0.2.20', 'fd00::1'] }))).toEqual({
      instanceName: 'Acme Hub',
      extendedAddress: XA,
      extendedPanId: XP,
      omrPrefixStatus: 'missing',
      borderAgentId: BA_ID,
      networkName: 'HomeMesh',
      vendorName: 'Acme',
      modelName: 'Hub1',
      threadVersion: '1.4.0',
      role: 'leader',
      partitionId: '01020304',
      hasActiveTimestamp: true,
      activeTimestamp: '0000000000000001',
      addresses: ['192.0.2.20', 'fd00::1'],
    });
  });

  it.each([
    [0, 'detached'],
    [1, 'child'],
    [2, 'router'],
    [3, 'leader'],
  ])('reads role bits 9-10 as %i = %s', (bits, role) => {
    expect(parseMeshcopService(service({ role: bits }))?.role).toBe(role);
  });

  it('is not fooled by the neighbouring sb bits', () => {
    const noisy = service({ role: 1 });
    noisy.txt.set('sb', Uint8Array.from([0xff, 0xff, 0xfb, 0xff]));
    expect(parseMeshcopService(noisy)?.role).toBe('child');
  });

  it.each(['xa', 'xp'])('drops a record without %s', key => {
    expect(parseMeshcopService(service({ omit: [key] }))).toBeUndefined();
  });

  it.each([
    ['xa', '0102'],
    ['xp', '0102030405060708090a'],
  ])('drops a record whose %s is not 8 bytes', (key, value) => {
    expect(parseMeshcopService(service(key === 'xa' ? { xa: value } : { xp: value }))).toBeUndefined();
  });

  it('reports a detached router: no pt, no at, and the id and names left out when absent', () => {
    const entry = parseMeshcopService(service({ pt: null, at: false, role: 0, omit: ['id', 'nn', 'vn', 'mn', 'tv'] }));
    expect(entry).toMatchObject({ role: 'detached', hasActiveTimestamp: false, addresses: ['192.0.2.20'] });
    expect(entry).not.toHaveProperty('partitionId');
    for (const key of ['borderAgentId', 'networkName', 'vendorName', 'modelName', 'threadVersion']) {
      expect(entry).not.toHaveProperty(key);
    }
  });

  it('reports the Active Timestamp only when `at` is exactly 8 bytes', () => {
    expect(parseMeshcopService(service({ extra: [['at', Uint8Array.from([0, 0, 0, 0, 0x12, 0x34, 0xab, 0xCD])]] })))
      .toMatchObject({ hasActiveTimestamp: true, activeTimestamp: '00000000' + '1234abcd' });

    for (const length of [7, 9]) {
      const odd = parseMeshcopService(service({ extra: [['at', new Uint8Array(length).fill(1)]] }));
      expect(odd).toMatchObject({ hasActiveTimestamp: true });
      expect(odd).not.toHaveProperty('activeTimestamp');
    }
    expect(parseMeshcopService(service({ at: false }))).not.toHaveProperty('activeTimestamp');
  });

  it('leaves an id of the wrong size out, since it could never be verified', () => {
    expect(parseMeshcopService(service({ id: '0011' }))).not.toHaveProperty('borderAgentId');
  });

  it('reads keys case-insensitively, as DNS-SD does', () => {
    const upper = service();
    for (const [key, value] of [...upper.txt]) {
      upper.txt.delete(key);
      upper.txt.set(key.toUpperCase(), value);
    }
    expect(parseMeshcopService(upper)?.extendedAddress).toBe(XA);
  });

  it('parses a valid binary /64 OMR prefix', () => {
    const entry = parseMeshcopService(service({ extra: [['omr', Uint8Array.from([64, 0xfd, 0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xde])]] }))!;
    expect(entry.omrPrefix).toBe('fd12:3456:789a:bcde:0000:0000:0000:0000/64');
    expect(entry.omrPrefixStatus).toBe('present');
    expect(parseMeshcopService(service({ extra: [['omr', Uint8Array.from([64, 0xfd, 0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xde, 0xff])]] }))?.omrPrefix)
      .toBe(entry.omrPrefix);
  });

  it('tolerates missing and malformed OMR TXT values without dropping the router', () => {
    expect(parseMeshcopService(service())?.omrPrefixStatus).toBe('missing');
    expect(parseMeshcopService(service({ extra: [['omr', Uint8Array.from([64, 0xfd])]] }))?.omrPrefixStatus).toBe('malformed');
    expect(parseMeshcopService(service({ extra: [['omr', Uint8Array.from([0, 0])]] }))?.omrPrefixStatus).toBe('malformed');
    expect(parseMeshcopService(service({ extra: [['omr', Uint8Array.from([129, 0xfd])]] }))?.omrPrefixStatus).toBe('malformed');
  });

  it('clips and cleans what a LAN host controls, so the frame stays small and plain', () => {
    const hostile = service({
      nn: `Net\u0000work‮${'n'.repeat(200)}`,
      instance: 'i'.repeat(500),
      addresses: Array.from({ length: 40 }, (_, i) => `10.0.0.${i + 1}`),
    });
    const entry = parseMeshcopService(hostile)!;
    expect(entry.networkName).toBe(`Network${'n'.repeat(57)}`);
    expect([...entry.instanceName]).toHaveLength(64);
    expect(entry.addresses).toHaveLength(8);
  });

  it('orders addresses IPv4 first, and drops what cannot be an address', () => {
    const entry = parseMeshcopService(service({ addresses: ['fd00::1', 'not an address', '192.0.2.5', 'fe80::1%eth0'] }))!;
    expect(entry.addresses).toEqual(['192.0.2.5', 'fd00::1', 'fe80::1']);
  });
});

describe('bounding the list', () => {
  const entry = (xa: string, instance = xa) => parseMeshcopService(service({ xa, instance }))!;
  const xaOf = (n: number) => n.toString(16).padStart(16, '0');

  it('keys by xa: one router seen twice is listed once, whichever order it arrives in', () => {
    const forward = boundBorderRouters([entry(XA, 'b'), entry(XA, 'a')]);
    const backward = boundBorderRouters([entry(XA, 'a'), entry(XA, 'b')]);
    expect(forward).toHaveLength(1);
    expect(forward).toEqual(backward);
  });

  it('never lists more than the cap, and picks the same routers however they arrive', () => {
    const all = Array.from({ length: MAX_BORDER_ROUTERS + 10 }, (_, i) => entry(xaOf(i + 1)));
    const kept = boundBorderRouters(all);
    expect(kept).toHaveLength(MAX_BORDER_ROUTERS);
    expect(boundBorderRouters([...all].reverse())).toEqual(kept);
  });

  it('keeps the configured mesh first when the cap bites, and lets its xa win over a look-alike in another mesh', () => {
    const configuredXp = '1111111122222222';
    const make = (xa: string, xp: string, instance = xa) => parseMeshcopService(service({ xa, xp, instance }))!;
    const other = Array.from({ length: MAX_BORDER_ROUTERS + 5 }, (_, i) => make(xaOf(i + 1), 'aaaaaaaaaaaaaaaa'));
    const real = [make('ffffffffffffff01', configuredXp), make(xaOf(1), configuredXp, 'real one')];
    const kept = boundBorderRouters([...other, ...real], configuredXp);
    expect(kept).toHaveLength(MAX_BORDER_ROUTERS);
    expect(kept.slice(0, 2).map(r => r.extendedPanId)).toEqual([configuredXp, configuredXp]);
    expect(kept.find(r => r.extendedAddress === xaOf(1))?.instanceName).toBe('real one');
    expect(boundBorderRouters([...real, ...other].reverse(), configuredXp)).toEqual(kept);
  });

  it('keeps even the worst-case list far below the 1 MiB ceiling that kills the session', () => {
    const worst = Array.from({ length: MAX_BORDER_ROUTERS + 10 }, (_, i) =>
      service({
        xa: i.toString(16).padStart(16, '0'),
        instance: 'i'.repeat(300),
        nn: 'n'.repeat(300),
        vn: 'v'.repeat(300),
        mn: 'm'.repeat(300),
        tv: 't'.repeat(300),
        addresses: Array.from({ length: 30 }, (_, a) => `fd00:0:0:0:0:0:${i.toString(16)}:${a.toString(16)}`),
      }),
    );
    const kept = boundBorderRouters(worst.flatMap(w => parseMeshcopService(w) ?? []));
    expect(Buffer.byteLength(JSON.stringify(kept))).toBeLessThan(64 * 1024);
  });
});
