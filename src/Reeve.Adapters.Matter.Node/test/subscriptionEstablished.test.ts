import { describe, expect, it } from 'vitest';

import type { MatterController } from '../src/matter/MatterController.js';
import { MatterDataKind } from '../src/protocol/matterSessionFrames.js';
import {
  SubscriptionRegistry,
  createClusterSubscribeHandler,
} from '../src/session/handlers/clusterSubscribe.js';

const CORRELATION = '00000000-0000-4000-8000-000000000003';
const NODE = 0x1122334455667766n;

interface Emitted {
  readonly dataKind: string;
  readonly payload: Record<string, unknown>;
}

function controllerGranting(
  grantedSeconds: number,
  primeWith?: { endpointId: number; clusterId: number; attributeId: number; value: unknown },
): MatterController {
  return {
    holdsNoRoute: () => false,
    subscribeCluster: async (
      _nodeId: bigint,
      _endpointId: number,
      _clusterId: number,
      _attributeIds: readonly number[] | undefined,
      _minFloor: number,
      _maxCeiling: number,
      sinks: { onReport: (r: { endpointId: number; clusterId: number; attributeId: number; value: unknown }) => void },
    ) => {
      if (primeWith !== undefined) sinks.onReport(primeWith);
      return { subscriptionId: 77, maxIntervalSeconds: grantedSeconds, live: () => true, close: async () => undefined };
    },
  } as unknown as MatterController;
}

async function subscribeWith(controller: MatterController): Promise<{
  emitted: Emitted[];
  ackPayload: Record<string, unknown>;
}> {
  const emitted: Emitted[] = [];
  const handler = createClusterSubscribeHandler(
    {
      getController: () => controller,
      emitData: async (payload, dataKind) => {
        emitted.push({ dataKind, payload: payload as Record<string, unknown> });
        return true;
      },
      log: () => undefined,
    },
    new SubscriptionRegistry(),
  );

  const response = await handler(
    {
      commandKind: 'matter.cluster.subscribe',
      correlationId: CORRELATION,
      payloadJson: JSON.stringify({
        correlationId: CORRELATION,
        nodeId: NODE.toString(),
        endpointId: 65535,
        clusterId: 4294967295,
        minIntervalFloorSeconds: 1,
        maxIntervalCeilingSeconds: 300,
        includeEvents: true,
      }),
    } as never,
    new AbortController().signal,
  );

  await new Promise<void>(resolve => setImmediate(resolve));
  await new Promise<void>(resolve => setImmediate(resolve));

  return {
    emitted,
    ackPayload: JSON.parse((response as { payloadJson: string }).payloadJson) as Record<string, unknown>,
  };
}

describe('the subscribe handler reports the interval the publisher granted', () => {
  it('emits an established frame carrying the grant, not the requested ceiling', async () => {
    const { emitted } = await subscribeWith(controllerGranting(900));

    const established = emitted.filter(e => e.dataKind === MatterDataKind.SubscriptionEstablished);
    expect(established).toHaveLength(1);
    expect(established[0]!.payload['grantedMaxIntervalSeconds']).toBe(900);
    expect(established[0]!.payload['nodeId']).toBe(NODE);
    expect(established[0]!.payload['subscriptionId']).toBe(77);
  });

  it('emits it BEFORE the priming reports, by riding a microtask rather than the flush', async () => {
    const { emitted } = await subscribeWith(
      controllerGranting(900, { endpointId: 1, clusterId: 0x0006, attributeId: 0, value: true }),
    );

    expect(emitted.map(e => e.dataKind)).toEqual([
      MatterDataKind.SubscriptionEstablished,
      MatterDataKind.ClusterSubscribeEvent,
    ]);
  });

  it('still answers the ACK it always did', async () => {
    const { ackPayload } = await subscribeWith(controllerGranting(900));

    expect(ackPayload['success']).toBe(true);
    expect(ackPayload['subscriptionId']).toBe(77);
    expect(ackPayload['correlationId']).toBe(CORRELATION);
  });

  it('reports a zero grant as zero rather than inventing one', async () => {
    const { emitted } = await subscribeWith(controllerGranting(0));

    const established = emitted.filter(e => e.dataKind === MatterDataKind.SubscriptionEstablished);
    expect(established).toHaveLength(1);
    expect(established[0]!.payload['grantedMaxIntervalSeconds']).toBe(0);
  });
});
