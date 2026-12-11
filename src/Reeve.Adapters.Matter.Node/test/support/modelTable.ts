import { ClusterModel, FieldValue, MatterModel } from '@matter/model';

export interface TableAttribute {
  name: string;
  kind: 'bool' | 'number' | 'enum' | 'bitmap' | 'text' | 'featureMap';
  list?: true;
  ref?: string;
  unit?: string;
  div?: number;
  format?: 'epoch-s' | 'epoch-us' | 'duration-s' | 'lux-log';
}

export interface TableBit {
  bit: number;
  to?: number;
  name: string;
}

export interface TableCluster {
  name: string;
  features?: Record<string, string>;
  attributes: Record<string, TableAttribute>;
}

export interface ModelTable {
  devices: Record<string, string>;
  enums: Record<string, Record<string, string>>;
  bitmaps: Record<string, TableBit[]>;
  clusters: Record<string, TableCluster>;
}

export const EXCLUDED_CLUSTERS: readonly number[] = [0x001f, 0x003f];

const META_ATTRIBUTES: ReadonlySet<number> = new Set([0xfff8, 0xfff9, 0xfffa, 0xfffb]);
const FEATURE_MAP = 0xfffc;

type Unit = Pick<TableAttribute, 'unit' | 'div' | 'format'>;

function modelDiv(value: FieldValue, typeName: string): number {
  const scaled = FieldValue.numericValue(value, typeName);
  if (typeof scaled !== 'number' || Number.isNaN(scaled) || scaled <= 0) {
    throw new Error(`The pinned @matter/model has no scale for ${typeName}`);
  }
  return scaled;
}

const celsius = (typeName: string): Unit => ({ unit: '°C', div: modelDiv(FieldValue.Celsius(1), typeName) });
const percent = (typeName: string): Unit => ({ unit: '%', div: modelDiv(FieldValue.Percent(1), typeName) });

const UNIT_BY_TYPE: Readonly<Record<string, Unit>> = {
  temperature: celsius('temperature'),
  TemperatureDifference: celsius('TemperatureDifference'),
  SignedTemperature: celsius('SignedTemperature'),
  UnsignedTemperature: celsius('UnsignedTemperature'),
  percent: percent('percent'),
  percent100ths: percent('percent100ths'),
  'epoch-s': { format: 'epoch-s' },
  'epoch-us': { format: 'epoch-us' },
  'elapsed-s': { format: 'duration-s' },
  'power-mW': { unit: 'W', div: 1000 },
  'power-mVA': { unit: 'VA', div: 1000 },
  'power-mVAR': { unit: 'var', div: 1000 },
  'energy-mWh': { unit: 'Wh', div: 1000 },
  'energy-mVAh': { unit: 'VAh', div: 1000 },
  'energy-mVARh': { unit: 'varh', div: 1000 },
  'voltage-mV': { unit: 'V', div: 1000 },
  'amperage-mA': { unit: 'A', div: 1000 },
};

export interface UnitOverride extends Unit {
  cluster: number;
  attributes: readonly string[];
}

export const UNIT_OVERRIDES: readonly UnitOverride[] = [
  { cluster: 0x0405, attributes: ['MeasuredValue', 'MinMeasuredValue', 'MaxMeasuredValue', 'Tolerance'], unit: '%', div: 100 },
  { cluster: 0x0402, attributes: ['Tolerance'], unit: '°C', div: 100 },
  { cluster: 0x0033, attributes: ['UpTime'], format: 'duration-s' },
  { cluster: 0x0033, attributes: ['TotalOperationalHours'], unit: 'h', div: 1 },
  { cluster: 0x0403, attributes: ['MeasuredValue', 'MinMeasuredValue', 'MaxMeasuredValue', 'Tolerance'], unit: 'hPa', div: 1 },
  { cluster: 0x0400, attributes: ['MeasuredValue', 'MinMeasuredValue', 'MaxMeasuredValue'], unit: 'lx', format: 'lux-log' },
  { cluster: 0x0404, attributes: ['MeasuredValue', 'MinMeasuredValue', 'MaxMeasuredValue', 'Tolerance'], unit: 'm³/h', div: 10 },
  { cluster: 0x002f, attributes: ['BatPercentRemaining'], unit: '%', div: 2 },
  { cluster: 0x002f, attributes: ['BatVoltage'], unit: 'V', div: 1000 },
  { cluster: 0x002f, attributes: ['BatTimeRemaining', 'BatTimeToFullCharge'], format: 'duration-s' },
  { cluster: 0x0406, attributes: ['HoldTime'], format: 'duration-s' },
];

