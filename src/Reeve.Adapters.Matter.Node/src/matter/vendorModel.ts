import {
  AttributeElement,
  ClusterElement,
  ClusterModel,
  CommandElement,
  DatatypeElement,
  FieldElement,
  MatterModel,
} from '@matter/model';

import { asElement, setEncodingModel, tlvOf } from './modelElement.js';

export interface VendorSchemaType {
  readonly base: string;
  readonly entry?: string;
}
export interface VendorSchemaField {
  readonly id: number;
  readonly name: string;
  readonly type: VendorSchemaType;
  readonly optional: boolean;
  readonly nullable: boolean;
}
export interface VendorSchemaAttribute {
  readonly id: number;
  readonly name: string;
  readonly type: VendorSchemaType;
  readonly writable: boolean;
  readonly nullable: boolean;
}
export interface VendorSchemaCommand {
  readonly id: number;
  readonly name: string;
  readonly direction: 'request' | 'response';
  readonly response?: string;
  readonly fields: readonly VendorSchemaField[];
}
export interface VendorSchemaStruct {
  readonly name: string;
  readonly fields: readonly VendorSchemaField[];
}
export interface VendorSchemaCluster {
  readonly id: number;
  readonly name: string;
  readonly attributes: readonly VendorSchemaAttribute[];
  readonly commands: readonly VendorSchemaCommand[];
  readonly structs: readonly VendorSchemaStruct[];
}
export interface VendorClusterStatus {
  readonly id: number;
  readonly status: 'loaded' | 'error';
  readonly message?: string;
}
export interface VendorClustersLoad {
  readonly statuses: readonly VendorClusterStatus[];
  readonly rebuilt: boolean;
}

export const VENDOR_BASE_TYPES: ReadonlySet<string> = new Set([
  'bool', 'uint8', 'uint16', 'uint24', 'uint32', 'uint64', 'int8', 'int16', 'int32', 'int64',
  'single', 'double', 'string', 'octstr', 'list', 'enum8', 'enum16', 'map8', 'map16', 'map32',
]);

export const VENDOR_RESERVED_TYPE_NAMES: ReadonlySet<string> = new Set([
  ...Object.keys(MatterModel.standard.permanentDatatypes),
  ...VENDOR_BASE_TYPES,
]);

export function loadVendorClusters(hash: string, clusters: readonly VendorSchemaCluster[]): VendorClustersLoad {
  if (last?.hash === hash) {
    return { statuses: [...last.statuses], rebuilt: false };
  }
  const seen = new Map<number, number>();
  for (const cluster of clusters) {
    seen.set(cluster.id, (seen.get(cluster.id) ?? 0) + 1);
  }
  const statuses: VendorClusterStatus[] = [];
  const candidates: Candidate[] = [];
  for (const cluster of clusters) {
    try {
      if (seen.get(cluster.id)! > 1) {
        throw new Error(`${whereOf(cluster)}: the cluster id appears more than once in this schema`);
      }
      candidates.push({ at: statuses.length, id: cluster.id, model: clusterModelOf(cluster) });
      statuses.push({ id: cluster.id, status: 'loaded' });
    } catch (error) {
      statuses.push({ id: cluster.id, status: 'error', message: messageOf(error) });
    }
  }
  try {
    setEncodingModel(attach(candidates, statuses));
  } catch (error) {
    const message = `the combined vendor model could not be built: ${messageOf(error)}`;
    return {
      statuses: statuses.map(s => (s.status === 'error' ? s : { id: s.id, status: 'error', message })),
      rebuilt: true,
    };
  }
  last = { hash, statuses };
  return { statuses: [...statuses], rebuilt: true };
}

let last: { readonly hash: string; readonly statuses: readonly VendorClusterStatus[] } | undefined;

export function loadedVendorSchemaHash(): string | undefined {
  return last?.hash;
}

export function unloadVendorClusters(): void {
  setEncodingModel(undefined);
  last = undefined;
}

const messageOf = (error: unknown): string => (error instanceof Error ? error.message : String(error));

export function isManufacturerCluster(id: number): boolean {
  const suffix = id & 0xffff;
  return id >>> 16 !== 0 && suffix >= 0xfc00 && suffix <= 0xfffe;
}

const MAX_VENDOR_PREFIX = 0xfff4;

const hex = (id: number): string => `0x${id.toString(16)}`;
const whereOf = (cluster: VendorSchemaCluster): string => `${cluster.name} (${hex(cluster.id)})`;

