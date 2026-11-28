export const WIRE_VARINT = 0;
export const WIRE_FIXED64 = 1;
export const WIRE_BYTES = 2;
export const WIRE_FIXED32 = 5;

export class ProtoError extends Error {}

export class ProtoWriter {
  readonly #bytes: number[] = [];

  varint(field: number, value: number | bigint | boolean): this {
    const numeric = typeof value === 'boolean' ? (value ? 1n : 0n) : BigInt(value);
    if (numeric === 0n) return this;
    this.#tag(field, WIRE_VARINT);
    this.#varint(numeric);
    return this;
  }

  bytes(field: number, value: Uint8Array | string): this {
    const raw = typeof value === 'string' ? new TextEncoder().encode(value) : value;
    if (raw.length === 0) return this;
    this.#tag(field, WIRE_BYTES);
    this.#varint(BigInt(raw.length));
    for (const byte of raw) this.#bytes.push(byte);
    return this;
  }

  finish(): Uint8Array {
    return Uint8Array.from(this.#bytes);
  }

  #tag(field: number, wire: number): void {
    this.#varint(BigInt((field << 3) | wire));
  }

  #varint(value: bigint): void {
    let rest = value;
    while (rest > 0x7fn) {
      this.#bytes.push(Number(rest & 0x7fn) | 0x80);
      rest >>= 7n;
    }
    this.#bytes.push(Number(rest));
  }
}

export class ProtoReader {
  #at = 0;

  constructor(private readonly data: Uint8Array) {}

  get done(): boolean {
    return this.#at >= this.data.length;
  }

  next(): { readonly field: number; readonly wire: number } | undefined {
    if (this.done) return undefined;
    const tag = Number(this.varint());
    return { field: tag >>> 3, wire: tag & 0x07 };
  }

  varint(): bigint {
    let result = 0n;
    let shift = 0n;
    for (;;) {
      if (this.#at >= this.data.length) throw new ProtoError('a protobuf varint ran off the end of the message');
      const byte = this.data[this.#at++]!;
      result |= BigInt(byte & 0x7f) << shift;
      if ((byte & 0x80) === 0) return result;
      shift += 7n;
      if (shift > 63n) throw new ProtoError('a protobuf varint is longer than 64 bits');
    }
  }

  uint32(): number {
    return Number(this.varint() & 0xffffffffn);
  }

  bool(): boolean {
    return this.varint() !== 0n;
  }

  sint32(): number {
    const raw = Number(this.varint() & 0xffffffffn);
    return (raw >>> 1) ^ -(raw & 1);
  }

  int32(): number {
    return Number(BigInt.asIntN(32, BigInt.asIntN(64, this.varint())));
  }

  bytes(): Uint8Array {
    const length = Number(this.varint());
    if (this.#at + length > this.data.length) {
      throw new ProtoError('a protobuf length-delimited field claims more bytes than the message has');
    }
    const value = this.data.subarray(this.#at, this.#at + length);
    this.#at += length;
    return value;
  }

  string(): string {
    return new TextDecoder().decode(this.bytes());
  }

  message(): ProtoReader {
    return new ProtoReader(this.bytes());
  }

  packedUint64(wire: number, into: bigint[]): void {
    if (wire === WIRE_VARINT) {
      into.push(this.varint());
      return;
    }
    if (wire !== WIRE_BYTES) throw new ProtoError(`a repeated uint64 arrived with wire type ${wire}`);
    const packed = new ProtoReader(this.bytes());
    while (!packed.done) into.push(packed.varint());
  }

  skip(wire: number): void {
    switch (wire) {
      case WIRE_VARINT:
        this.varint();
        return;
      case WIRE_FIXED64:
        this.#advance(8);
        return;
      case WIRE_BYTES:
        this.bytes();
        return;
      case WIRE_FIXED32:
        this.#advance(4);
        return;
      default:
        throw new ProtoError(`a protobuf field arrived with wire type ${wire}, which cannot be skipped`);
    }
  }

  get position(): number {
    return this.#at;
  }

  #advance(bytes: number): void {
    if (this.#at + bytes > this.data.length) throw new ProtoError('a protobuf fixed-width field ran off the end');
    this.#at += bytes;
  }
}

export function eachField(data: Uint8Array, take: (field: number, wire: number, reader: ProtoReader) => boolean): void {
  const reader = new ProtoReader(data);
  for (;;) {
    const next = reader.next();
    if (next === undefined) return;
    const before = reader.position;
    if (!take(next.field, next.wire, reader)) {
      reader.skip(next.wire);
      continue;
    }
    if (reader.position === before) {
      throw new ProtoError(`a protobuf decoder claimed field ${next.field} without reading it`);
    }
  }
}
