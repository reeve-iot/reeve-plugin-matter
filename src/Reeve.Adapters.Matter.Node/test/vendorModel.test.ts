import {
  AttributeId,
  ClusterId,
  TlvArray,
  TlvField,
  TlvObject,
  TlvOptionalField,
  TlvUInt16,
  TlvUInt32,
  TlvUInt8,
  ValidationOutOfBoundsError,
} from '@matter/types';
import { MatterModel } from '@matter/model';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { MatterUnmodelledElementError, attributeElement, encoding } from '../src/matter/modelElement.js';
import { toNumberedValue } from '../src/matter/valueShape.js';
import { schemaForCommand, toNamedFields } from '../src/matter/valueToTlv.js';
import {
  VENDOR_BASE_TYPES,
  VENDOR_RESERVED_TYPE_NAMES,
  loadVendorClusters,
  loadedVendorSchemaHash,
  unloadVendorClusters,
  type VendorClusterStatus,
  type VendorSchemaCluster,
} from '../src/matter/vendorModel.js';

const ACME_EFFECTS = 0xfff1fc10;
const START_EFFECT = 0xfff10000;
const SET_SPEED = 0xfff10001;
const SET_SEGMENTS = 0xfff10002;
const ACTIVE_EFFECT = 0xfff10000;

const acme: VendorSchemaCluster = {
  id: ACME_EFFECTS,
  name: 'AcmeEffects',
  attributes: [{ id: ACTIVE_EFFECT, name: 'ActiveEffect', type: { base: 'uint32' }, writable: false, nullable: false }],
  commands: [
    {
      id: START_EFFECT,
      name: 'StartEffect',
      direction: 'request',
      fields: [
        { id: 0, name: 'Effect', type: { base: 'uint32' }, optional: false, nullable: false },
        { id: 1, name: 'Transition', type: { base: 'uint16' }, optional: true, nullable: false },
      ],
    },
    {
      id: SET_SPEED,
      name: 'SetSpeed',
      direction: 'request',
      fields: [{ id: 0, name: 'Speed', type: { base: 'uint8' }, optional: false, nullable: false }],
    },
  ],
  structs: [],
};

afterEach(() => {
  vi.restoreAllMocks();
  unloadVendorClusters();
});

function encodeInvoke(clusterId: number, commandId: number, fields: unknown): Uint8Array {
  const { element, schema } = schemaForCommand(clusterId, commandId);
  return schema.encode(toNamedFields(element, schema, fields));
}

