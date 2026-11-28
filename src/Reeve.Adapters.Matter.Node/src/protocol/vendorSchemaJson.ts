import type {
  VendorClusterStatus,
  VendorSchemaAttribute,
  VendorSchemaCluster,
  VendorSchemaCommand,
  VendorSchemaField,
  VendorSchemaStruct,
  VendorSchemaType,
} from '../matter/vendorModel.js';
import { MatterPayloadError } from './matterPayloadJson.js';
import type { ResponseField } from './matterResponseJson.js';

export const VENDOR_SCHEMA_KEYS = {
  request: ['correlationId', 'schemaHash', 'clusters'],
  cluster: ['id', 'name', 'attributes', 'commands', 'structs'],
  attribute: ['id', 'name', 'type', 'writable', 'nullable'],
  command: ['id', 'name', 'direction', 'response', 'fields'],
  field: ['id', 'name', 'type', 'optional', 'nullable'],
  struct: ['name', 'fields'],
  type: ['base', 'entry'],
  response: ['correlationId', 'success', 'schemaHash', 'clusters', 'errorMessage'],
  clusterStatus: ['id', 'status', 'message'],
} as const;

export const MAX_VENDOR_STATUS_MESSAGE_POINTS = 300;

export interface VendorSchemaLoadRequest {
  readonly correlationId: string;
  readonly schemaHash: string;
  readonly clusters: readonly VendorSchemaCluster[];
}

export function parseVendorSchemaLoad(payload: unknown): VendorSchemaLoadRequest {
  const request = record(payload, 'request', VENDOR_SCHEMA_KEYS.request);
  return {
    correlationId: text(request, 'correlationId', 'request'),
    schemaHash: text(request, 'schemaHash', 'request'),
    clusters: list(request, 'clusters', 'request').map((c, i) => cluster(c, `clusters[${i}]`)),
  };
}

export function buildVendorSchemaLoadResponse(
  correlationId: string,
  schemaHash: string,
  clusters: readonly VendorClusterStatus[],
): Readonly<Record<string, ResponseField>> {
  return {
    correlationId,
    success: true,
    schemaHash,
    clusters: clusters.map(c => ({ id: c.id, status: c.status, message: clipMessage(c.message) })),
  };
}

function clipMessage(message: string | undefined): string | undefined {
  if (message === undefined || message.length <= MAX_VENDOR_STATUS_MESSAGE_POINTS) {
    return message;
  }
  const points = [...message];
  return points.length <= MAX_VENDOR_STATUS_MESSAGE_POINTS
    ? message
    : `${points.slice(0, MAX_VENDOR_STATUS_MESSAGE_POINTS).join('')}…`;
}

function cluster(value: unknown, where: string): VendorSchemaCluster {
  const c = record(value, where, VENDOR_SCHEMA_KEYS.cluster);
  return {
    id: id(c, 'id', where),
    name: text(c, 'name', where),
    attributes: list(c, 'attributes', where).map((a, i) => attribute(a, `${where}.attributes[${i}]`)),
    commands: list(c, 'commands', where).map((m, i) => command(m, `${where}.commands[${i}]`)),
    structs: list(c, 'structs', where).map((s, i) => struct(s, `${where}.structs[${i}]`)),
  };
}

function attribute(value: unknown, where: string): VendorSchemaAttribute {
  const a = record(value, where, VENDOR_SCHEMA_KEYS.attribute);
  return {
    id: id(a, 'id', where),
    name: text(a, 'name', where),
    type: type(a['type'], `${where}.type`),
    writable: flag(a, 'writable', where),
    nullable: flag(a, 'nullable', where),
  };
}

function command(value: unknown, where: string): VendorSchemaCommand {
  const c = record(value, where, VENDOR_SCHEMA_KEYS.command);
  const direction = text(c, 'direction', where);
  if (direction !== 'request' && direction !== 'response') {
    throw new MatterPayloadError(`${where}.direction: expected "request" or "response"`);
  }
  const response = optionalText(c, 'response', where);
  return {
    id: id(c, 'id', where),
    name: text(c, 'name', where),
    direction,
    ...(response === undefined ? {} : { response }),
    fields: list(c, 'fields', where).map((f, i) => field(f, `${where}.fields[${i}]`)),
  };
}

function struct(value: unknown, where: string): VendorSchemaStruct {
  const s = record(value, where, VENDOR_SCHEMA_KEYS.struct);
  return {
    name: text(s, 'name', where),
    fields: list(s, 'fields', where).map((f, i) => field(f, `${where}.fields[${i}]`)),
  };
}

function field(value: unknown, where: string): VendorSchemaField {
  const f = record(value, where, VENDOR_SCHEMA_KEYS.field);
  return {
    id: id(f, 'id', where),
    name: text(f, 'name', where),
    type: type(f['type'], `${where}.type`),
    optional: flag(f, 'optional', where),
    nullable: flag(f, 'nullable', where),
  };
}

function type(value: unknown, where: string): VendorSchemaType {
  const t = record(value, where, VENDOR_SCHEMA_KEYS.type);
  const entry = optionalText(t, 'entry', where);
  return { base: text(t, 'base', where), ...(entry === undefined ? {} : { entry }) };
}

function record(value: unknown, where: string, keys: readonly string[]): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    throw new MatterPayloadError(`${where}: expected an object`);
  }
  for (const key of Object.keys(value)) {
    if (!keys.includes(key)) {
      throw new MatterPayloadError(`${where}: unknown key "${key}"`);
    }
  }
  return value as Record<string, unknown>;
}

function list(source: Record<string, unknown>, key: string, where: string): unknown[] {
  const value = source[key];
  if (!Array.isArray(value)) {
    throw new MatterPayloadError(`${where}.${key}: expected an array`);
  }
  return value;
}

function text(source: Record<string, unknown>, key: string, where: string): string {
  const value = source[key];
  if (typeof value !== 'string' || value === '') {
    throw new MatterPayloadError(`${where}.${key}: expected a non-empty string`);
  }
  return value;
}

function optionalText(source: Record<string, unknown>, key: string, where: string): string | undefined {
  const value = source[key];
  return value === undefined || value === null ? undefined : text(source, key, where);
}

function flag(source: Record<string, unknown>, key: string, where: string): boolean {
  const value = source[key];
  if (typeof value !== 'boolean') {
    throw new MatterPayloadError(`${where}.${key}: expected a boolean`);
  }
  return value;
}

function id(source: Record<string, unknown>, key: string, where: string): number {
  const value = source[key];
  if (typeof value !== 'number' || !Number.isInteger(value) || value < 0 || value > 0xffffffff) {
    throw new MatterPayloadError(`${where}.${key}: expected a uint32`);
  }
  return value;
}