interface Element {
  readonly id?: number;
  readonly name: string;
  readonly tag?: string;
  readonly effectiveMetatype?: string;
  readonly effectiveAccess?: { readonly rw?: string; readonly readPriv?: string; readonly fabric?: string };
  readonly children: readonly Element[];
  readonly listEntry?: Element;
  readonly base?: Element;
  readonly parent?: Element;
  readonly datatypes?: readonly Element[];
  readonly constraint?: { readonly value?: unknown; readonly min?: unknown; readonly max?: unknown };
  readonly title?: string;
}

function chainNames(element: Element): string[] {
  const names: string[] = [];
  for (let at = element.base, hops = 0; at !== undefined && hops < 12; at = at.base, hops++) {
    names.push(at.name);
  }
  return names;
}

function tableOwner(element: Element, metatype: string, cluster: Element): Element | undefined {
  for (let at = element.base, hops = 0; at !== undefined && hops < 12; at = at.base, hops++) {
    if (at.tag !== 'datatype' || at.effectiveMetatype !== metatype) {
      continue;
    }
    if (at.children.length > 0) {
      return at;
    }
    const local = cluster.datatypes?.find(
      d => d.name === at.name && d.effectiveMetatype === metatype && d.children.length > 0,
    );
    if (local !== undefined) {
      return local;
    }
  }
  return element.effectiveMetatype === metatype && element.children.length > 0 ? element : undefined;
}

function bitIndex(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isInteger(value) && value >= 0 ? value : undefined;
}

function bitsOf(datatype: Element): TableBit[] {
  const bits: TableBit[] = [];
  for (const field of datatype.children) {
    const single = bitIndex(field.constraint?.value);
    const low = bitIndex(field.constraint?.min);
    const high = bitIndex(field.constraint?.max);
    if (single !== undefined) {
      bits.push({ bit: single, name: field.name });
    } else if (low !== undefined && high !== undefined) {
      bits.push({ bit: low, to: high, name: field.name });
    }
  }
  return bits.sort((a, b) => a.bit - b.bit);
}

function enumOf(datatype: Element): Record<string, string> {
  const values: Record<string, string> = {};
  for (const entry of datatype.children) {
    if (entry.id !== undefined && !(String(entry.id) in values)) {
      values[String(entry.id)] = entry.name;
    }
  }
  return values;
}

type Shape = Pick<TableAttribute, 'kind' | 'ref' | 'unit' | 'div' | 'format'> & { owner?: Element };

function scalarShape(element: Element, cluster: Element): Shape | undefined {
  const metatype = element.effectiveMetatype;
  switch (metatype) {
    case 'boolean':
      return { kind: 'bool' };
    case 'string':
      return { kind: 'text' };
    case 'integer':
    case 'float':
    case 'number': {
      const units = chainNames(element)
        .map(name => UNIT_BY_TYPE[name])
        .find(unit => unit !== undefined);
      return { kind: 'number', ...units };
    }
    case 'enum': {
      const owner = tableOwner(element, 'enum', cluster);
      return owner === undefined ? { kind: 'number' } : { kind: 'enum', owner };
    }
    case 'bitmap': {
      const owner = tableOwner(element, 'bitmap', cluster);
      return owner === undefined ? { kind: 'number' } : { kind: 'bitmap', owner };
    }
    default:
      return undefined;
  }
}

type Found = Shape & { list?: true };

function attributeShape(attribute: Element, cluster: Element): Found | undefined {
  if (attribute.effectiveMetatype === 'array') {
    const entry = attribute.listEntry ?? attribute.children[0];
    const shape = entry === undefined ? undefined : scalarShape(entry, cluster);
    return shape === undefined ? undefined : { ...shape, list: true };
  }
  return scalarShape(attribute, cluster);
}

