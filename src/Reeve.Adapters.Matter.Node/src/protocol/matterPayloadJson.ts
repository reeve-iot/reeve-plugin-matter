export class MatterPayloadError extends Error {}

const MAX_SAFE = BigInt(Number.MAX_SAFE_INTEGER);
const MIN_SAFE = -MAX_SAFE;

export function quoteUnsafeIntegers(json: string): string {
  let out = '';
  let i = 0;
  const n = json.length;

  while (i < n) {
    const ch = json[i]!;

    if (ch === '"') {
      const start = i;
      i++;
      while (i < n) {
        const c = json[i]!;
        if (c === '\\') {
          i += 2;
          continue;
        }
        if (c === '"') {
          i++;
          break;
        }
        i++;
      }
      out += json.slice(start, i);
      continue;
    }

    if (ch === '-' || (ch >= '0' && ch <= '9')) {
      const start = i;
      if (ch === '-') i++;
      while (i < n && json[i]! >= '0' && json[i]! <= '9') i++;

      let isInteger = true;
      if (i < n && (json[i] === '.' || json[i] === 'e' || json[i] === 'E')) {
        isInteger = false;
        if (json[i] === '.') {
          i++;
          while (i < n && json[i]! >= '0' && json[i]! <= '9') i++;
        }
        if (i < n && (json[i] === 'e' || json[i] === 'E')) {
          i++;
          if (i < n && (json[i] === '+' || json[i] === '-')) i++;
          while (i < n && json[i]! >= '0' && json[i]! <= '9') i++;
        }
      }

      const token = json.slice(start, i);
      if (isInteger) {
        let value: bigint | undefined;
        try {
          value = BigInt(token);
        } catch {
          value = undefined;
        }
        if (value !== undefined && (value > MAX_SAFE || value < MIN_SAFE)) {
          out += `"${token}"`;
          continue;
        }
      }
      out += token;
      continue;
    }

    out += ch;
    i++;
  }

  return out;
}

export function parsePayload(payloadJson: string | undefined): Record<string, unknown> {
  if (payloadJson === undefined || payloadJson.trim() === '') {
    throw new MatterPayloadError('the command carried no payload');
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(quoteUnsafeIntegers(payloadJson));
  } catch {
    throw new MatterPayloadError('the payload is not valid JSON');
  }
  if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) {
    throw new MatterPayloadError('the payload is not a JSON object');
  }
  return parsed as Record<string, unknown>;
}

export function readBigInt(payload: Record<string, unknown>, field: string): bigint {
  const raw = payload[field];
  if (typeof raw === 'string') {
    try {
      return BigInt(raw);
    } catch {
      throw new MatterPayloadError(`"${field}" is not an integer`);
    }
  }
  if (typeof raw === 'number') {
    if (!Number.isInteger(raw)) {
      throw new MatterPayloadError(`"${field}" is not an integer`);
    }
    return BigInt(raw);
  }
  throw new MatterPayloadError(`"${field}" is missing`);
}

export function readUint(payload: Record<string, unknown>, field: string, max: number): number {
  const raw = payload[field];
  const value = typeof raw === 'string' ? Number(raw) : raw;
  if (typeof value !== 'number' || !Number.isInteger(value) || value < 0 || value > max) {
    throw new MatterPayloadError(`"${field}" is not an integer in [0, ${max}]`);
  }
  return value;
}

export function readOptionalUint(
  payload: Record<string, unknown>,
  field: string,
  max: number,
  fallback: number,
): number {
  const raw = payload[field];
  if (raw === undefined || raw === null) {
    return fallback;
  }
  return readUint(payload, field, max);
}

export function readOptionalBoolean(
  payload: Record<string, unknown>,
  field: string,
  fallback: boolean,
): boolean {
  const raw = payload[field];
  if (raw === undefined || raw === null) {
    return fallback;
  }
  if (typeof raw !== 'boolean') {
    throw new MatterPayloadError(`"${field}" is not a boolean`);
  }
  return raw;
}

export function parseValueJson(json: string, field: string): unknown {
  if (json.trim() === '') {
    throw new MatterPayloadError(`"${field}" is empty`);
  }
  try {
    return JSON.parse(quoteUnsafeIntegers(json));
  } catch (error) {
    throw new MatterPayloadError(
      `"${field}" is not valid JSON: ${error instanceof Error ? error.message : 'parse failed'}`,
    );
  }
}

export function requestFields<K extends string>(payload: Record<string, unknown>, keys: readonly K[]): Record<K, unknown> {
  const fields = {} as Record<K, unknown>;
  for (const key of keys) fields[key] = payload[key];
  return fields;
}

export function readString<P extends Record<string, unknown>>(payload: P, field: keyof P & string): string {
  const raw = payload[field];
  if (typeof raw !== 'string') {
    throw new MatterPayloadError(`"${field}" is missing`);
  }
  return raw;
}

export function optionalString<P extends Record<string, unknown>>(payload: P, field: keyof P & string): string | undefined {
  const raw = payload[field];
  if (raw === undefined || raw === null) {
    return undefined;
  }
  if (typeof raw !== 'string') {
    throw new MatterPayloadError(`"${field}" must be a string when present`);
  }
  return raw.length === 0 ? undefined : raw;
}

export function readOptionalUintArray(
  payload: Record<string, unknown>,
  field: string,
  max: number,
): readonly number[] | undefined {
  const raw = payload[field];
  if (raw === undefined || raw === null) {
    return undefined;
  }
  if (!Array.isArray(raw)) {
    throw new MatterPayloadError(`"${field}" is not an array`);
  }
  if (raw.length === 0) {
    return undefined;
  }
  return raw.map((entry, index) => {
    const value = typeof entry === 'string' ? Number(entry) : entry;
    if (typeof value !== 'number' || !Number.isInteger(value) || value < 0 || value > max) {
      throw new MatterPayloadError(`"${field}[${index}]" is not an integer in [0, ${max}]`);
    }
    return value;
  });
}

export const UINT16_MAX = 0xffff;
export const UINT32_MAX = 0xffff_ffff;
