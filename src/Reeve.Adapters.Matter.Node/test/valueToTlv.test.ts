import { describe, expect, it } from 'vitest';

import {
  MatterUnmodelledElementError,
  MatterValueShapeError,
  encodeNormalizedValue,
  schemaForAttribute,
  schemaForCommand,
  toNamedValue,
} from '../src/matter/valueToTlv.js';

const ON_OFF = 0x06;
const LEVEL_CONTROL = 0x08;
const ACCESS_CONTROL = 0x1f;
const BASIC_INFORMATION = 0x28;

const hex = (bytes: Uint8Array): string => Buffer.from(bytes).toString('hex');

describe('valueToTlv: normalized JSON → TLV', () => {
  it('encodes a scalar bool to the byte the specification prescribes', () => {
    const { element, schema } = schemaForAttribute(ON_OFF, 0x0000);
    expect(hex(encodeNormalizedValue(element, schema, true))).toBe('09');
    expect(hex(encodeNormalizedValue(element, schema, false))).toBe('08');
  });

  it('maps decimal field ids onto the model’s named fields for a command', () => {
    const { element, schema } = schemaForCommand(LEVEL_CONTROL, 0x00);

    const named = toNamedValue(element, { '0': 40, '1': 100, '2': 0, '3': 0 }) as Record<string, unknown>;
    expect(Object.keys(named).sort()).toEqual(
      ['level', 'optionsMask', 'optionsOverride', 'transitionTime'].sort(),
    );
    expect(named['level']).toBe(40);
    expect(named['transitionTime']).toBe(100);

    expect(hex(encodeNormalizedValue(element, schema, { '0': 40, '1': 100, '2': 0, '3': 0 }))).toBe(
      '1524002824016424020024030018',
    );
  });

  describe('bitmaps, where a number is not a number', () => {
    it('does not encode a set bit as zero, and the bytes say which bit', () => {
      const { element, schema } = schemaForCommand(LEVEL_CONTROL, 0x00);

      const encoded = hex(encodeNormalizedValue(element, schema, { '0': 40, '1': 100, '2': 1, '3': 1 }));
      expect(encoded).toBe('1524002824016424020124030118');
      expect(encoded).not.toBe(hex(encodeNormalizedValue(element, schema, { '0': 40, '1': 100, '2': 0, '3': 0 })));
    });

    it('encodes a multi-bit attribute bitmap, rather than silently writing a different setting', () => {
      const { element, schema } = schemaForAttribute(0x0102, 0x0017);
      expect(hex(encodeNormalizedValue(element, schema, 3))).toBe('0403');
      expect(hex(encodeNormalizedValue(element, schema, 0))).toBe('0400');
    });

    it('accepts the quoted form, because a large integer arrives as a digit string', () => {
      const { element, schema } = schemaForAttribute(0x0102, 0x0017);
      expect(hex(encodeNormalizedValue(element, schema, '3'))).toBe('0403');
    });

    it('REFUSES a bit the model does not define instead of dropping it', () => {
      const { element, schema } = schemaForAttribute(0x0102, 0x0017);
      expect(() => encodeNormalizedValue(element, schema, 0x80)).toThrow(/not in the Matter data model/i);
    });

    it('lets a named-flag object through, which is the shape a read-back value has', () => {
      const { element, schema } = schemaForAttribute(0x0102, 0x0017);
      expect(hex(encodeNormalizedValue(element, schema, { motorDirectionReversed: true }))).toBe('0401');
    });
  });

  it('resolves fields of a REFERENCED struct type, which walking children would miss', () => {
    const { element, schema } = schemaForAttribute(ACCESS_CONTROL, 0x0000);

    const entry = { '1': 5, '2': 2, '3': [112233], '4': null, '254': 1 };
    const named = toNamedValue(element, [entry]) as Record<string, unknown>[];
    expect(Object.keys(named[0]!).sort()).toEqual([
      'authMode',
      'fabricIndex',
      'privilege',
      'subjects',
      'targets',
    ]);
    expect(named[0]!['privilege']).toBe(5);
    expect(named[0]!['authMode']).toBe(2);
    expect(named[0]!['fabricIndex']).toBe(1);

    const decoded = schema.decode(encodeNormalizedValue(element, schema, [entry])) as Record<
      string,
      unknown
    >[];
    expect(decoded).toHaveLength(1);
    expect(decoded[0]!['privilege']).toBe(5);
    expect(decoded[0]!['authMode']).toBe(2);
    expect(decoded[0]!['fabricIndex']).toBe(1);
    expect((decoded[0]!['subjects'] as bigint[]).map(String)).toEqual(['112233']);
  });

  it('carries a 64-bit subject through without going near a double', () => {
    const { element, schema } = schemaForAttribute(ACCESS_CONTROL, 0x0000);
    const subject = 1311768467294899326n;
    const decoded = schema.decode(
      encodeNormalizedValue(element, schema, [{ '1': 5, '2': 2, '3': [subject], '4': null, '254': 1 }]),
    ) as Record<string, unknown>[];
    expect((decoded[0]!['subjects'] as bigint[])[0]).toBe(subject);
  });

  describe('hand-derived bytes for the shapes a round-trip cannot vouch for', () => {
    const aclEntry = (subject: bigint | number | string) => [
      { '1': 5, '2': 2, '3': [subject], '4': null, '254': 1 },
    ];

    it('encodes an ACL list-of-struct to the bytes the specification prescribes', () => {
      const { element, schema } = schemaForAttribute(ACCESS_CONTROL, 0x0000);

      expect(hex(encodeNormalizedValue(element, schema, aclEntry(112233)))).toBe(
        '161524010524020236030669b6010018340424fe011818',
      );
    });

    it('encodes a subject past 2^53 as eight octets that a rounded double could not produce', () => {
      const { element, schema } = schemaForAttribute(ACCESS_CONTROL, 0x0000);
      const subject = 1311768467294899326n;

      const encoded = hex(encodeNormalizedValue(element, schema, aclEntry(subject)));
      expect(encoded).toBe('16152401052402023603077eccab907856341218340424fe011818');

      expect(encoded).toContain('7eccab9078563412');
      expect(encoded).not.toContain('00ccab9078563412');
    });

    it('produces the same eight octets when the subject arrives QUOTED, which is how the wire carries it', () => {
      const { element, schema } = schemaForAttribute(ACCESS_CONTROL, 0x0000);

      expect(hex(encodeNormalizedValue(element, schema, aclEntry('1311768467294899326')))).toBe(
        '16152401052402023603077eccab907856341218340424fe011818',
      );
    });
  });

  it('decodes an octet string from lowercase hex', () => {
    const bytes = toNamedValue({ name: 'x', children: [], effectiveMetatype: 'bytes' }, 'deadbeef');
    expect(bytes).toBeInstanceOf(Uint8Array);
    expect([...(bytes as Uint8Array)]).toEqual([0xde, 0xad, 0xbe, 0xef]);

    expect([...(toNamedValue({ name: 'x', children: [], effectiveMetatype: 'bytes' }, 'DEADBEEF') as Uint8Array)]).toEqual(
      [0xde, 0xad, 0xbe, 0xef],
    );

    const octet = { name: 'x', children: [], effectiveMetatype: 'bytes' };
    expect(() => toNamedValue(octet, 'xyz')).toThrow(MatterValueShapeError);
    expect(() => toNamedValue(octet, 'abc')).toThrow(MatterValueShapeError);
    expect(() => toNamedValue(octet, 42)).toThrow(MatterValueShapeError);
  });

  it('treats null as a value and not as an absence', () => {
    const { element } = schemaForCommand(LEVEL_CONTROL, 0x00);
    expect(toNamedValue(element, null)).toBeNull();
    const named = toNamedValue(element, { '1': null }) as Record<string, unknown>;
    expect('transitionTime' in named).toBe(true);
    expect(named['transitionTime']).toBeNull();
  });

  it('refuses the READ shape on the write path instead of half-accepting it', () => {
    const { element } = schemaForCommand(LEVEL_CONTROL, 0x00);
    expect(() => toNamedValue(element, { level: 40 })).toThrow(MatterValueShapeError);
    expect(() => toNamedValue(element, { level: 40 })).toThrow(/decimal field ids/i);
  });

  it('refuses a field id the model does not define, rather than dropping it', () => {
    const { element } = schemaForCommand(LEVEL_CONTROL, 0x00);
    expect(() => toNamedValue(element, { '99': 1 })).toThrow(MatterValueShapeError);
    expect(() => toNamedValue(element, { '99': 1 })).toThrow(/has no field 99/);
  });

  it('refuses a cluster or element the model does not carry', () => {
    expect(() => schemaForAttribute(0x1234_5678, 0)).toThrow(MatterUnmodelledElementError);
    expect(() => schemaForAttribute(ON_OFF, 0x9999)).toThrow(MatterUnmodelledElementError);
    expect(() => schemaForCommand(ON_OFF, 0x9999)).toThrow(MatterUnmodelledElementError);
  });

  it('never puts a VALUE in an error message', () => {
    const { element } = schemaForAttribute(ACCESS_CONTROL, 0x0000);
    try {
      toNamedValue(element, [{ '1': 5, '99': '0e080000000000010000secretdataset' }]);
      expect.unreachable('should have thrown');
    } catch (error) {
      expect((error as Error).message).not.toContain('secretdataset');
      expect((error as Error).message).toMatch(/\[0\]/);
    }
  });

  it('rejects an array against an element the model does not describe as a list', () => {
    const { element } = schemaForAttribute(ON_OFF, 0x0000);
    expect(() => toNamedValue(element, [true])).toThrow(MatterValueShapeError);
  });

  it('passes a plain string attribute through unchanged', () => {
    const { element, schema } = schemaForAttribute(BASIC_INFORMATION, 0x12);
    expect(element.effectiveMetatype).toBe('string');
    expect(schema.decode(encodeNormalizedValue(element, schema, 'AABBCCDDEEFF0011'))).toBe(
      'AABBCCDDEEFF0011',
    );
  });
});

