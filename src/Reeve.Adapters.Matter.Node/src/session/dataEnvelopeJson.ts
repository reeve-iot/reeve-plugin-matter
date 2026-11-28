import { encodeMatterValue, type MatterValue } from '../protocol/matterValueJson.js';

const encoder = new TextEncoder();

export interface DataEnvelope {
  readonly messageId: string;
  readonly type: string;
  readonly payload?: unknown;
  readonly dataKind?: string;
}

export function serializeDataEnvelope(envelope: DataEnvelope): Uint8Array {
  const parts = [
    `"messageId":${JSON.stringify(envelope.messageId)}`,
    `"type":${JSON.stringify(envelope.type)}`,
  ];
  if (envelope.payload !== undefined) {
    assertPlain(envelope.payload, []);
    parts.push(`"payload":${encodeMatterValue(envelope.payload as MatterValue)}`);
  }
  if (envelope.dataKind !== undefined) {
    parts.push(`"dataKind":${JSON.stringify(envelope.dataKind)}`);
  }
  return encoder.encode(`{${parts.join(',')}}`);
}

function assertPlain(value: unknown, path: (string | number)[]): void {
  if (value === null || typeof value !== 'object' || value instanceof Uint8Array) {
    return;
  }
  if (Array.isArray(value)) {
    for (let index = 0; index < value.length; index++) {
      path.push(index);
      assertPlain(value[index], path);
      path.pop();
    }
    return;
  }
  const prototype = Object.getPrototypeOf(value) as object | null;
  if (prototype !== Object.prototype && prototype !== null) {
    throw new TypeError(`${formatPath(path)}: a DATA payload may only carry plain objects; got ${value.constructor?.name ?? 'an exotic object'}`);
  }
  for (const [key, item] of Object.entries(value)) {
    path.push(key);
    assertPlain(item, path);
    path.pop();
  }
}

function formatPath(path: readonly (string | number)[]): string {
  let result = 'payload';
  for (const part of path) result += typeof part === 'number' ? `[${part}]` : `.${part}`;
  return result;
}
