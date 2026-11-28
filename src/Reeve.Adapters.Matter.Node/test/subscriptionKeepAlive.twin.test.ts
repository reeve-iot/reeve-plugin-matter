import { describe, expect, it } from 'vitest';

import { buildSubscriptionKeepAlivePayload } from '../src/session/handlers/clusterSubscribe.js';
import { pinCases } from './support/wireFixtures.js';

const CORRELATION = '00000000-0000-4000-8000-000000000001';
const AT = '2026-08-16T09:00:00.000Z';

describe('the matterSubscriptionKeepAlive payload the C# record is tested against', () => {
  pinCases('subscription-keep-alive', {
    keepAlive: () => buildSubscriptionKeepAlivePayload(CORRELATION, 5, 0x1122334455667788n, 1, 0x0006, AT),
  });

  it('keeps nodeId a bigint, which is what reaches the wire intact', () => {
    expect(typeof buildSubscriptionKeepAlivePayload(CORRELATION, 5, 1n, 1, 0x0006, AT)['nodeId']).toBe('bigint');
  });
});
