import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { Matter } from '@matter/model';
import { describe, expect, it } from 'vitest';

const mapperSource = readFileSync(
  fileURLToPath(new URL('../../Reeve.Plugins.Matter/MatterClusterMapper.cs', import.meta.url)),
  'utf8',
);

function mappedClusterIds(): Set<number> {
  const ids = new Map<string, number>();
  for (const m of mapperSource.matchAll(/const uint (Cluster\w+)\s*=\s*0x([0-9A-Fa-f]+);/g)) {
    ids.set(m[1]!, Number.parseInt(m[2]!, 16));
  }
  const body = /bool IsMappedCluster\(uint clusterId\) => clusterId switch\s*\{([\s\S]*?)\};/.exec(mapperSource);
  expect(body, 'IsMappedCluster not found in MatterClusterMapper.cs').toBeTruthy();
  const mapped = new Set<number>();
  for (const m of body![1]!.matchAll(/(Cluster\w+)\s*=>\s*true/g)) {
    const id = ids.get(m[1]!);
    expect(id, `${m[1]} has no constant`).toBeDefined();
    mapped.add(id!);
  }
  return mapped;
}

describe('measurement cluster coverage', () => {
  it('maps every measurement cluster in the matter.js model', () => {
    const mapped = mappedClusterIds();
    const measurement = [...Matter.clusters].filter(c => c.id !== undefined && c.name.endsWith('Measurement'));
    expect(measurement.length).toBeGreaterThanOrEqual(18);

    const unmapped = measurement
      .filter(c => !mapped.has(c.id!))
      .map(c => `${c.name} 0x${c.id!.toString(16).padStart(4, '0')}`);
    expect(unmapped).toEqual([]);
  });
});
