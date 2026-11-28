import { describe, expect, it, vi } from 'vitest';

import { MatterCommandKind } from '../src/protocol/matterSessionFrames.js';
import { READ_SHARED_DATASET_REQUEST_KEYS, createReadSharedThreadDatasetHandler } from '../src/session/handlers/readSharedThreadDataset.js';
import { SHARING_CODE_OUTCOMES, type SharedDatasetResult } from '../src/thread/sharedDatasetRead.js';
import { expectRequestKeysRead, fromJson, pinCases, wireFixture } from './support/wireFixtures.js';

const CODE = '987654321';
const DATASET = '0e080000000000010000000300000f35060004001fffe0';

const command = (payloadJson: string) => ({
  commandKind: MatterCommandKind.ReadSharedThreadDataset,
  correlationId: 'frame',
  payloadJson,
});
const signal = new AbortController().signal;

describe('matter.thread.read-shared-dataset handler', () => {
  it('passes the code and the named instance to the read, and answers the dataset in the payload', async () => {
    const read = vi.fn(async (): Promise<SharedDatasetResult> => ({ success: true, dataset: DATASET, offers: ['Hall'] }));
    const response = await createReadSharedThreadDatasetHandler(read)(
      command(`{"correlationId":"c","sharingCode":"${CODE}","instanceName":"Hall"}`), signal);
    expect(read).toHaveBeenCalledExactlyOnceWith({ code: CODE, instance: 'Hall', signal });
    expect(response.success).toBe(true);
    expect(JSON.parse(response.payloadJson!)).toEqual({
      correlationId: 'c',
      success: true,
      operationalDatasetTlv: DATASET,
      offers: [{ instanceName: 'Hall' }],
    });
  });

  it.each(['{"correlationId":"c","sharingCode":"123456789"}', '{"correlationId":"c","sharingCode":"123456789","instanceName":null}', '{"correlationId":"c","sharingCode":"123456789","instanceName":""}'])(
    'reads without a named instance for %s', async payloadJson => {
      const read = vi.fn(async (): Promise<SharedDatasetResult> => ({ success: false, errorCode: 'sharing-code-not-offered', offers: [] }));
      await createReadSharedThreadDatasetHandler(read)(command(payloadJson), signal);
      expect(read).toHaveBeenCalledWith({ code: '123456789', instance: undefined, signal });
    });

  it.each(SHARING_CODE_OUTCOMES.map(outcome => outcome))('carries the refusal %s in the envelope and the payload, and never the code', async errorCode => {
    const read = vi.fn(async (): Promise<SharedDatasetResult> => ({ success: false, errorCode, offers: ['Kitchen', 'Hall'] }));
    const response = await createReadSharedThreadDatasetHandler(read)(
      command(`{"correlationId":"c","sharingCode":"${CODE}"}`), signal);
    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(errorCode);
    expect(JSON.parse(response.payloadJson!)).toEqual({
      correlationId: 'c', success: false, errorCode, offers: [{ instanceName: 'Kitchen' }, { instanceName: 'Hall' }],
    });
    expect(JSON.stringify(response)).not.toContain(CODE);
  });

  it.each([
    '{"correlationId":"c"}',
    '{"correlationId":"c","sharingCode":7}',
    '{"sharingCode":"123456789"}',
    '{"correlationId":"c","sharingCode":"123456789","instanceName":4}',
    'not json',
  ])('rejects the malformed payload %s without reading, and without echoing it', async payloadJson => {
    const read = vi.fn();
    const response = await createReadSharedThreadDatasetHandler(read)(command(payloadJson), signal);
    expect(read).not.toHaveBeenCalled();
    expect(response.errorCode).toBe('invalid_payload');
    expect(JSON.stringify(response)).not.toContain('123456789');
  });

  it('never puts the code in a message when the read faults', async () => {
    const read = vi.fn(async () => { throw new Error(`boom ${CODE}`); });
    const response = await createReadSharedThreadDatasetHandler(read)(
      command(`{"correlationId":"c","sharingCode":"${CODE}"}`), signal);
    expect(response.success).toBe(false);
    expect(JSON.stringify(response)).not.toContain(CODE);
  });
});

describe('the matter.thread.read-shared-dataset frames the C# records are tested against', () => {
  const requests = wireFixture('command-requests');
  const asked = (name: string) => command(JSON.stringify(requests[name]));

  it('is sent only keys the handler reads, and every key it reads', () => {
    expectRequestKeysRead([requests['readSharedDataset'], requests['readSharedDatasetAnyHub']], READ_SHARED_DATASET_REQUEST_KEYS);
  });

  it('reads the request the C# record writes, with and without a named instance', async () => {
    const read = vi.fn(async (): Promise<SharedDatasetResult> => ({ success: false, errorCode: 'sharing-code-not-offered', offers: [] }));
    const handler = createReadSharedThreadDatasetHandler(read);

    await handler(asked('readSharedDataset'), signal);
    await handler(asked('readSharedDatasetAnyHub'), signal);

    expect(read.mock.calls).toEqual([[{ code: CODE, instance: 'Hall', signal }], [{ code: CODE, instance: undefined, signal }]]);
  });

  const answer = (result: SharedDatasetResult) => async () =>
    (await createReadSharedThreadDatasetHandler(async () => result)(asked('readSharedDataset'), signal)).payloadJson;
  pinCases('read-shared-dataset-response', {
    readDataset: answer({ success: true, dataset: DATASET, offers: ['Hall'] }),
    refused: answer({ success: false, errorCode: 'sharing-code-rejected', offers: ['Hall'] }),
  }, text => fromJson(text as string));
});

describe('an unparseable request', () => {
  it.each([
    '{"correlationId":"c","sharingCode":"123456789"',
    '{"correlationId":"c","sharingCode":"123456789",}',
    '{"sharingCode":"123456789" "correlationId":"c"}',
    'x123456789',
  ])('is refused without echoing any part of it: %s', async payloadJson => {
    const read = vi.fn(async (): Promise<SharedDatasetResult> => { throw new Error('unreached'); });
    const response = await createReadSharedThreadDatasetHandler(read)(command(payloadJson), signal);
    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('invalid_payload');
    expect(JSON.stringify(response)).not.toContain('123456789');
    expect(read).not.toHaveBeenCalled();
  });
});
