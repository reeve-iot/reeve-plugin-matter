import { describe, expect, it } from 'vitest';

import { buildClusterEventPayload } from '../src/session/handlers/clusterSubscribe.js';
import { pinCases } from './support/wireFixtures.js';

const AT = '2026-08-12T09:00:00.000Z';
const EVENT = { endpointId: 1, clusterId: 0x0045, eventId: 0, eventNumber: 42n, priority: 1, value: { '0': true } };

describe('the matterClusterEvent payload the C# record is tested against', () => {
  pinCases('cluster-event', {
    full: () => buildClusterEventPayload(0x1122334455667788n, EVENT, 7n, AT),
    withoutPayload: () => buildClusterEventPayload(1n, { ...EVENT, value: undefined }, 1n, AT),
  });

  it('keeps the 64-bit fields as bigints, which is what reaches the wire intact', () => {
    const payload = buildClusterEventPayload(0x1122334455667788n, EVENT, 7n, AT);

    expect(typeof payload['nodeId']).toBe('bigint');
    expect(typeof payload['eventNumber']).toBe('bigint');
    expect(typeof payload['seq']).toBe('bigint');
  });
});
