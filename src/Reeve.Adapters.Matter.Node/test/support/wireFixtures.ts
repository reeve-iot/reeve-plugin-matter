import { readFileSync } from 'node:fs';
import { expect, it } from 'vitest';

import { encodeMatterValue, type MatterValue } from '../../src/protocol/matterValueJson.js';

type Reviver = (key: string, value: unknown, context?: { source?: string }) => unknown;

export function fromJson(text: string): unknown {
  const reviver: Reviver = (_key, value, context) =>
    typeof value === 'number' && Number.isInteger(value) && !Number.isSafeInteger(value) && context?.source !== undefined
      ? BigInt(context.source)
      : value;
  return JSON.parse(text, reviver as Parameters<typeof JSON.parse>[1]);
}

export function wireFixture(file: string): Record<string, unknown> {
  return fromJson(readFileSync(new URL(`../../../../tests/fixtures/wire/${file}.json`, import.meta.url), 'utf8')) as Record<string, unknown>;
}

export function onTheWire(payload: unknown): unknown {
  return fromJson(encodeMatterValue(payload as MatterValue));
}

export function pinCases(
  file: string,
  produced: Readonly<Record<string, () => unknown>>,
  encode: (value: unknown) => unknown = onTheWire,
): void {
  const fixture = wireFixture(file);
  it(`${file} has a case for exactly what is produced`, () => {
    expect(Object.keys(fixture).sort()).toEqual(Object.keys(produced).sort());
  });
  for (const [name, produce] of Object.entries(produced)) {
    it(`serializes ${name} to its ${file} case`, async () => {
      expect(encode(await produce())).toEqual(fixture[name]);
    });
  }
}

export function expectRequestKeysRead(cases: readonly unknown[], read: readonly string[]): void {
  const sent = new Set(cases.flatMap(fixture => Object.keys(fixture as object)));
  expect([...sent].sort()).toEqual([...read].sort());
}
