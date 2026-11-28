import { describe, expect, it } from 'vitest';

import { summariseFabrics } from '../src/matter/controllerNode.js';
import { buildHealth, describeReadiness } from '../src/session/health.js';

describe('the fabric readout in health metadata', () => {
  const base = {
    instanceId: 'matter-1',
    version: '1.0.0',
    status: 'Online' as const,
    implementedKinds: ['a', 'b'],
  };

  it('omits the fabric fields entirely when there is no fabric yet', () => {
    const metadata = buildHealth(base).metadata!;
    expect(metadata.fabricGlobalId).toBeUndefined();
    expect(metadata.peers).toBeUndefined();
    expect(metadata.fabrics).toBeUndefined();
    expect(metadata.stack).toBe('matter.js');
  });

  it('carries the fabric identity and both counts once there is one', () => {
    const metadata = buildHealth({
      ...base,
      fabric: { globalId: 'a1b2c3d4e5f60718', fabrics: 1, peers: 7 },
    }).metadata!;
    expect(metadata.fabricGlobalId).toBe('a1b2c3d4e5f60718');
    expect(metadata.fabricNodeId).toBeUndefined();
    expect(metadata.fabrics).toBe('1');
    expect(metadata.peers).toBe('7');
  });

  it('never carries anything that authenticates to the fabric', () => {
    const serialised = JSON.stringify(
      buildHealth({
        ...base,
        fabric: { globalId: 'a1b2c3d4e5f60718', fabrics: 1, peers: 7 },
      }).metadata,
    );
    for (const forbidden of ['identityProtectionKey', 'operationalCert', 'rootCert', 'privateKey']) {
      expect(serialised).not.toContain(forbidden);
    }
  });
});

describe('summariseFabrics', () => {
  const fabric = (globalId: string, operationalNodeId: bigint) => ({
    rootNodeId: 112233n,
    rootVendorId: 0xfff1,
    fabricId: 1n,
    label: 'Reeve',
    globalId,
    operationalNodeId,
  });

  it('is undefined with no fabric, rather than a summary full of zeroes', () => {
    expect(summariseFabrics([])).toBeUndefined();
  });

  it('reports the first fabric with the TRUE count, so a second one is visible', () => {
    const summary = summariseFabrics([fabric('aaaa', 1n), fabric('bbbb', 2n)]);
    expect(summary).toEqual({ globalId: 'aaaa', fabrics: 2 });
  });
});

describe('describeReadiness: the Degraded ranking', () => {
  const base = {
    storageFatal: undefined,
    storageBootstrapped: true,
    storageLastError: undefined,
    implementedKinds: ['a', 'b'],
    allKinds: ['a', 'b'],
  };

  it('reports nothing to complain about when storage is up and every op is served', () => {
    expect(describeReadiness(base)).toBeUndefined();
  });

  it('ranks an unwritable store above everything else', () => {
    const reason = describeReadiness({
      ...base,
      storageFatal: 'generation conflict',
      storageBootstrapped: false,
      implementedKinds: [],
    });
    expect(reason).toMatch(/no longer writable/i);
    expect(reason).toContain('generation conflict');
  });

  it('ranks not-hydrated above partial capability, and carries the reason when there is one', () => {
    expect(describeReadiness({ ...base, storageBootstrapped: false, implementedKinds: [] })).toMatch(
      /has not been hydrated/i,
    );
    expect(
      describeReadiness({
        ...base,
        storageBootstrapped: false,
        storageLastError: 'storage_unavailable',
      }),
    ).toContain('storage_unavailable');
  });

  it('names the missing ops rather than counting them', () => {
    const reason = describeReadiness({ ...base, implementedKinds: ['a'] });
    expect(reason).toMatch(/partially implemented \(1\/2\)/);
    expect(reason).toContain('b');
  });
});
