import { describe } from 'vitest';

import { createThreadDatasetHandler } from '../src/session/handlers/threadDataset.js';
import type { ThreadDatasetAnswer } from '../src/thread/threadSource.js';
import { fromJson, pinCases } from './support/wireFixtures.js';

const CORRELATION = '00000000-0000-4000-8000-000000000003';
const DATASET = '0e080000000000010000000300000f35060004001fffe0';

async function payloadFor(answer: ThreadDatasetAnswer): Promise<string> {
  const response = await createThreadDatasetHandler({ readDataset: async () => answer })(
    { commandKind: 'matter.thread.get-dataset', correlationId: 'frame', payloadJson: `{"correlationId":"${CORRELATION}"}` },
    new AbortController().signal,
  );
  return response.payloadJson!;
}

describe('the get-dataset response the C# record is tested against', () => {
  pinCases('thread-dataset-response', {
    dataset: () => payloadFor({ kind: 'dataset', operationalDatasetTlv: DATASET, borderAgentId: 'aabb' }),
    notConfigured: () => payloadFor({ kind: 'not-configured' }),
    unavailable: () => payloadFor({ kind: 'unavailable', reason: 'the border router did not answer' }),
  }, text => fromJson(text as string));
});