describe('vendor clusters in the encoding model', () => {
  it('is unmodelled until a schema is loaded', () => {
    expect(() => schemaForCommand(ACME_EFFECTS, SET_SPEED)).toThrow(MatterUnmodelledElementError);
  });

  it('encodes exactly what the hand-built TLV of the live probe encodes', () => {
    loadVendorClusters('h1', [acme]);

    const start = TlvObject({ effect: TlvField(0, TlvUInt32), transition: TlvOptionalField(1, TlvUInt16) });
    expect(encodeInvoke(ACME_EFFECTS, START_EFFECT, { '0': 4 })).toEqual(start.encode({ effect: 4 }));
    const speed = TlvObject({ speed: TlvField(0, TlvUInt8) });
    expect(encodeInvoke(ACME_EFFECTS, SET_SPEED, { '0': 200 })).toEqual(speed.encode({ speed: 200 }));
  });

  it('carries a list of structs', () => {
    const withStruct: VendorSchemaCluster = {
      ...acme,
      structs: [
        {
          name: 'AcmeSegment',
          fields: [
            { id: 0, name: 'Mode', type: { base: 'uint8' }, optional: false, nullable: false },
            { id: 1, name: 'Colors', type: { base: 'list', entry: 'uint32' }, optional: true, nullable: false },
          ],
        },
      ],
      commands: [
        ...acme.commands,
        {
          id: SET_SEGMENTS,
          name: 'SetSegments',
          direction: 'request',
          fields: [{ id: 0, name: 'Segments', type: { base: 'list', entry: 'AcmeSegment' }, optional: false, nullable: false }],
        },
      ],
    };
    expect(loadVendorClusters('h4', [withStruct]).statuses).toEqual([{ id: ACME_EFFECTS, status: 'loaded' }]);

    const segment = TlvObject({ mode: TlvField(0, TlvUInt8), colors: TlvOptionalField(1, TlvArray(TlvUInt32)) });
    const expected = TlvObject({ segments: TlvField(0, TlvArray(segment)) }).encode({
      segments: [{ mode: 2, colors: [0xff3300] }],
    });
    expect(encodeInvoke(ACME_EFFECTS, SET_SEGMENTS, { '0': [{ '0': 2, '1': [0xff3300] }] })).toEqual(expected);
  });

  it('drops a broken cluster alone', () => {
    const broken: VendorSchemaCluster = {
      ...acme,
      id: 0xfff1fc11,
      name: 'Broken',
      commands: [
        {
          id: 0xfff10000,
          name: 'Go',
          direction: 'request',
          fields: [{ id: 0, name: 'What', type: { base: 'NoSuchStruct' }, optional: false, nullable: false }],
        },
      ],
    };

    const { statuses } = loadVendorClusters('h2', [acme, broken]);

    expect(statuses[0]).toEqual({ id: ACME_EFFECTS, status: 'loaded' });
    expect(statuses[1]).toMatchObject({ id: 0xfff1fc11, status: 'error' });
    expect(() => schemaForCommand(ACME_EFFECTS, SET_SPEED)).not.toThrow();
    expect(() => schemaForCommand(0xfff1fc11, 0xfff10000)).toThrow(MatterUnmodelledElementError);
  });

  it('replaces the whole schema on every load', () => {
    loadVendorClusters('h1', [acme]);
    loadVendorClusters('h3', []);
    expect(() => schemaForCommand(ACME_EFFECTS, SET_SPEED)).toThrow(MatterUnmodelledElementError);
  });

  it('leaves attribute element lookup on the standard model', () => {
    loadVendorClusters('h1', [acme]);
    expect(attributeElement(ACME_EFFECTS, ACTIVE_EFFECT)).toBeUndefined();
  });

  it('keeps standard clusters encodable', () => {
    loadVendorClusters('h1', [acme]);
    expect(() => schemaForCommand(0x06, 0x01)).not.toThrow();
  });

  it('reshapes a response against the scope its request was resolved on, after a newer load', () => {
    loadVendorClusters('h5', [
      {
        ...acme,
        structs: [{ name: 'AcmeResult', fields: [{ id: 0, name: 'Code', type: { base: 'uint8' }, optional: false, nullable: false }] }],
        commands: [
          { id: START_EFFECT, name: 'StartEffect', direction: 'request', response: 'StartEffectResponse', fields: [] },
          {
            id: START_EFFECT,
            name: 'StartEffectResponse',
            direction: 'response',
            fields: [{ id: 0, name: 'Result', type: { base: 'AcmeResult' }, optional: false, nullable: false }],
          },
        ],
      },
    ]);
    const resolvedOn = encoding().scope;
    const { responseElement, scope } = schemaForCommand(ACME_EFFECTS, START_EFFECT);
    expect(scope).toBe(resolvedOn);

    loadVendorClusters('h6', []);
    const newer = vi.spyOn(encoding().scope, 'membersOf');

    expect(toNumberedValue(responseElement, { result: { code: 7 } }, scope)).toEqual({ '0': { '0': 7 } });
    expect(newer).not.toHaveBeenCalled();
  });

  it('refuses every cluster and keeps the previous model when the combined model cannot be built', () => {
    loadVendorClusters('h1', [acme]);
    const previous = encoding().model;
    const original = MatterModel.prototype.withClusters;
    const withClusters = vi
      .spyOn(MatterModel.prototype, 'withClusters')
      .mockImplementation(function (this: MatterModel, ...clusters) {
        if (clusters.length > 1) {
          throw new Error('combine refused');
        }
        return original.apply(this, clusters);
      });
    const two = [acme, { ...acme, id: 0xfff1fc11, name: 'AcmeTwo' }];

    expect(loadVendorClusters('h2', two).statuses).toEqual([
      { id: ACME_EFFECTS, status: 'error', message: expect.stringContaining('combine refused') as unknown },
      { id: 0xfff1fc11, status: 'error', message: expect.stringContaining('combine refused') as unknown },
    ]);
    expect(encoding().model).toBe(previous);
    expect(loadedVendorSchemaHash()).toBe('h1');

    withClusters.mockRestore();
    expect(loadVendorClusters('h2', two).statuses.map(s => s.status)).toEqual(['loaded', 'loaded']);
  });
});

