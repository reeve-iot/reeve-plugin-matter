import { camelize } from '@matter/general';
import { ObjectSchema, type TlvSchema } from '@matter/types';

import { bitmapTableFor, flagsFromNumber } from './bitmapSchema.js';
import {
  MatterUnmodelledElementError,
  asElement,
  clusterFor,
  encoding,
  entryOf,
  tlvOf,
  type ModelElement,
  type ModelScope,
} from './modelElement.js';

export { MatterUnmodelledElementError } from './modelElement.js';
export type { ModelElement } from './modelElement.js';

export class MatterValueShapeError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'MatterValueShapeError';
  }
}

export function schemaForAttribute(
  clusterId: number,
  attributeId: number,
): { element: ModelElement; schema: TlvSchema<unknown> } {
  const cluster = clusterFor(clusterId);
  const element = cluster.attributes(attributeId);
  if (element === undefined) {
    throw new MatterUnmodelledElementError(
      `cluster ${clusterId} (${cluster.name}) has no attribute ${attributeId} in the Matter data model or a loaded vendor schema`,
    );
  }
  return { element: asElement(element), schema: tlvOf(asElement(element)) };
}

export function schemaForCommand(
  clusterId: number,
  commandId: number,
): {
  element: ModelElement;
  schema: TlvSchema<unknown>;
  responseSchema: TlvSchema<unknown> | undefined;
  responseElement: ModelElement | undefined;
  clusterName: string;
  largeMessage: boolean;
  scope: ModelScope;
} {
  const { scope } = encoding();
  const cluster = clusterFor(clusterId);
  const element = cluster.commands(commandId);
  if (element === undefined) {
    throw new MatterUnmodelledElementError(
      `cluster ${clusterId} (${cluster.name}) has no command ${commandId} in the Matter data model or a loaded vendor schema`,
    );
  }
  const responseModel = element.responseModel;
  return {
    element: asElement(element),
    schema: tlvOf(asElement(element)),
    responseSchema: responseModel === undefined ? undefined : tlvOf(asElement(responseModel)),
    responseElement: responseModel === undefined ? undefined : asElement(responseModel),
    clusterName: cluster.name,
    largeMessage: element.effectiveQuality?.largeMessage === true,
    scope,
  };
}

const HEX = /^[0-9a-f]*$/;

function bytesFromHex(hex: string, where: string): Uint8Array {
  const normalized = hex.toLowerCase();
  if (normalized.length % 2 !== 0 || !HEX.test(normalized)) {
    throw new MatterValueShapeError(`${where}: expected hex for an octet string`);
  }
  const out = new Uint8Array(normalized.length / 2);
  for (let i = 0; i < out.length; i++) {
    out[i] = Number.parseInt(normalized.slice(i * 2, i * 2 + 2), 16);
  }
  return out;
}

type BitmapTable = NonNullable<ReturnType<typeof bitmapTableFor>>;

function assertBitmapHasTable(element: ModelElement, value: unknown, where: string): void {
  const exposesNoBits = bitmapTableFor(element) === undefined && element.effectiveMetatype === 'bitmap';
  if (exposesNoBits && (typeof value === 'number' || typeof value === 'bigint') && Number(value) !== 0) {
    throw new MatterValueShapeError(
      `${where}: this bitmap's schema exposes no bit table, so a non-zero value cannot be encoded safely`,
    );
  }
}

function namedBitmap(bits: BitmapTable, value: unknown, where: string): unknown {
  if (typeof value === 'number' || typeof value === 'bigint') {
    return flagsFromNumber(bits, Number(value), where);
  }
  if (typeof value === 'string') {
    const parsed = Number(value);
    if (!Number.isInteger(parsed)) {
      throw new MatterValueShapeError(`${where}: expected an integer bitmap value`);
    }
    return flagsFromNumber(bits, parsed, where);
  }
  if (typeof value === 'object') {
    return value;
  }
  throw new MatterValueShapeError(`${where}: expected an integer bitmap value`);
}

function namedList(element: ModelElement, value: readonly unknown[], where: string): unknown {
  const entry = entryOf(element);
  if (entry === undefined) {
    throw new MatterValueShapeError(`${where}: the model does not describe this element as a list`);
  }
  return value.map((item, index) => toNamedValue(entry, item, `${where}[${index}]`));
}

function namedStruct(element: ModelElement, source: Record<string, unknown>, where: string): unknown {
  const members = encoding().scope.membersOf(element);
  const named: Record<string, unknown> = {};

  for (const key of Object.keys(source)) {
    const fieldId = Number(key);
    if (key.trim() === '' || !Number.isInteger(fieldId)) {
      throw new MatterValueShapeError(
        `${where}: struct keys must be decimal field ids on the write path, got "${key}"`,
      );
    }
    const child = members(fieldId);
    if (child === undefined) {
      throw new MatterValueShapeError(
        `${where}: ${element.name} has no field ${fieldId} in the model it was resolved from`,
      );
    }
    named[camelize(child.name)] = toNamedValue(child, source[key], `${where}.${fieldId}`);
  }

  return named;
}

function namedInteger(value: string, where: string): bigint {
  try {
    return BigInt(value);
  } catch {
    throw new MatterValueShapeError(`${where}: expected a number for a numeric field`);
  }
}

export function toNamedValue(element: ModelElement, value: unknown, where = 'value'): unknown {
  if (value === null) {
    return null;
  }

  const metatype = element.effectiveMetatype;

  assertBitmapHasTable(element, value, where);
  const bits = bitmapTableFor(element);
  if (bits !== undefined) {
    return namedBitmap(bits, value, where);
  }

  if (metatype === 'bytes') {
    if (typeof value !== 'string') {
      throw new MatterValueShapeError(`${where}: expected a hex string for an octet string`);
    }
    return bytesFromHex(value, where);
  }

  if (Array.isArray(value)) {
    return namedList(element, value, where);
  }

  if (typeof value === 'object') {
    return namedStruct(element, value as Record<string, unknown>, where);
  }

  if (typeof value === 'string' && (metatype === 'integer' || metatype === 'enum')) {
    return namedInteger(value, where);
  }

  return value;
}

export function encodeNormalizedValue(
  element: ModelElement,
  schema: TlvSchema<unknown>,
  value: unknown,
): Uint8Array {
  return schema.encode(toNamedValue(element, value));
}

export function encodeNormalizedTlv(
  element: ModelElement,
  schema: TlvSchema<unknown>,
  value: unknown,
): ReturnType<TlvSchema<unknown>['encodeTlv']> {
  return schema.encodeTlv(toNamedFields(element, schema, value));
}

export function toNamedFields(element: ModelElement, schema: TlvSchema<unknown>, value: unknown): unknown {
  const adjusted = normalizeArgless(schema, value);
  return adjusted === undefined ? undefined : toNamedValue(element, adjusted);
}

export function normalizeArgless(schema: TlvSchema<unknown>, value: unknown): unknown {
  if (schema instanceof ObjectSchema) {
    return value;
  }
  if (value === undefined) {
    return undefined;
  }
  if (typeof value === 'object' && value !== null && !Array.isArray(value) && Object.keys(value).length === 0) {
    return undefined;
  }
  return value;
}
