import { AbortedError } from '@matter/general';
import { PeerUnreachableError } from '@matter/protocol';
import { describe, expect, it } from 'vitest';

import type { MatterController } from '../src/matter/MatterController.js';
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

  it('answers a read of an unreachable peer with the fixture code, in the envelope and the payload alike', async () => {
    const controller = {
      readCluster: async (): Promise<never> => {
        throw new AbortedError('Operation aborted', { cause: new PeerUnreachableError(90_000 as never) });
      },
    } as unknown as MatterController;
    const handler = createClusterReadHandler(() => controller);
    const command = {
      commandKind: 'matter.cluster.read',
      correlationId: 'frame',
      payloadJson: JSON.stringify({ correlationId: 'c', nodeId: 1, endpointId: 0, clusterId: 40 }),
    };

    const response = await handler(command, new AbortController().signal);

    expect(response.errorCode).toBe(codes['peerUnreachable']);
    expect(JSON.parse(response.payloadJson!).errorCode).toBe(codes['peerUnreachable']);
  });
});
