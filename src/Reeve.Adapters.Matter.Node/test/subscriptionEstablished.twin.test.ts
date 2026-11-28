import { describe, expect, it } from 'vitest';

import { buildSubscriptionEstablishedPayload } from '../src/session/handlers/clusterSubscribe.js';
import { pinCases } from './support/wireFixtures.js';

const CORRELATION = '00000000-0000-4000-8000-000000000002';
const AT = '2026-08-17T09:00:00.000Z';

describe('the matterSubscriptionEstablished payload the C# record is tested against', () => {
  pinCases('subscription-established', {
    established: () => buildSubscriptionEstablishedPayload(CORRELATION, 5, 0x1122334455667788n, 1, 0x0006, 900, AT),
  });

  it('keeps nodeId a bigint, which is what reaches the wire intact', () => {
    expect(typeof buildSubscriptionEstablishedPayload(CORRELATION, 5, 1n, 1, 0x0006, 900, AT)['nodeId']).toBe('bigint');
  });
});
