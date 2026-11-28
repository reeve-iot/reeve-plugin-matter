import { describe, expect, it } from 'vitest';

import { createThreadDatasetHandler } from '../src/session/handlers/threadDataset.js';
import type { ThreadDatasetAnswer } from '../src/thread/threadSource.js';
import { VALID_DATASET } from './support/threadDatasets.js';

const signal = new AbortController().signal;
const ask = (answer: () => Promise<ThreadDatasetAnswer>) =>
  createThreadDatasetHandler({ readDataset: answer })(
    { commandKind: 'matter.thread.get-dataset', correlationId: 'frame', payloadJson: '{"correlationId":"c-1"}' },
    signal,
  );

describe('the get-dataset handler', () => {
  it('answers with the dataset and the border agent id', async () => {
    const response = await ask(async () => ({ kind: 'dataset', operationalDatasetTlv: VALID_DATASET, borderAgentId: 'aabb' }));
    expect(response.success).toBe(true);
    expect(JSON.parse(response.payloadJson!)).toEqual({
      correlationId: 'c-1',
      success: true,
      operationalDatasetTlv: VALID_DATASET,
      borderAgentId: 'aabb',
    });
  });

  it('answers an adapter without Thread as thread_disabled, in the payload the plugin reads', async () => {
    const response = await ask(async () => ({ kind: 'not-configured' }));
    const payload = JSON.parse(response.payloadJson!);
    expect(response.errorCode).toBe('thread_disabled');
    expect(payload.errorCode).toBe('thread_disabled');
    expect(payload.errorMessage).toContain('threadBorderRouterUrl');
    expect(payload.errorMessage).toContain('threadSource');
    expect(payload).not.toHaveProperty('operationalDatasetTlv');
  });

  it('answers an unusable source as tbr_read_failed with its reason', async () => {
    const response = await ask(async () => ({ kind: 'unavailable', reason: 'border router unreachable' }));
    expect(JSON.parse(response.payloadJson!)).toMatchObject({
      success: false,
      errorCode: 'tbr_read_failed',
      errorMessage: 'border router unreachable',
    });
  });

  it('turns a source that throws into tbr_read_failed rather than a handler fault', async () => {
    const response = await ask(async () => {
      throw new Error('boom');
    });
    expect(response.errorCode).toBe('tbr_read_failed');
  });
});