describe('the type names a vendor struct may not take', () => {
  it('holds every seed datatype of the standard model and every vendor base type', () => {
    const seeds = Object.keys(MatterModel.standard.permanentDatatypes);
    expect(seeds.length).toBeGreaterThan(50);
    for (const name of [...seeds, ...VENDOR_BASE_TYPES]) {
      expect(VENDOR_RESERVED_TYPE_NAMES.has(name), name).toBe(true);
    }
  });

  it('covers every numeric, bitmap and enum width', () => {
    const widths = [8, 16, 24, 32, 40, 48, 56, 64];
    const expected = [
      ...widths.flatMap(w => [`uint${w}`, `int${w}`]),
      ...[8, 16, 32, 64].map(w => `map${w}`),
      ...['enum8', 'enum16', 'single', 'double', 'struct', 'list'],
    ];
    for (const name of expected) {
      expect(VENDOR_RESERVED_TYPE_NAMES.has(name), name).toBe(true);
    }
  });

  it.each(['constructor', 'toString', 'valueOf', 'hasOwnProperty', 'isPrototypeOf', 'toLocaleString'])(
    'leaves out %s, which matter.js no longer resolves through Object.prototype',
    name => {
      expect(VENDOR_RESERVED_TYPE_NAMES.has(name), name).toBe(false);
    },
  );

  it.each(['any', 'duration', 'date', 'tod', 'enum32', 'float', 'ViewportStruct'])(
    'leaves out %s, which findType reaches only after the cluster',
    name => {
      expect(VENDOR_RESERVED_TYPE_NAMES.has(name)).toBe(false);
    },
  );
});

describe('what a vendor schema load costs the event loop', () => {
  const many = (count: number, from = 0xfff1fc00): VendorSchemaCluster[] =>
    Array.from({ length: count }, (_, i) => ({ ...acme, id: from + i, name: `Acme${i}` }));

  const clonesFor = (hash: string, clusters: readonly VendorSchemaCluster[]): number => {
    const withClusters = vi.spyOn(MatterModel.prototype, 'withClusters');
    const { statuses } = loadVendorClusters(hash, clusters);
    expect(statuses.every(s => s.status === 'loaded')).toBe(true);
    const calls = withClusters.mock.calls.length;
    withClusters.mockRestore();
    return calls;
  };

  it('clones the standard model a fixed number of times, whatever the schema holds', () => {
    const few = clonesFor('h1', many(4));

    expect(clonesFor('h2', many(64))).toBe(few);
    expect(few).toBeLessThanOrEqual(2);
  });

  it('still refuses one cluster alone when the whole set is checked in one model', () => {
    const broken: VendorSchemaCluster = {
      ...acme,
      id: 0xfff1fc40,
      name: 'Broken',
      commands: [{ id: START_EFFECT, name: 'StartEffect', direction: 'request', response: 'Nope', fields: [] }],
    };

    const { statuses } = loadVendorClusters('h3', [...many(8), broken]);

    expect(statuses.filter(s => s.status === 'error')).toEqual([
      { id: 0xfff1fc40, status: 'error', message: expect.stringContaining('names no response command') as unknown },
    ]);
    expect(() => schemaForCommand(0xfff1fc00, SET_SPEED)).not.toThrow();
    expect(() => schemaForCommand(0xfff1fc40, START_EFFECT)).toThrow(MatterUnmodelledElementError);
  });
});