function isDisplayable(attribute: Element): boolean {
  const access = attribute.effectiveAccess;
  return (
    access !== undefined &&
    (access.rw ?? '').startsWith('R') &&
    access.readPriv === 'V' &&
    access.fabric === undefined
  );
}

function pascalOwner(datatype: Element): string {
  return datatype.parent?.name ?? '';
}

type PendingCluster = { id: number; cluster: ClusterModel; attributes: [number, Element, Found][] };

function collectRawClusters(): Map<number, ClusterModel> {
  const rawClusters = new Map<number, ClusterModel>();
  for (const child of MatterModel.standard.children) {
    if (child instanceof ClusterModel && child.id !== undefined && !rawClusters.has(child.id)) {
      rawClusters.set(child.id, child);
    }
  }
  return rawClusters;
}

function shapeOf(attribute: Element, cluster: ClusterModel): Found | undefined {
  if (attribute.id === undefined || META_ATTRIBUTES.has(attribute.id) || !isDisplayable(attribute)) {
    return undefined;
  }
  return attribute.id === FEATURE_MAP ? { kind: 'featureMap' } : attributeShape(attribute, cluster as unknown as Element);
}

function registerOwner(owners: Map<string, Element[]>, owner: Element): void {
  const known = owners.get(owner.name) ?? [];
  if (!known.includes(owner)) {
    known.push(owner);
  }
  owners.set(owner.name, known);
}

function collectPending(rawClusters: Map<number, ClusterModel>, owners: Map<string, Element[]>): PendingCluster[] {
  const pending: PendingCluster[] = [];
  for (const [id, cluster] of [...rawClusters].sort((a, b) => a[0] - b[0])) {
    if (EXCLUDED_CLUSTERS.includes(id)) {
      continue;
    }
    const attributes: [number, Element, Found][] = [];
    for (const attribute of cluster.attributes as unknown as Element[]) {
      const shape = shapeOf(attribute, cluster);
      if (shape === undefined) {
        continue;
      }
      if (shape.owner !== undefined) {
        registerOwner(owners, shape.owner);
      }
      attributes.push([attribute.id!, attribute, shape]);
    }
    pending.push({ id, cluster, attributes });
  }
  return pending;
}

function nameOwners(
  owners: Map<string, Element[]>,
): { refs: Map<Element, string>; enums: ModelTable['enums']; bitmaps: ModelTable['bitmaps'] } {
  const refs = new Map<Element, string>();
  const enums: ModelTable['enums'] = {};
  const bitmaps: ModelTable['bitmaps'] = {};
  for (const [name, elements] of [...owners].sort((a, b) => a[0].localeCompare(b[0]))) {
    const distinct = new Set(elements.map(element => JSON.stringify(element.effectiveMetatype === 'enum' ? enumOf(element) : bitsOf(element))));
    for (const element of elements) {
      const key = distinct.size === 1 ? name : `${pascalOwner(element)}.${name}`;
      refs.set(element, key);
      if (element.effectiveMetatype === 'enum') {
        enums[key] = enumOf(element);
      } else {
        bitmaps[key] = bitsOf(element);
      }
    }
  }
  return { refs, enums, bitmaps };
}

function tableAttribute(attribute: Element, shape: Found, refs: Map<Element, string>): TableAttribute {
  const entry: TableAttribute = { name: attribute.name, kind: shape.kind };
  if (shape.list) {
    entry.list = true;
  }
  if (shape.owner !== undefined) {
    entry.ref = refs.get(shape.owner)!;
  }
  if (shape.unit !== undefined) {
    entry.unit = shape.unit;
  }
  if (shape.div !== undefined) {
    entry.div = shape.div;
  }
  if (shape.format !== undefined) {
    entry.format = shape.format;
  }
  return entry;
}

