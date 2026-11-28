import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

import { attributeElement } from '../src/matter/modelElement.js';
import { toNumberedValue } from '../src/matter/valueShape.js';

interface Fixture {
  clusterId: number;
  attributeId: number;
  raw: string;
  normalised: string;
}

const corpus = JSON.parse(
  readFileSync(fileURLToPath(new URL('./fixtures/readPayloads.json', import.meta.url)), 'utf8'),
) as { fixtures: Fixture[] };

const label = (f: Fixture): string =>
  `cluster 0x${f.clusterId.toString(16)} attribute ${f.attributeId}`;

describe('read-payload corpus', () => {
  it('carries the breadth it was collected for', () => {
    expect(corpus.fixtures.length).toBeGreaterThan(120);
    expect(new Set(corpus.fixtures.map(f => f.clusterId)).size).toBeGreaterThanOrEqual(9);
  });

  it.each(corpus.fixtures.map(f => [label(f), f] as const))(
    'normalises %s to the shape the plugin parses',
    (_name, fixture) => {
      const element = attributeElement(fixture.clusterId, fixture.attributeId);
      const actual = toNumberedValue(element, JSON.parse(fixture.raw));

      expect(actual).toEqual(JSON.parse(fixture.normalised));
    },
  );

  it('still contains the transforms this leg exists to pin', () => {
    const transformed = corpus.fixtures.filter(f => f.raw !== f.normalised);
    expect(transformed.length).toBeGreaterThanOrEqual(16);

    expect(transformed.some(f => /^\{"[a-zA-Z]/.test(f.raw) && /^\d+$/.test(f.normalised))).toBe(true);
    expect(transformed.some(f => f.raw.includes('"deviceType"') && f.normalised.includes('"0"'))).toBe(true);
    expect(corpus.fixtures.some(f => f.raw === 'null' && f.normalised === 'null')).toBe(true);
  });
});