describe('what a vendor schema may not do', () => {
  const statusOf = (cluster: VendorSchemaCluster): VendorClusterStatus => loadVendorClusters('h', [cluster]).statuses[0]!;

  it.each([
    ['a standard cluster id', 0x0006],
    ['a manufacturer suffix with no vendor prefix', 0xfc10],
    ['a vendor prefix with a standard suffix', 0xfff10006],
    ['a suffix just below the range', 0xfff1fbff],
    ['the reserved 0xFFFF suffix', 0xfff1ffff],
  ])('refuses %s', (_label, id) => {
    expect(statusOf({ ...acme, id })).toEqual({
      id,
      status: 'error',
      message: expect.stringMatching(/not a manufacturer cluster id/),
    });
  });

  it.each([
    ['the first vendor prefix past the cap', 0xfff5fc10],
    ['a vendor prefix at the top of the id space', 0xfffefc10],
  ])('refuses %s', (_label, id) => {
    expect(statusOf({ ...acme, id })).toEqual({
      id,
      status: 'error',
      message: expect.stringMatching(/vendor prefix 0x[0-9a-f]+ is above 0xfff4/),
    });
  });

  it.each([
    ['the last vendor prefix the cap admits', 0xfff4fc10],
    ['the prefix just below it', 0xfff3fc10],
    ['a numeric vendor prefix', 0x1312fc10],
    ['the lowest vendor prefix there is', 0x0001fc10],
  ])('loads %s', (_label, id) => {
    expect(statusOf({ ...acme, id })).toEqual({ id, status: 'loaded' });
  });

  it('matches the prefix matter.js will build a cluster id from', () => {
    expect(() => ClusterId(0xfff4fc10)).not.toThrow();
    expect(() => ClusterId(0xfff5fc10)).toThrow(ValidationOutOfBoundsError);
    expect(() => AttributeId(0xfff50000)).toThrow(ValidationOutOfBoundsError);
  });

  it('accepts both ends of the manufacturer suffix range', () => {
    const { statuses } = loadVendorClusters('h', [
      { ...acme, id: 0xfff1fc00 },
      { ...acme, id: 0xfff1fffe },
    ]);
    expect(statuses.map(s => s.status)).toEqual(['loaded', 'loaded']);
  });

  it('leaves standard OnOff.On encodable after a schema claimed cluster 6', () => {
    loadVendorClusters('h', [acme, { ...acme, id: 0x0006, name: 'NotOnOff' }]);

    const { element, clusterName } = schemaForCommand(0x0006, 0x01);
    expect(clusterName).toBe('OnOff');
    expect(element.name).toBe('On');
    expect(() => encodeInvoke(0x0006, 0x01, {})).not.toThrow();
  });

  it('refuses every occurrence of a cluster id that appears twice in one load', () => {
    const { statuses } = loadVendorClusters('h', [acme, { ...acme, name: 'AcmeAgain' }]);

    expect(statuses).toEqual([
      { id: ACME_EFFECTS, status: 'error', message: expect.stringMatching(/appears more than once/) },
      { id: ACME_EFFECTS, status: 'error', message: expect.stringMatching(/appears more than once/) },
    ]);
    expect(() => schemaForCommand(ACME_EFFECTS, SET_SPEED)).toThrow(MatterUnmodelledElementError);
  });

  it.each(['constructor', 'toString', 'valueOf', 'hasOwnProperty'])('loads a struct named %s', name => {
    const status = statusOf({
      ...acme,
      attributes: [{ id: ACTIVE_EFFECT, name: 'Config', type: { base: name }, writable: false, nullable: false }],
      structs: [{ name, fields: [{ id: 0, name: 'Mode', type: { base: 'uint8' }, optional: false, nullable: false }] }],
    });

    expect(status).toMatchObject({ status: 'loaded' });
  });

  it('refuses a request whose response names no command in the cluster', () => {
    const status = statusOf({
      ...acme,
      commands: [{ id: START_EFFECT, name: 'StartEffect', direction: 'request', response: 'StartEffectRespons', fields: [] }],
    });
    expect(status).toMatchObject({ status: 'error', message: expect.stringMatching(/StartEffectRespons/) });
  });

  it('carries a request whose response names a response command', () => {
    const status = statusOf({
      ...acme,
      commands: [
        { id: START_EFFECT, name: 'StartEffect', direction: 'request', response: 'StartEffectResponse', fields: [] },
        {
          id: START_EFFECT,
          name: 'StartEffectResponse',
          direction: 'response',
          fields: [{ id: 0, name: 'Accepted', type: { base: 'bool' }, optional: false, nullable: false }],
        },
      ],
    });
    expect(status).toEqual({ id: ACME_EFFECTS, status: 'loaded' });
    expect(schemaForCommand(ACME_EFFECTS, START_EFFECT).responseSchema).toBeDefined();
  });

  it('invokes the request, not the response, when the two share an id and the response comes first', () => {
    const status = statusOf({
      ...acme,
      commands: [
        {
          id: SET_SPEED,
          name: 'SetSpeedResponse',
          direction: 'response',
          fields: [{ id: 0, name: 'Ok', type: { base: 'bool' }, optional: false, nullable: false }],
        },
        {
          id: SET_SPEED,
          name: 'SetSpeed',
          direction: 'request',
          response: 'SetSpeedResponse',
          fields: [{ id: 0, name: 'Speed', type: { base: 'uint8' }, optional: false, nullable: false }],
        },
      ],
    });
    expect(status).toEqual({ id: ACME_EFFECTS, status: 'loaded' });
    const { element, responseElement } = schemaForCommand(ACME_EFFECTS, SET_SPEED);
    expect(element.name).toBe('SetSpeed');
    expect(responseElement?.name).toBe('SetSpeedResponse');
    const speed = TlvObject({ speed: TlvField(0, TlvUInt8) });
    expect(encodeInvoke(ACME_EFFECTS, SET_SPEED, { '0': 200 })).toEqual(speed.encode({ speed: 200 }));
  });

  it('refuses a response naming a request command instead of a response one', () => {
    const status = statusOf({
      ...acme,
      commands: [
        { id: START_EFFECT, name: 'StartEffect', direction: 'request', response: 'SetSpeed', fields: [] },
        { id: SET_SPEED, name: 'SetSpeed', direction: 'request', fields: [] },
      ],
    });
    expect(status).toMatchObject({
      status: 'error',
      message: expect.stringMatching(/response "SetSpeed" names no response command/),
    });
  });

  it('refuses a struct that reaches itself, with a message that names the cycle', () => {
    const status = statusOf({
      ...acme,
      structs: [
        { name: 'Outer', fields: [{ id: 0, name: 'Inner', type: { base: 'list', entry: 'Inner' }, optional: true, nullable: false }] },
        { name: 'Inner', fields: [{ id: 0, name: 'Back', type: { base: 'Outer' }, optional: true, nullable: false }] },
      ],
      attributes: [{ id: ACTIVE_EFFECT, name: 'Tree', type: { base: 'Outer' }, writable: false, nullable: false }],
    });
    expect(status.status).toBe('error');
    expect(status.message).toMatch(/Outer › Inner › Outer/);
    expect(status.message).not.toMatch(/call stack/i);
  });

  it('refuses a struct name declared twice in one cluster', () => {
    const status = statusOf({
      ...acme,
      structs: [
        { name: 'Loop', fields: [{ id: 0, name: 'Self', type: { base: 'list', entry: 'Loop' }, optional: true, nullable: false }] },
        { name: 'Loop', fields: [{ id: 0, name: 'Value', type: { base: 'uint8' }, optional: false, nullable: false }] },
      ],
      attributes: [{ id: ACTIVE_EFFECT, name: 'Tree', type: { base: 'Loop' }, writable: false, nullable: false }],
    });
    expect(status).toMatchObject({ status: 'error', message: expect.stringMatching(/struct "Loop" is declared twice/) });
  });

  it('refuses a struct name that shadows a vendor base type', () => {
    const status = statusOf({
      ...acme,
      structs: [{ name: 'list', fields: [{ id: 0, name: 'Value', type: { base: 'uint8' }, optional: false, nullable: false }] }],
    });
    expect(status).toMatchObject({ status: 'error', message: expect.stringMatching(/struct "list"/) });
  });

  it.each(['uint40', 'int24', 'map64', 'temperature', 'struct', 'ThreeLevelAutoEnum'])(
    'refuses a struct named like the matter.js seed type %s',
    name => {
      const status = statusOf({
        ...acme,
        structs: [{ name, fields: [{ id: 0, name: 'Value', type: { base: 'uint8' }, optional: false, nullable: false }] }],
      });
      expect(status).toMatchObject({ status: 'error', message: expect.stringContaining(`struct "${name}"`) });
    },
  );

  it.each(['any', 'duration', 'ViewportStruct'])(
    'encodes a struct named %s as the vendor struct, which matter.js resolves first',
    name => {
      const status = statusOf({
        ...acme,
        structs: [{ name, fields: [{ id: 0, name: 'Value', type: { base: 'uint8' }, optional: false, nullable: false }] }],
        commands: [
          ...acme.commands,
          {
            id: SET_SEGMENTS,
            name: 'SetSegments',
            direction: 'request',
            fields: [{ id: 0, name: 'Segment', type: { base: name }, optional: false, nullable: false }],
          },
        ],
      });
      expect(status).toEqual({ id: ACME_EFFECTS, status: 'loaded' });

      const expected = TlvObject({ segment: TlvField(0, TlvObject({ value: TlvField(0, TlvUInt8) })) });
      expect(encodeInvoke(ACME_EFFECTS, SET_SEGMENTS, { '0': { '0': 7 } })).toEqual(
        expected.encode({ segment: { value: 7 } }),
      );
    },
  );

  it('refuses two attributes with one id', () => {
    const status = statusOf({
      ...acme,
      attributes: [
        { id: ACTIVE_EFFECT, name: 'ActiveEffect', type: { base: 'uint32' }, writable: false, nullable: false },
        { id: ACTIVE_EFFECT, name: 'Shadow', type: { base: 'uint8' }, writable: false, nullable: false },
      ],
    });
    expect(status).toMatchObject({ status: 'error', message: expect.stringMatching(/attribute id 0xfff10000.*twice/) });
  });

  it('refuses two requests with one id', () => {
    const status = statusOf({
      ...acme,
      commands: [...acme.commands, { id: SET_SPEED, name: 'SetSpeedAgain', direction: 'request', fields: [] }],
    });
    expect(status).toMatchObject({ status: 'error', message: expect.stringMatching(/request id 0xfff10001.*twice/) });
  });

  it('refuses two response commands with one id', () => {
    const status = statusOf({
      ...acme,
      commands: [
        ...acme.commands,
        { id: 0x10, name: 'RespA', direction: 'response', fields: [] },
        { id: 0x10, name: 'RespB', direction: 'response', fields: [] },
      ],
    });
    expect(status).toMatchObject({ status: 'error', message: expect.stringMatching(/response id 0x10.*twice/) });
  });
});
