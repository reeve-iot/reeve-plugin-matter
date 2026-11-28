import { describe, expect, it } from 'vitest';

import { ProtoError, ProtoReader, ProtoWriter, WIRE_BYTES, WIRE_VARINT, eachField } from '../src/esphome/protobuf.js';

const toHex = (value: Uint8Array): string => Buffer.from(value).toString('hex');
const hex = (value: string): Uint8Array => Uint8Array.from(Buffer.from(value, 'hex'));

describe('encoding', () => {
  it('writes the specification’s own worked example', () => {
    expect(toHex(new ProtoWriter().varint(1, 150).finish())).toBe('089601');
  });

  it('writes a length-delimited field as tag, length, then bytes', () => {
    expect(toHex(new ProtoWriter().bytes(2, 'testing').finish())).toBe('120774657374696e67');
  });

  it('leaves out a field whose value is the proto3 default', () => {
    expect(toHex(new ProtoWriter().varint(1, 0).varint(2, false).bytes(3, '').finish())).toBe('');
  });

  it('writes a varint that needs more than one byte', () => {
    expect(toHex(new ProtoWriter().varint(1, 300).finish())).toBe('08ac02');
    expect(toHex(new ProtoWriter().varint(1, 0xaabbccddeeffn).finish())).toBe('08ffddf7e6bcd72a');
  });
});

describe('decoding', () => {
  it('reads back what the worked example encodes', () => {
    const reader = new ProtoReader(hex('089601'));
    expect(reader.next()).toEqual({ field: 1, wire: WIRE_VARINT });
    expect(reader.uint32()).toBe(150);
    expect(reader.next()).toBeUndefined();
  });

  it('reads a signed field the two different ways the schema spells them', () => {
    expect(new ProtoReader(hex('c901')).sint32()).toBe(-101);
    expect(new ProtoReader(hex('9bffffffffffffffff01')).int32()).toBe(-101);
  });

  it('accepts a repeated uint64 whichever way the peer encoded it', () => {
    const unpacked: bigint[] = [];
    const reader = new ProtoReader(hex('0801'));
    reader.next();
    reader.packedUint64(WIRE_VARINT, unpacked);
    expect(unpacked).toEqual([1n]);

    const packed: bigint[] = [];
    const packedReader = new ProtoReader(hex('0a020102'));
    packedReader.next();
    packedReader.packedUint64(WIRE_BYTES, packed);
    expect(packed).toEqual([1n, 2n]);
  });

  it('walks past a field it has never heard of', () => {
    const message = new ProtoWriter().varint(1, 7).bytes(9, 'a field from a later release').varint(2, 42).finish();
    let first: number | undefined;
    let second: number | undefined;
    eachField(message, (field, _wire, reader) => {
      if (field === 1) return (first = reader.uint32()) !== undefined;
      if (field === 2) return (second = reader.uint32()) !== undefined;
      return false;
    });

    expect([first, second]).toEqual([7, 42]);
  });

  it('refuses a decoder that claims a field and then does not read it', () => {
    const message = new ProtoWriter().varint(1, 7).finish();
    expect(() => eachField(message, () => true)).toThrow(ProtoError);
  });

  it('refuses a truncated message rather than inventing the rest of it', () => {
    expect(() => new ProtoReader(hex('88')).varint()).toThrow(ProtoError);
    expect(() => new ProtoReader(hex('0a05ff')).bytes()).toThrow(ProtoError);
  });

  it('refuses a wire type it cannot step over', () => {
    expect(() => eachField(hex('0b'), () => false)).toThrow(/cannot be skipped/);
  });
});
