export type MatterValue =
  | null
  | undefined
  | boolean
  | number
  | bigint
  | string
  | Uint8Array
  | readonly MatterValue[]
  | { readonly [key: string]: MatterValue };

export class MatterValueEncodeError extends Error {}

export function encodeMatterValue(value: MatterValue): string {
  const out: string[] = [];
  writeValue(value, out, 0);
  return out.join('');
}

export function encodeAttributeValues(
  values: ReadonlyMap<number, MatterValue>,
  onSkipped?: (attributeId: number, error: unknown) => void,
): string {
  const out: string[] = ['{'];
  let first = true;
  for (const [attributeId, value] of values) {
    if (!Number.isInteger(attributeId) || attributeId < 0) {
      throw new MatterValueEncodeError(`attribute id must be a non-negative integer, got ${attributeId}`);
    }

    const encoded: string[] = [];
    try {
      writeValue(value, encoded, 0);
    } catch (error) {
      onSkipped?.(attributeId, error);
      continue;
    }

    if (!first) out.push(',');
    first = false;
    out.push(JSON.stringify(String(attributeId)), ':', ...encoded);
  }
  out.push('}');
  return out.join('');
}

const MAX_DEPTH = 64;

type Present = Exclude<MatterValue, null | undefined>;

function writePrimitive(value: Present, out: string[]): boolean {
  switch (typeof value) {
    case 'bigint':
      out.push(value.toString());
      return true;
    case 'number':
      if (!Number.isFinite(value)) {
        throw new MatterValueEncodeError(`${String(value)} is not representable in JSON`);
      }
      out.push(String(value));
      return true;
    case 'boolean':
      out.push(value ? 'true' : 'false');
      return true;
    case 'string':
      out.push(JSON.stringify(value));
      return true;
    default:
      return false;
  }
}

function writeArray(value: readonly MatterValue[], out: string[], depth: number): void {
  out.push('[');
  for (let i = 0; i < value.length; i++) {
    if (i > 0) out.push(',');
    writeValue(value[i] ?? null, out, depth + 1);
  }
  out.push(']');
}

type MatterRecord = { readonly [key: string]: MatterValue };

function writeObject(value: MatterRecord, out: string[], depth: number): void {
  out.push('{');
  let first = true;
  for (const [key, entry] of Object.entries(value)) {
    if (entry === undefined) continue;
    if (!first) out.push(',');
    first = false;
    out.push(JSON.stringify(key), ':');
    writeValue(entry, out, depth + 1);
  }
  out.push('}');
}

function writeValue(value: MatterValue, out: string[], depth: number): void {
  if (depth > MAX_DEPTH) {
    throw new MatterValueEncodeError(`value nests deeper than ${MAX_DEPTH} levels`);
  }

  if (value === undefined) {
    throw new MatterValueEncodeError(
      'undefined has no top-level encoding: absent and null are different, so the caller must omit the ' +
        'field rather than encode it',
    );
  }
  if (value === null) {
    out.push('null');
    return;
  }

  if (writePrimitive(value, out)) {
    return;
  }

  if (value instanceof Uint8Array) {
    out.push(JSON.stringify(toHex(value)));
    return;
  }

  if (Array.isArray(value)) {
    writeArray(value, out, depth);
    return;
  }

  if (typeof value === 'object') {
    writeObject(value as MatterRecord, out, depth);
    return;
  }

  throw new MatterValueEncodeError(`no encoding for a value of type ${Object.prototype.toString.call(value)}`);
}

function toHex(bytes: Uint8Array): string {
  let hex = '';
  for (const byte of bytes) {
    hex += byte.toString(16).padStart(2, '0');
  }
  return hex;
}
