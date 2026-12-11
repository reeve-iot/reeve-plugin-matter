import { ClusterModel, FieldValue, MatterModel } from '@matter/model';
import { describe, expect, it } from 'vitest';

import { EXCLUDED_CLUSTERS, UNIT_OVERRIDES, buildModelTable, danglingOverrides } from './support/modelTable.js';

const table = buildModelTable();

interface Probe {
  readonly effectiveMetatype?: string;
  readonly effectiveAccess?: { readonly fabric?: string; readonly readPriv?: string };
  readonly listEntry?: Probe;
  readonly children: readonly Probe[];
  readonly id?: number;
  readonly name: string;
}

function modelAttribute(clusterId: number, attributeId: number): Probe | undefined {
  const cluster = MatterModel.standard.clusters(clusterId) as ClusterModel | undefined;
  return (cluster?.attributes as unknown as Probe[] | undefined)?.find(a => a.id === attributeId);
}

function everyEmittedAttribute(): { clusterId: number; attributeId: number; list: boolean }[] {
  return Object.entries(table.clusters).flatMap(([clusterId, cluster]) =>
    Object.entries(cluster.attributes).map(([attributeId, entry]) => ({
      clusterId: Number(clusterId),
      attributeId: Number(attributeId),
      list: entry.list === true,
    })),
  );
}

function scaleProbe(unit: string | undefined) {
  if (unit === '°C') return FieldValue.Celsius(1);
  if (unit === '%') return FieldValue.Percent(1);
  return undefined;
}

function baseTypeNames(clusterId: number, attributeId: number): string[] {
  const element = modelAttribute(clusterId, attributeId) as unknown as { base?: { name: string; base?: unknown } };
  const names: string[] = [];
  for (let at = element.base as { name: string; base?: unknown } | undefined; at !== undefined; at = at.base as typeof at) names.push(at.name);
  return names;
}

describe('model table content', () => {
  it('holds no octet string, struct, list of records or fabric-sensitive attribute', () => {
    const emitted = everyEmittedAttribute();
    expect(emitted.length).toBeGreaterThan(500);

    for (const { clusterId, attributeId, list } of emitted) {
      const attribute = modelAttribute(clusterId, attributeId);
      expect(attribute, `${clusterId}/${attributeId} exists in the model`).toBeDefined();
      const value = list ? (attribute!.listEntry ?? attribute!.children[0]) : attribute;
      expect(['bytes', 'object', 'array', undefined], `${clusterId}/${attributeId} value type`).not.toContain(
        value!.effectiveMetatype,
      );
      expect(attribute!.effectiveAccess?.fabric, `${clusterId}/${attributeId} fabric access`).toBeUndefined();
      expect(attribute!.effectiveAccess?.readPriv, `${clusterId}/${attributeId} read privilege`).toBe('V');
    }
  });

  it('drops access control and group key management entirely', () => {
    for (const id of EXCLUDED_CLUSTERS) {
      expect(table.clusters[String(id)]).toBeUndefined();
    }
  });

  it('keeps the operational-credentials counters but none of its certificates', () => {
    const names = Object.values(table.clusters['62']?.attributes ?? {}).map(a => a.name);
    expect(names).toContain('CommissionedFabrics');
    expect(names).not.toContain('Nocs');
    expect(names).not.toContain('Fabrics');
    expect(names).not.toContain('TrustedRootCertificates');
  });

  it('refers only to enum and bitmap tables it carries', () => {
    for (const cluster of Object.values(table.clusters)) {
      for (const attribute of Object.values(cluster.attributes)) {
        if (attribute.kind === 'enum') expect(table.enums[attribute.ref!]).toBeDefined();
        if (attribute.kind === 'bitmap') expect(table.bitmaps[attribute.ref!]).toBeDefined();
      }
    }
  });

  it('has an override only for attributes that exist in the table', () => {
    expect(UNIT_OVERRIDES.length).toBeGreaterThan(0);
    expect(danglingOverrides(table.clusters)).toEqual([]);
  });

  it('flags a dangling override', () => {
    const without = { ...table.clusters, '1029': { name: 'RelativeHumidityMeasurement', attributes: {} } };
    expect(danglingOverrides(without).length).toBeGreaterThan(0);
  });

  it('applies the humidity override over the bare integer the model gives', () => {
    const humidity = Object.values(table.clusters['1029']!.attributes).find(a => a.name === 'MeasuredValue');
    expect(humidity).toMatchObject({ unit: '%', div: 100 });
  });

  it('scales every temperature and percent attribute the way the model itself converts its values', () => {
    const overridden = new Set(UNIT_OVERRIDES.flatMap(o => o.attributes.map(name => `${o.cluster}/${name}`)));
    let checked = 0;
    for (const [clusterId, cluster] of Object.entries(table.clusters)) {
      for (const [attributeId, entry] of Object.entries(cluster.attributes)) {
        if (entry.div === undefined || overridden.has(`${clusterId}/${entry.name}`)) continue;
        const probe = scaleProbe(entry.unit);
        if (probe === undefined) continue;
        const scaled = baseTypeNames(Number(clusterId), Number(attributeId))
          .map(name => FieldValue.numericValue(probe, name))
          .find(value => value !== undefined);
        expect(entry.div, `${cluster.name}.${entry.name}`).toBe(scaled);
        checked++;
      }
    }
    expect(checked).toBeGreaterThan(50);
  });

  it('reads the tenth-degree thermostat types at one tenth of a degree, not a half', () => {
    const thermostat = table.clusters['513']!.attributes;
    for (const name of ['LocalTemperatureCalibration', 'MinSetpointDeadBand', 'OccupiedSetback', 'UnoccupiedSetbackMax', 'EmergencyHeatDelta']) {
      const entry = Object.values(thermostat).find(a => a.name === name);
      expect(entry, name).toMatchObject({ unit: '°C', div: 10 });
    }
  });

  it('names the bits of the alarm bitmap a derived cluster declares, not the empty one it inherits', () => {
    const state = table.clusters['100']!.attributes['2']!;
    expect(state).toMatchObject({ kind: 'bitmap', ref: 'TemperatureAlarm.AlarmBitmap' });
    expect(table.bitmaps[state.ref!]!.map(b => b.bit)).toEqual([0, 1, 2, 3, 4, 5]);
  });

  it('names the members an attribute declares on itself, not only those of a shared datatype', () => {
    const loop = table.clusters['768']!.attributes['16386']!;
    expect(loop).toMatchObject({ kind: 'enum' });
    expect(table.enums[loop.ref!]).toMatchObject({ '0': 'Inactive', '1': 'Active' });
  });

  it('names the endpoint 0 and application device types', () => {
    expect(table.devices['22']).toBe('RootNode');
    expect(table.devices['769']).toBe('Thermostat');
  });
});
