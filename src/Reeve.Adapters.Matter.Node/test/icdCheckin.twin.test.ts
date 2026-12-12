import { describe, expect, it } from 'vitest';

import { buildIcdCheckinPayload } from '../src/protocol/icdCheckinPayload.js';
import { pinCases } from './support/wireFixtures.js';

const AT = '2026-08-12T09:00:00.000Z';

describe('the matterIcdCheckin payload the C# record is tested against', () => {
  pinCases('icd-checkin', {
    checkin: () => buildIcdCheckinPayload({ nodeId: 0x1122334455667788n, icdCounter: 7, subscriptionReestablishing: true }, AT),
  });

  it('keeps the node id a bigint, which is what reaches the wire intact', () => {
    const payload = buildIcdCheckinPayload({ nodeId: 0x1122334455667788n, icdCounter: 9, subscriptionReestablishing: false }, AT);

    expect(typeof payload['nodeId']).toBe('bigint');
    expect(typeof payload['icdCounter']).toBe('number');
  });
});