describe('error identity, which is what the handlers classify on', () => {
  it('names the unmodelled-bit error so a write reports invalid_value, not a device refusal', () => {
    const { element, schema } = schemaForAttribute(0x0102, 0x0017);
    let thrown: Error | undefined;
    try {
      encodeNormalizedValue(element, schema, 0x80);
    } catch (error) {
      thrown = error as Error;
    }
    expect(thrown?.name).toBe('MatterUnmodelledBitsError');
  });
});

describe('epoch values, which the adapter delivers as Unix time', () => {
  const THERMOSTAT = 0x0201;
  const SETPOINT_HOLD_EXPIRY_TIMESTAMP = 0x0052;
  const TIME_SYNCHRONIZATION = 0x38;
  const UTC_TIME = 0x0000;
  const UNIX_AT_MATTER_EPOCH = 946684800;

  it('reads epoch-s wire value 0 as the Matter epoch in Unix seconds', () => {
    const { schema } = schemaForAttribute(THERMOSTAT, SETPOINT_HOLD_EXPIRY_TIMESTAMP);
    const wireZero = Uint8Array.of(0x04, 0x00);
    expect(schema.decode(wireZero)).toBe(UNIX_AT_MATTER_EPOCH);
  });

  it('reads epoch-us wire value 0 as the Matter epoch in Unix microseconds', () => {
    const { schema } = schemaForAttribute(TIME_SYNCHRONIZATION, UTC_TIME);
    const wireZero = Uint8Array.of(0x07, 0, 0, 0, 0, 0, 0, 0, 0);
    expect(Number(schema.decode(wireZero))).toBe(UNIX_AT_MATTER_EPOCH * 1_000_000);
  });
});