function featureNames(cluster: ClusterModel): Record<string, string> {
  const features: Record<string, string> = {};
  for (const feature of cluster.features as unknown as Element[]) {
    const bit = bitIndex(feature.constraint?.value);
    if (bit !== undefined) {
      features[String(bit)] = feature.title ?? feature.name;
    }
  }
  return features;
}

function tableCluster({ cluster, attributes }: PendingCluster, refs: Map<Element, string>): TableCluster {
  const entries: Record<string, TableAttribute> = {};
  for (const [attributeId, attribute, shape] of attributes) {
    entries[String(attributeId)] = tableAttribute(attribute, shape, refs);
  }
  const features = featureNames(cluster);
  const entry: TableCluster = { name: cluster.name, attributes: entries };
  if (Object.keys(features).length > 0) {
    entry.features = features;
  }
  return entry;
}

function collectDevices(): Record<string, string> {
  const devices: Record<string, string> = {};
  for (const child of MatterModel.standard.children as unknown as Element[]) {
    if (child.tag === 'deviceType' && child.id !== undefined && !(String(child.id) in devices)) {
      devices[String(child.id)] = child.name;
    }
  }
  return devices;
}

export function buildModelTable(): ModelTable {
  const owners = new Map<string, Element[]>();
  const pending = collectPending(collectRawClusters(), owners);
  const { refs, enums, bitmaps } = nameOwners(owners);

  const clusters: Record<string, TableCluster> = {};
  for (const entry of pending) {
    clusters[String(entry.id)] = tableCluster(entry, refs);
  }

  applyOverrides(clusters);

  return { devices: collectDevices(), enums, bitmaps, clusters };
}

export function danglingOverrides(clusters: ModelTable['clusters']): string[] {
  const missing: string[] = [];
  for (const override of UNIT_OVERRIDES) {
    for (const name of override.attributes) {
      const found = Object.values(clusters[String(override.cluster)]?.attributes ?? {}).some(a => a.name === name);
      if (!found) {
        missing.push(`${override.cluster}/${name}`);
      }
    }
  }
  return missing;
}

function overrideAttribute(attribute: TableAttribute, override: (typeof UNIT_OVERRIDES)[number]): void {
  delete attribute.unit;
  delete attribute.div;
  delete attribute.format;
  if (override.unit !== undefined) {
    attribute.unit = override.unit;
  }
  if (override.div !== undefined) {
    attribute.div = override.div;
  }
  if (override.format !== undefined) {
    attribute.format = override.format;
  }
}

function applyOverrides(clusters: Record<string, TableCluster>): void {
  for (const override of UNIT_OVERRIDES) {
    const cluster = clusters[String(override.cluster)];
    for (const attribute of Object.values(cluster?.attributes ?? {})) {
      if (override.attributes.includes(attribute.name)) {
        overrideAttribute(attribute, override);
      }
    }
  }
}

function isPlain(value: unknown): boolean {
  return value === null || typeof value !== 'object';
}

function renderArray(value: unknown[], indent: string): string {
  if (value.length === 0) {
    return '[]';
  }
  const inner = `${indent}  `;
  return `[\n${value.map(item => inner + renderValue(item, inner)).join(',\n')}\n${indent}]`;
}

function renderObject(value: Record<string, unknown>, indent: string): string {
  const entries = Object.entries(value);
  if (entries.length === 0) {
    return '{}';
  }
  if (entries.length <= 6 && entries.every(([, item]) => isPlain(item))) {
    const fields = entries.map(([key, item]) => [JSON.stringify(key), JSON.stringify(item)].join(': '));
    return `{ ${fields.join(', ')} }`;
  }
  const inner = `${indent}  `;
  const fields = entries.map(([key, item]) => inner + JSON.stringify(key) + ': ' + renderValue(item, inner));
  return `{\n${fields.join(',\n')}\n${indent}}`;
}

function renderValue(value: unknown, indent: string): string {
  if (isPlain(value)) {
    return JSON.stringify(value);
  }
  if (Array.isArray(value)) {
    return renderArray(value, indent);
  }
  return renderObject(value as Record<string, unknown>, indent);
}

export function serializeModelTable(table: ModelTable): string {
  return `${renderValue(table, '')}\n`;
}
