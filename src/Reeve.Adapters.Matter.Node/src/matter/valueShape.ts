import { bitmapTableFor, numberFromFlags } from './bitmapSchema.js';
import { encoding, entryOf, type ModelElement, type ModelScope } from './modelElement.js';

function numberedBitmap(bits: NonNullable<ReturnType<typeof bitmapTableFor>>, value: unknown): unknown {
  if (typeof value === 'object' && !Array.isArray(value) && !(value instanceof Uint8Array)) {
    return numberFromFlags(bits, value as Record<string, unknown>);
  }
  return value;
}

function numberedStruct(element: ModelElement, source: Record<string, unknown>, scope: ModelScope): unknown {
  const members = scope.membersOf(element);
  const out: Record<string, unknown> = {};

  for (const [name, item] of Object.entries(source)) {
    if (item === undefined) {
      continue;
    }
    const child = members(name);
    const key = child?.id === undefined ? name : String(child.id);
    out[key] = toNumberedValue(child, item, scope);
  }

  return out;
}

export function toNumberedValue(
  element: ModelElement | undefined,
  value: unknown,
  scope: ModelScope = encoding().scope,
): unknown {
  if (value === null || value === undefined || element === undefined) {
    return value;
  }

  const bits = bitmapTableFor(element);
  if (bits !== undefined) {
    return numberedBitmap(bits, value);
  }

  if (value instanceof Uint8Array) {
    return value;
  }

  if (Array.isArray(value)) {
    const entry = entryOf(element);
    return value.map(item => toNumberedValue(entry, item, scope));
  }

  if (typeof value === 'object') {
    return numberedStruct(element, value as Record<string, unknown>, scope);
  }

  return value;
}
