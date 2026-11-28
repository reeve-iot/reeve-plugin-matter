import { describe, expect, it } from 'vitest';

import { createClusterReadHandler } from '../src/session/handlers/clusterRead.js';
import { wireFixture } from './support/wireFixtures.js';

const codes = wireFixture('cluster-read-error-codes') as Record<string, string>;

describe('the cluster.read failure the plugin tells apart', () => {
  it('answers a read before the controller exists with the fixture code, in the envelope and the payload alike', async () => {
    const handler = createClusterReadHandler(() => undefined);
    const command = {
      commandKind: 'matter.cluster.read',
      correlationId: 'frame',
      payloadJson: JSON.stringify({ correlationId: 'c', nodeId: 1, endpointId: 0, clusterId: 40 }),
    };

    const response = await handler(command, new AbortController().signal);

    expect(response.errorCode).toBe(codes['notReady']);
    expect(JSON.parse(response.payloadJson!).errorCode).toBe(codes['notReady']);
  });
});
