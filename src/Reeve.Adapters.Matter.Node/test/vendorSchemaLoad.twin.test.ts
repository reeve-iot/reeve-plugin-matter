import { MatterModel } from '@matter/model';
import { SessionProtocol } from '@reeve-iot/workload-client';
import { describe, expect, it } from 'vitest';

import { VENDOR_BASE_TYPES, VENDOR_RESERVED_TYPE_NAMES, loadVendorClusters } from '../src/matter/vendorModel.js';
import { encodeResponsePayload } from '../src/protocol/matterResponseJson.js';
import {
  MAX_VENDOR_STATUS_MESSAGE_POINTS,
  buildVendorSchemaLoadResponse,
  parseVendorSchemaLoad,
} from '../src/protocol/vendorSchemaJson.js';
import { fromJson, pinCases, wireFixture } from './support/wireFixtures.js';

const HOST_INBOUND_FRAME_CEILING = 1024 * 1024;

const limits = wireFixture('vendor-schema-limits') as { maxSchemaClusters: number; maxStatusMessageChars: number };
const sorted = (values: Iterable<string>): string[] => [...values].sort();

describe('the matter.vendor-schema.load frames the C# records are tested against', () => {
  it('reads every member of the request the C# record writes, and loads its clusters', () => {
    const { request } = wireFixture('vendor-schema-load-request') as { request: { schemaHash: string } };

    const parsed = parseVendorSchemaLoad(request);

    expect(parsed).toEqual(request);
    expect(loadVendorClusters(request.schemaHash, parsed.clusters).statuses.map(c => c.status)).toEqual(['loaded']);
  });

  it('refuses a request carrying a member the contract does not name', () => {
    const { request } = wireFixture('vendor-schema-load-request') as { request: Record<string, unknown> };

    expect(() => parseVendorSchemaLoad({ ...request, renamedField: 1 })).toThrow(/unknown key "renamedField"/);
  });

  pinCases('vendor-schema-load-response', {
    response: () => encodeResponsePayload(buildVendorSchemaLoadResponse(
      '00000000-0000-4000-8000-000000000005',
      'a'.repeat(64),
      [{ id: 4294966272, status: 'loaded' }, { id: 4294966273, status: 'error', message: 'attribute 0: unknown type' }],
    )),
  }, text => fromJson(text as string));
});

describe('the type names the plugin and the adapter agree on', () => {
  const types = wireFixture('vendor-types') as { baseTypes: string[]; reservedTypeNames: string[] };

  it('accepts the fixture base types the plugin maps ZAP types onto', () => {
    expect(sorted(VENDOR_BASE_TYPES)).toEqual(sorted(types.baseTypes));
  });

  it('reserves the fixture type names, which the plugin must refuse as struct names', () => {
    expect(sorted(VENDOR_RESERVED_TYPE_NAMES)).toEqual(sorted(types.reservedTypeNames));
  });

  it('resolves none of the names Object.prototype answers for, so none is reserved', () => {
    for (const name of Object.getOwnPropertyNames(Object.prototype)) {
      expect(permanentDatatypesOf(name), name).toBeUndefined();
      expect(VENDOR_RESERVED_TYPE_NAMES.has(name), name).toBe(false);
    }
  });
});

const permanentDatatypesOf = (name: string): unknown =>
  (MatterModel.standard.permanentDatatypes as unknown as Record<string, unknown>)[name];

describe('the answer to a full schema fits the host inbound frame ceiling', () => {
  const CID = '11111111-2222-3333-4444-555555555555';

  const worst = (points: number): string => '\u0001'.repeat(points);

  function frameBytes(count: number, message: string, clip: boolean): number {
    const statuses = Array.from({ length: count }, (_, i) => ({
      id: 0xfff4fc00 + i,
      status: 'error' as const,
      message,
    }));
    const payloadJson = clip
      ? encodeResponsePayload(buildVendorSchemaLoadResponse(CID, 'a'.repeat(64), statuses))
      : encodeResponsePayload({ correlationId: CID, success: true, schemaHash: 'a'.repeat(64), clusters: statuses });
    const frame = SessionProtocol.createCommandResponse({
      correlationId: CID,
      success: true,
      payloadJson,
      durationMs: 1234.5678,
    });
    return Buffer.byteLength(JSON.stringify(frame), 'utf8');
  }

  it('bounds a rejection to what the plugin keeps of it', () => {
    expect(MAX_VENDOR_STATUS_MESSAGE_POINTS).toBe(limits.maxStatusMessageChars);
  });

  it('stays under half the ceiling at the plugin cluster cap with every cluster refused', () => {
    const cap = limits.maxSchemaClusters;

    expect(frameBytes(cap, worst(MAX_VENDOR_STATUS_MESSAGE_POINTS), true))
      .toBeLessThan(HOST_INBOUND_FRAME_CEILING / 2);
  });

  it('passes the ceiling on the same schema without the clip, which is what the clip is for', () => {
    const cap = limits.maxSchemaClusters;

    expect(frameBytes(cap, worst(4096), false)).toBeGreaterThan(HOST_INBOUND_FRAME_CEILING);
    expect(frameBytes(cap, worst(4096), true)).toBeLessThan(HOST_INBOUND_FRAME_CEILING / 2);
  });
});