function clusterModelOf(cluster: VendorSchemaCluster): ClusterModel {
  const where = whereOf(cluster);
  if (!isManufacturerCluster(cluster.id)) {
    throw new Error(
      `${where}: not a manufacturer cluster id (it needs a vendor prefix and a suffix in 0xfc00–0xfffe), ` +
        'and a vendor schema may not replace a standard cluster',
    );
  }
  if (cluster.id >>> 16 > MAX_VENDOR_PREFIX) {
    throw new Error(
      `${where}: its vendor prefix ${hex(cluster.id >>> 16)} is above ${hex(MAX_VENDOR_PREFIX)}, ` +
        'so matter.js would build no id for this cluster',
    );
  }
  checkStructNames(cluster.structs, where);
  const structs = new Map(cluster.structs.map(s => [s.name, s]));
  checkUniqueIds(cluster.attributes, 'attribute', where);
  checkUniqueIds(cluster.commands.filter(c => c.direction === 'request'), 'request', where);
  checkUniqueIds(cluster.commands.filter(c => c.direction === 'response'), 'response', where);
  checkStructCycles(structs, where);

  const typed = (type: VendorSchemaType, at: string): { type: string; children: FieldElement[] } => {
    checkBase(type.base, structs, at);
    if (type.base !== 'list') {
      return { type: type.base, children: [] };
    }
    if (type.entry === undefined) {
      throw new Error(`${at}: a list needs an entry type`);
    }
    checkBase(type.entry, structs, at);
    return { type: 'list', children: [FieldElement({ name: 'entry', type: type.entry })] };
  };

  const field = (f: VendorSchemaField, at: string): FieldElement => {
    const t = typed(f.type, `${at} › ${f.name}`);
    return FieldElement(
      { id: f.id, name: f.name, type: t.type, conformance: f.optional ? 'O' : 'M', ...(f.nullable ? { quality: 'X' } : {}) },
      ...t.children,
    );
  };

  const datatypes = cluster.structs.map(s =>
    DatatypeElement({ name: s.name, type: 'struct' }, ...s.fields.map(f => field(f, `${where} › ${s.name}`))),
  );
  const attributes = cluster.attributes.map(a => {
    const t = typed(a.type, `${where} › ${a.name}`);
    return AttributeElement(
      {
        id: a.id,
        name: a.name,
        type: t.type,
        access: a.writable ? 'RW VO' : 'R V',
        conformance: 'O',
        ...(a.nullable ? { quality: 'X' } : {}),
      },
      ...t.children,
    );
  });
  const ordered = [...cluster.commands].sort((a, b) => (a.direction === b.direction ? 0 : a.direction === 'request' ? -1 : 1));
  const commands = ordered.map(c => {
    const fields = c.fields.map(f => field(f, `${where} › ${c.name}`));
    return c.direction === 'request'
      ? CommandElement(
          { id: c.id, name: c.name, direction: 'request', response: c.response ?? 'status', access: 'O', conformance: 'O' },
          ...fields,
        )
      : CommandElement({ id: c.id, name: c.name, direction: 'response', conformance: 'O' }, ...fields);
  });

  const element = ClusterElement({ id: cluster.id, name: cluster.name }, ...datatypes, ...attributes, ...commands);
  return new ClusterModel(element as unknown as ClusterModel.Definition);
}

function checkBase(base: string, structs: ReadonlyMap<string, VendorSchemaStruct>, at: string): void {
  if (!VENDOR_BASE_TYPES.has(base) && !structs.has(base)) {
    throw new Error(`${at}: unknown type "${base}"`);
  }
}

function checkStructNames(structs: readonly VendorSchemaStruct[], where: string): void {
  const seen = new Set<string>();
  for (const { name } of structs) {
    if (VENDOR_RESERVED_TYPE_NAMES.has(name)) {
      throw new Error(`${where}: struct "${name}" cannot reuse a type name matter.js resolves first`);
    }
    if (seen.has(name)) {
      throw new Error(`${where}: struct "${name}" is declared twice`);
    }
    seen.add(name);
  }
}

function checkUniqueIds(elements: readonly { readonly id: number }[], kind: string, where: string): void {
  const seen = new Set<number>();
  for (const { id } of elements) {
    if (seen.has(id)) {
      throw new Error(`${where}: ${kind} id ${hex(id)} is declared twice`);
    }
    seen.add(id);
  }
}

function checkStructCycles(structs: ReadonlyMap<string, VendorSchemaStruct>, where: string): void {
  const done = new Set<string>();
  const visit = (name: string, path: readonly string[]): void => {
    if (path.includes(name)) {
      throw new Error(`${where}: struct ${[...path.slice(path.indexOf(name)), name].join(' › ')} refers back to itself`);
    }
    const struct = structs.get(name);
    if (struct === undefined || done.has(name)) {
      return;
    }
    for (const f of struct.fields) {
      visit(f.type.base, [...path, name]);
      if (f.type.entry !== undefined) {
        visit(f.type.entry, [...path, name]);
      }
    }
    done.add(name);
  };
  for (const name of structs.keys()) {
    visit(name, []);
  }
}

interface Candidate {
  readonly at: number;
  readonly id: number;
  readonly model: ClusterModel;
}

function attach(candidates: readonly Candidate[], statuses: VendorClusterStatus[]): MatterModel | undefined {
  if (candidates.length === 0) {
    return undefined;
  }
  const kept = validated(candidates, statuses);
  return kept.length === 0 ? undefined : MatterModel.standard.withClusters(...kept.map(c => c.model));
}

function validated(candidates: readonly Candidate[], statuses: VendorClusterStatus[]): Candidate[] {
  let set: MatterModel | undefined;
  try {
    set = MatterModel.standard.withClusters(...candidates.map(c => c.model));
  } catch {
    set = undefined;
  }
  return candidates.filter(candidate => {
    try {
      validate(set ?? MatterModel.standard.withClusters(candidate.model), candidate.id);
      return true;
    } catch (error) {
      statuses[candidate.at] = { id: candidate.id, status: 'error', message: messageOf(error) };
      return false;
    }
  });
}

function validate(model: MatterModel, id: number): void {
  const attached = model.clusters(id);
  if (attached === undefined) {
    throw new Error('the cluster did not attach to the model');
  }
  for (const command of attached.commands) {
    if (command.isRequest && command.response !== 'status' && command.responseModel?.isResponse !== true) {
      throw new Error(`${attached.name} › ${command.name}: response "${command.response}" names no response command`);
    }
    tlvOf(asElement(command));
  }
  for (const attribute of attached.attributes) {
    tlvOf(asElement(attribute));
  }
}
