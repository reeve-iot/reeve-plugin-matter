import { MatterModel } from '@matter/model';
import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { MatterUnmodelledElementError, encoding } from '../src/matter/modelElement.js';
import { schemaForCommand } from '../src/matter/valueToTlv.js';
import { unloadVendorClusters } from '../src/matter/vendorModel.js';
import { createVendorSchemaLoadHandler } from '../src/session/handlers/vendorSchemaLoad.js';

const CID = '11111111-2222-3333-4444-555555555555';
const ACME_EFFECTS = 0xfff1fc10;
const BROKEN = 0xfff1fc11;
const ACME_LIGHTS = 0xfff1fc12;
const SET_SPEED = 0xfff10001;
const signal = new AbortController().signal;

type LogFn = (level: 'info' | 'warn' | 'error', message: string, fields?: Record<string, unknown>) => void;

function command(payload: unknown): AdapterCommand {
  return {
    commandKind: 'matter.vendor-schema.load',
    correlationId: CID,
    payloadJson: JSON.stringify(payload),
  } as AdapterCommand;
}

const valid = (id: number, name: string): Record<string, unknown> => ({
  id,
  name,
  attributes: [],
  commands: [
    {
      id: SET_SPEED,
      name: 'SetSpeed',
      direction: 'request',
      fields: [{ id: 0, name: 'Speed', type: { base: 'uint8' }, optional: false, nullable: false }],
    },
  ],
  structs: [],
});
const invalid = (id: number, name: string): Record<string, unknown> => ({
  id,
  name,
  attributes: [],
  commands: [],
  structs: [{ name: 'S', fields: [{ id: 0, name: 'X', type: { base: 'nope' }, optional: false, nullable: false }] }],
});
const schemaOf = (schemaHash: string, clusters: unknown[]): Record<string, unknown> => ({
  correlationId: CID,
  schemaHash,
  clusters,
});

const schema = schemaOf('h1', [valid(ACME_EFFECTS, 'AcmeEffects'), invalid(BROKEN, 'Broken')]);

async function load(payload: unknown, log?: LogFn): Promise<AdapterCommandResponse> {
  return await createVendorSchemaLoadHandler(log)(command(payload), signal);
}

const clustersOf = (response: AdapterCommandResponse): unknown =>
  (JSON.parse(response.payloadJson!) as Record<string, unknown>)['clusters'];

afterEach(() => {
  vi.restoreAllMocks();
  unloadVendorClusters();
});

describe('matter.vendor-schema.load', () => {
  it('loads the schema and answers per cluster, naming where a cluster failed', async () => {
    const response = await load(schema);

    expect(response.success).toBe(true);
    expect((JSON.parse(response.payloadJson!) as Record<string, unknown>)['schemaHash']).toBe('h1');
    expect(clustersOf(response)).toEqual([
      { id: ACME_EFFECTS, status: 'loaded' },
      {
        id: BROKEN,
        status: 'error',
        message: expect.stringContaining('unknown type "nope"') as unknown,
      },
    ]);
    expect(clustersOf(response)).toContainEqual(
      expect.objectContaining({ message: expect.stringContaining('Broken (0xfff1fc11)') as unknown }),
    );
    expect(() => schemaForCommand(ACME_EFFECTS, SET_SPEED)).not.toThrow();
  });

  it('refuses a payload with a key the contract does not name, says where, and keeps the loaded schema', async () => {
    await load(schema);

    const response = await load({ ...schema, schemaHash: 'h2', extra: 1 });

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('invalid_payload');
    expect(response.errorMessage).toContain('unknown key "extra"');
    expect(() => schemaForCommand(ACME_EFFECTS, SET_SPEED)).not.toThrow();
  });
});

describe('each load replaces the one before', () => {
  it('drops a cluster the next schema leaves out, and keeps the one still in it', async () => {
    await load(schemaOf('h1', [valid(ACME_EFFECTS, 'AcmeEffects'), valid(ACME_LIGHTS, 'AcmeLights')]));

    await load(schemaOf('h2', [valid(ACME_LIGHTS, 'AcmeLights')]));

    expect(() => schemaForCommand(ACME_EFFECTS, SET_SPEED)).toThrow(MatterUnmodelledElementError);
    expect(() => schemaForCommand(ACME_LIGHTS, SET_SPEED)).not.toThrow();
  });

  it('drops a cluster the next schema makes invalid', async () => {
    await load(schemaOf('h1', [valid(ACME_EFFECTS, 'AcmeEffects'), valid(ACME_LIGHTS, 'AcmeLights')]));

    const response = await load(schemaOf('h2', [invalid(ACME_EFFECTS, 'AcmeEffects'), valid(ACME_LIGHTS, 'AcmeLights')]));

    expect(clustersOf(response)).toEqual([
      expect.objectContaining({ id: ACME_EFFECTS, status: 'error' }),
      { id: ACME_LIGHTS, status: 'loaded' },
    ]);
    expect(() => schemaForCommand(ACME_EFFECTS, SET_SPEED)).toThrow(MatterUnmodelledElementError);
    expect(() => schemaForCommand(ACME_LIGHTS, SET_SPEED)).not.toThrow();
  });
});

describe('a repeated load', () => {
  it('answers the statuses of the load it repeats without rebuilding the model', async () => {
    const first = await load(schema);
    const model = encoding().model;
    const withClusters = vi.spyOn(MatterModel.prototype, 'withClusters');

    const second = await load(schema);

    expect(second.success).toBe(true);
    expect(clustersOf(second)).toEqual(clustersOf(first));
    expect(withClusters).not.toHaveBeenCalled();
    expect(encoding().model).toBe(model);
  });

  it('rebuilds when the hash differs', async () => {
    await load(schema);
    const model = encoding().model;
    const withClusters = vi.spyOn(MatterModel.prototype, 'withClusters');

    await load({ ...schema, schemaHash: 'h2' });

    expect(withClusters).toHaveBeenCalled();
    expect(encoding().model).not.toBe(model);
  });
});

describe('what a load logs', () => {
  it('warns once per refused cluster and writes one info line with the counts', async () => {
    const log = vi.fn<LogFn>();

    await load(schema, log);

    expect(log.mock.calls.filter(([level]) => level === 'warn')).toEqual([
      [
        'warn',
        expect.any(String),
        { clusterId: BROKEN, message: expect.stringContaining('unknown type "nope"') as unknown, schemaHash: 'h1' },
      ],
    ]);
    expect(log.mock.calls.filter(([level]) => level === 'info')).toEqual([
      ['info', expect.any(String), { schemaHash: 'h1', loaded: 1, errored: 1 }],
    ]);
  });

  it('logs nothing for a load that repeats the loaded schema', async () => {
    await load(schema);
    const log = vi.fn<LogFn>();

    await load(schema, log);

    expect(log).not.toHaveBeenCalled();
  });
});
