import { describe, expect, it } from 'vitest';

import { MatterPayloadError } from '../src/protocol/matterPayloadJson.js';
import { parseVendorSchemaLoad } from '../src/protocol/vendorSchemaJson.js';

type Json = Record<string, unknown>;

const field = (over: Json = {}): Json => ({
  id: 0,
  name: 'Effect',
  type: { base: 'uint32' },
  optional: false,
  nullable: false,
  ...over,
});
const command = (over: Json = {}): Json => ({
  id: 0xfff10000,
  name: 'StartEffect',
  direction: 'request',
  fields: [field()],
  ...over,
});
const cluster = (over: Json = {}): Json => ({
  id: 0xfff1fc10,
  name: 'AcmeEffects',
  attributes: [{ id: 0xfff10000, name: 'ActiveEffect', type: { base: 'uint32' }, writable: false, nullable: false }],
  commands: [command()],
  structs: [{ name: 'AcmeSegment', fields: [field({ type: { base: 'list', entry: 'uint32' } })] }],
  ...over,
});
const request = (over: Json = {}): Json => ({ correlationId: 'c1', schemaHash: 'h1', clusters: [cluster()], ...over });

describe('parseVendorSchemaLoad', () => {
  it('reads a well-formed request', () => {
    const parsed = parseVendorSchemaLoad(request());
    expect(parsed.correlationId).toBe('c1');
    expect(parsed.clusters[0]!.commands[0]!.fields[0]!.name).toBe('Effect');
  });

  it('accepts an id above 2^31', () => {
    expect(parseVendorSchemaLoad(request({ clusters: [cluster({ id: 4294048784 })] })).clusters[0]!.id).toBe(4294048784);
  });

  it.each([
    ['response', request({ clusters: [cluster({ commands: [command({ response: null })] })] })],
    ['entry', request({ clusters: [cluster({ commands: [command({ fields: [field({ type: { base: 'uint8', entry: null } })] })] })] })],
  ])('treats a null %s as absent', (key, payload) => {
    const parsed = parseVendorSchemaLoad(payload);
    const c = parsed.clusters[0]!.commands[0]!;
    expect(key in c || key in c.fields[0]!.type).toBe(false);
  });

  it.each([
    ['an unknown key', request({ extra: 1 }), /^request: unknown key "extra"$/],
    [
      'a __proto__ key',
      JSON.parse('{"correlationId":"c","schemaHash":"h","clusters":[],"__proto__":{}}'),
      /^request: unknown key "__proto__"$/,
    ],
    [
      'an unknown key deep in a field',
      request({ clusters: [cluster({ commands: [command({ fields: [field({ typ: 'x' })] })] })] }),
      /^clusters\[0\]\.commands\[0\]\.fields\[0\]: unknown key "typ"$/,
    ],
    ['a missing correlationId', { schemaHash: 'h', clusters: [] }, /^request\.correlationId: expected a non-empty string$/],
    ['missing clusters', { correlationId: 'c', schemaHash: 'h' }, /^request\.clusters: expected an array$/],
    [
      'a missing attribute flag',
      request({ clusters: [cluster({ attributes: [{ id: 1, name: 'A', type: { base: 'uint8' }, nullable: false }] })] }),
      /^clusters\[0\]\.attributes\[0\]\.writable: expected a boolean$/,
    ],
    ['a non-integer id', request({ clusters: [cluster({ id: 1.5 })] }), /^clusters\[0\]\.id: expected a uint32$/],
    ['an id given as a string', request({ clusters: [cluster({ id: '1' })] }), /^clusters\[0\]\.id: expected a uint32$/],
    ['a negative id', request({ clusters: [cluster({ id: -1 })] }), /^clusters\[0\]\.id: expected a uint32$/],
    ['an id past uint32', request({ clusters: [cluster({ id: 2 ** 32 })] }), /^clusters\[0\]\.id: expected a uint32$/],
    [
      'an unknown direction',
      request({ clusters: [cluster({ commands: [command({ direction: 'both' })] })] }),
      /^clusters\[0\]\.commands\[0\]\.direction: expected "request" or "response"$/,
    ],
    ['a request that is not an object', 'hello', /^request: expected an object$/],
    ['an empty correlationId', request({ correlationId: '' }), /^request\.correlationId: expected a non-empty string$/],
    ['an empty schemaHash', request({ schemaHash: '' }), /^request\.schemaHash: expected a non-empty string$/],
    [
      'an empty cluster name',
      request({ clusters: [cluster({ name: '' })] }),
      /^clusters\[0\]\.name: expected a non-empty string$/,
    ],
    [
      'an empty attribute name',
      request({ clusters: [cluster({ attributes: [{ id: 1, name: '', type: { base: 'uint8' }, writable: false, nullable: false }] })] }),
      /^clusters\[0\]\.attributes\[0\]\.name: expected a non-empty string$/,
    ],
    [
      'an empty command name',
      request({ clusters: [cluster({ commands: [command({ name: '' })] })] }),
      /^clusters\[0\]\.commands\[0\]\.name: expected a non-empty string$/,
    ],
    [
      'an empty response name',
      request({ clusters: [cluster({ commands: [command({ response: '' })] })] }),
      /^clusters\[0\]\.commands\[0\]\.response: expected a non-empty string$/,
    ],
    [
      'an empty struct name',
      request({ clusters: [cluster({ structs: [{ name: '', fields: [field()] }] })] }),
      /^clusters\[0\]\.structs\[0\]\.name: expected a non-empty string$/,
    ],
    [
      'an empty field name',
      request({ clusters: [cluster({ commands: [command({ fields: [field({ name: '' })] })] })] }),
      /^clusters\[0\]\.commands\[0\]\.fields\[0\]\.name: expected a non-empty string$/,
    ],
    [
      'an empty base type',
      request({ clusters: [cluster({ commands: [command({ fields: [field({ type: { base: '' } })] })] })] }),
      /^clusters\[0\]\.commands\[0\]\.fields\[0\]\.type\.base: expected a non-empty string$/,
    ],
    [
      'an empty list entry type',
      request({ clusters: [cluster({ commands: [command({ fields: [field({ type: { base: 'list', entry: '' } })] })] })] }),
      /^clusters\[0\]\.commands\[0\]\.fields\[0\]\.type\.entry: expected a non-empty string$/,
    ],
  ])('refuses %s, naming where', (_label, payload, message) => {
    expect(() => parseVendorSchemaLoad(payload)).toThrow(message);
    expect(() => parseVendorSchemaLoad(payload)).toThrow(MatterPayloadError);
  });
});
