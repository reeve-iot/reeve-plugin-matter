import { describe, expect, it } from 'vitest';

import {
  MatterPayloadError,
  UINT16_MAX,
  UINT32_MAX,
  parsePayload,
  quoteUnsafeIntegers,
  readBigInt,
  readOptionalBoolean,
  readOptionalUint,
  readOptionalUintArray,
  readString,
  readUint,
} from '../src/protocol/matterPayloadJson.js';

const LARGE_NODE_ID = '1311768467294899326';
const SMALL_NODE_ID = '281474976710657';

describe('matterPayloadJson', () => {
  it('preserves a node id that JSON.parse alone would corrupt', () => {
    const wire = `{"nodeId":${LARGE_NODE_ID},"endpointId":1}`;

    expect(String((JSON.parse(wire) as { nodeId: number }).nodeId)).not.toBe(LARGE_NODE_ID);

    expect(readBigInt(parsePayload(wire), 'nodeId')).toBe(BigInt(LARGE_NODE_ID));
  });

  it('preserves a node id that already fits in a double', () => {
    const payload = parsePayload(`{"nodeId":${SMALL_NODE_ID}}`);
    expect(readBigInt(payload, 'nodeId')).toBe(BigInt(SMALL_NODE_ID));
  });

  it('leaves digits inside strings alone', () => {
    const payload = parsePayload(`{"name":"sensor 1311768467294899326","nodeId":${LARGE_NODE_ID}}`);
    expect(payload['name']).toBe('sensor 1311768467294899326');
    expect(readBigInt(payload, 'nodeId')).toBe(BigInt(LARGE_NODE_ID));
  });

  it('leaves an escaped quote inside a string from ending the string early', () => {
    const payload = parsePayload(`{"label":"say \\"99999999999999999999\\" twice","endpointId":1}`);
    expect(payload['label']).toBe('say "99999999999999999999" twice');
    expect(readUint(payload, 'endpointId', UINT16_MAX)).toBe(1);
  });

  it('does not touch integers inside the safe range', () => {
    expect(quoteUnsafeIntegers('{"a":1,"b":-42,"c":9007199254740991}')).toBe(
      '{"a":1,"b":-42,"c":9007199254740991}',
    );
  });

  it('quotes a negative integer past the safe range', () => {
    expect(quoteUnsafeIntegers('{"a":-9007199254740993}')).toBe('{"a":"-9007199254740993"}');
  });

  it('leaves fractional and exponent literals as numbers', () => {
    expect(quoteUnsafeIntegers('{"a":1.5,"b":1e21,"c":-2.5e-3}')).toBe('{"a":1.5,"b":1e21,"c":-2.5e-3}');
  });

  it('rejects a payload that is absent, empty, non-JSON, or not an object', () => {
    expect(() => parsePayload(undefined)).toThrow(MatterPayloadError);
    expect(() => parsePayload('   ')).toThrow(MatterPayloadError);
    expect(() => parsePayload('{oops')).toThrow(MatterPayloadError);
    expect(() => parsePayload('[1,2]')).toThrow(MatterPayloadError);
    expect(() => parsePayload('null')).toThrow(MatterPayloadError);
  });

  it('never echoes the payload in a parse error', () => {
    const secret = '{"passcode":20202021,"dataset":"0e08...", oops}';
    try {
      parsePayload(secret);
      expect.unreachable('should have thrown');
    } catch (error) {
      expect(String((error as Error).message)).not.toContain('20202021');
      expect(String((error as Error).message)).not.toContain('0e08');
    }
  });

  it('reads bounded ids and refuses out-of-range ones', () => {
    const payload = parsePayload('{"endpointId":1,"clusterId":6,"attributeId":0}');
    expect(readUint(payload, 'endpointId', UINT16_MAX)).toBe(1);
    expect(readUint(payload, 'clusterId', UINT32_MAX)).toBe(6);
    expect(readUint(payload, 'attributeId', UINT32_MAX)).toBe(0);

    expect(() => readUint(parsePayload('{"endpointId":65536}'), 'endpointId', UINT16_MAX)).toThrow(
      MatterPayloadError,
    );
    expect(() => readUint(parsePayload('{"endpointId":-1}'), 'endpointId', UINT16_MAX)).toThrow(
      MatterPayloadError,
    );
    expect(() => readUint(parsePayload('{"endpointId":1.5}'), 'endpointId', UINT16_MAX)).toThrow(
      MatterPayloadError,
    );
    expect(() => readUint(parsePayload('{}'), 'endpointId', UINT16_MAX)).toThrow(MatterPayloadError);
  });

  it('collapses null, absent and empty attribute lists to the wildcard', () => {
    expect(readOptionalUintArray(parsePayload('{}'), 'attributeIds', UINT32_MAX)).toBeUndefined();
    expect(
      readOptionalUintArray(parsePayload('{"attributeIds":null}'), 'attributeIds', UINT32_MAX),
    ).toBeUndefined();
    expect(
      readOptionalUintArray(parsePayload('{"attributeIds":[]}'), 'attributeIds', UINT32_MAX),
    ).toBeUndefined();
    expect(
      readOptionalUintArray(parsePayload('{"attributeIds":[0,16]}'), 'attributeIds', UINT32_MAX),
    ).toEqual([0, 16]);
    expect(() =>
      readOptionalUintArray(parsePayload('{"attributeIds":[0,-3]}'), 'attributeIds', UINT32_MAX),
    ).toThrow(MatterPayloadError);
    expect(() =>
      readOptionalUintArray(parsePayload('{"attributeIds":5}'), 'attributeIds', UINT32_MAX),
    ).toThrow(MatterPayloadError);
  });

  it('applies the contract defaults for optional subscribe fields', () => {
    const empty = parsePayload('{}');
    expect(readOptionalUint(empty, 'minIntervalFloorSeconds', UINT16_MAX, 1)).toBe(1);
    expect(readOptionalUint(empty, 'maxIntervalCeilingSeconds', UINT16_MAX, 300)).toBe(300);
    expect(readOptionalBoolean(empty, 'includeEvents', true)).toBe(true);

    const explicit = parsePayload('{"minIntervalFloorSeconds":5,"includeEvents":false}');
    expect(readOptionalUint(explicit, 'minIntervalFloorSeconds', UINT16_MAX, 1)).toBe(5);
    expect(readOptionalBoolean(explicit, 'includeEvents', true)).toBe(false);
    expect(() => readOptionalBoolean(parsePayload('{"includeEvents":"yes"}'), 'includeEvents', true)).toThrow(
      MatterPayloadError,
    );
  });

  it('reads required strings', () => {
    expect(readString(parsePayload('{"valueJson":"{\\"0\\":true}"}'), 'valueJson')).toBe('{"0":true}');
    expect(() => readString(parsePayload('{}'), 'valueJson')).toThrow(MatterPayloadError);
    expect(() => readString(parsePayload('{"valueJson":5}'), 'valueJson')).toThrow(MatterPayloadError);
  });

  it('round-trips a realistic cluster.read payload end to end', () => {
    const wire = `{"correlationId":"00000003-0000-4000-8000-000000000001","nodeId":${LARGE_NODE_ID},"endpointId":1,"clusterId":6,"attributeIds":[0]}`;
    const payload = parsePayload(wire);
    expect(readString(payload, 'correlationId')).toBe('00000003-0000-4000-8000-000000000001');
    expect(readBigInt(payload, 'nodeId')).toBe(BigInt(LARGE_NODE_ID));
    expect(readUint(payload, 'endpointId', UINT16_MAX)).toBe(1);
    expect(readUint(payload, 'clusterId', UINT32_MAX)).toBe(6);
    expect(readOptionalUintArray(payload, 'attributeIds', UINT32_MAX)).toEqual([0]);
  });
});
