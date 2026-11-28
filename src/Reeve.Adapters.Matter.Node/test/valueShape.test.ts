import { MatterModel } from '@matter/model';
import { TlvOfModel } from '@matter/types';
import { describe, expect, it } from 'vitest';

import { attributeElement } from '../src/matter/modelElement.js';
import { toNumberedValue } from '../src/matter/valueShape.js';

const model = MatterModel.standard;

function asDecoded(clusterId: number, attributeId: number, wire: unknown): unknown {
  const attribute = model.clusters(clusterId)?.attributes(attributeId);
  const schema = TlvOfModel(attribute as never);
  return schema.decode(schema.encode(wire as never));
}

function reshape(clusterId: number, attributeId: number, value: unknown): unknown {
  return toNumberedValue(attributeElement(clusterId, attributeId), value);
}

describe('valueShape: struct fields come back as decimal field ids', () => {
  it('Descriptor.DeviceTypeList — the read that decides how a device is classified', () => {
    const decoded = asDecoded(0x001d, 0x0000, [{ deviceType: 21, revision: 1 }]);
    expect(decoded).toEqual([{ deviceType: 21, revision: 1 }]);

    expect(reshape(0x001d, 0x0000, decoded)).toEqual([{ '0': 21, '1': 1 }]);
  });

  it('OperationalCredentials.Fabrics — including the 254 fabricIndex tag', () => {
    const decoded = asDecoded(0x003e, 0x0001, [
      {
        rootPublicKey: new Uint8Array(65).fill(4),
        vendorId: 0xfff1,
        fabricId: 0x52454556n,
        nodeId: 112233n,
        label: 'Reeve',
        fabricIndex: 1,
      },
    ]);

    const [entry] = reshape(0x003e, 0x0001, decoded) as Record<string, unknown>[];
    expect(entry!['2']).toBe(0xfff1);
    expect(entry!['3']).toBe(0x52454556n);
    expect(entry!['4']).toBe(112233n);
    expect(entry!['5']).toBe('Reeve');
    expect(entry!['254']).toBe(1);
    expect(entry!['fabricIndex']).toBeUndefined();
  });

  it('ElectricalEnergyMeasurement.CumulativeEnergyImported — a struct that is not a list', () => {
    const decoded = asDecoded(0x0091, 0x0001, { energy: 4200n });
    expect(reshape(0x0091, 0x0001, decoded)).toEqual({ '0': 4200 });
  });

  it('AccessControl.Acl — the entry whose fields live on a referenced type, not inline', () => {
    const decoded = asDecoded(0x001f, 0x0000, [
      { privilege: 5, authMode: 2, subjects: [112233n], targets: null, fabricIndex: 1 },
    ]);

    const [entry] = reshape(0x001f, 0x0000, decoded) as Record<string, unknown>[];
    expect(entry!['1']).toBe(5);
    expect(entry!['2']).toBe(2);
    expect(entry!['3']).toEqual([112233n]);
    expect(entry!['4']).toBeNull();
    expect(entry!['254']).toBe(1);
  });
});

describe('valueShape: bitmaps come back as integers', () => {
  it('reassembles a FeatureMap using matter.js flag names, which are NOT the model names', () => {
    const bits = model.clusters(0x0201)!.attributes(0xfffc)!.children.map(child => child.name);
    expect(bits).toContain('HEAT');
    expect(bits).toContain('COOL');

    const decoded = asDecoded(0x0201, 0xfffc, { heating: true, cooling: true, autoMode: true }) as Record<
      string,
      boolean
    >;
    expect(decoded['heating']).toBe(true);

    expect(reshape(0x0201, 0xfffc, decoded)).toBe(35);
  });

  it('OccupancySensing.Occupancy — a one-bit bitmap the plugin reads as a number', () => {
    expect(reshape(0x0406, 0x0000, asDecoded(0x0406, 0x0000, { occupied: true }))).toBe(1);
    expect(reshape(0x0406, 0x0000, asDecoded(0x0406, 0x0000, { occupied: false }))).toBe(0);
  });
});

describe('valueShape: what it must NOT touch', () => {
  it('passes an unmodelled element through exactly as decoded', () => {
    const value = { somethingVendorSpecific: 7 };
    expect(toNumberedValue(undefined, value)).toBe(value);
    expect(reshape(0x0006, 0xf00d, value)).toBe(value);
  });

  it('leaves scalars, byte strings and nulls alone', () => {
    expect(reshape(0x0006, 0x0000, true)).toBe(true);
    expect(reshape(0x0028, 0x0012, 'AABB')).toBe('AABB');
    expect(reshape(0x0006, 0x4003, null)).toBeNull();
    const bytes = new Uint8Array([1, 2]);
    expect(reshape(0x0028, 0x0012, bytes)).toBe(bytes);
  });

  it('keeps the NAME of a field the model does not describe rather than dropping it', () => {
    const reshaped = reshape(0x001d, 0x0000, [{ deviceType: 21, revision: 1, vendorExtra: 9 }]) as Record<
      string,
      unknown
    >[];
    expect(reshaped[0]).toEqual({ '0': 21, '1': 1, vendorExtra: 9 });
  });
});
