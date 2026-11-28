import { VendorId } from '@matter/main';
import { SoftwareUpdateManager } from '@matter/node/behaviors/system/software-update';
import type { PeerAddress } from '@matter/protocol';
import type { AdapterCommand } from '@reeve-iot/workload-client';
import { describe, expect, it } from 'vitest';

import { MatterPeerUnknownError } from '../src/matter/errors.js';
import type { OtaFacade } from '../src/matter/softwareUpdate.js';
import { HandlerErrorCode } from '../src/session/handlers/common.js';
import {
  OtaErrorCode,
  createOtaAvailableHandler,
  createOtaCancelHandler,
  createOtaCheckHandler,
  createOtaStartHandler,
  createOtaStatusHandler,
} from '../src/session/handlers/ota.js';

const CORRELATION_ID = '00000001-0000-4000-8000-000000000001';

function command(payload: Record<string, unknown>): AdapterCommand {
  return {
    commandKind: 'matter.ota.test',
    correlationId: CORRELATION_ID,
    payloadJson: JSON.stringify({ correlationId: CORRELATION_ID, ...payload }),
  } as AdapterCommand;
}

function facade(behaviour: Partial<OtaFacade>): () => OtaFacade {
  return () => behaviour as OtaFacade;
}

function probes(overrides: { dcl?: () => Promise<boolean>; freeBytes?: () => Promise<number> } = {}) {
  return {
    reachDcl: overrides.dcl ?? (async () => true),
    freeImageBytes: overrides.freeBytes ?? (async () => 1024 * 1024 * 1024),
    imagePath: () => '/var/lib/probe-images',
  };
}

function signal(): AbortSignal {
  return new AbortController().signal;
}

function payloadOf(response: { payloadJson?: string }): Record<string, unknown> {
  return JSON.parse(response.payloadJson ?? '{}') as Record<string, unknown>;
}

describe('matter.ota.available', () => {
  it('answers an empty fabric with an empty list rather than an error', async () => {
    const handler = createOtaAvailableHandler(facade({ availability: async () => [] }));

    const response = await handler(command({}), signal());

    expect(response.success).toBe(true);
    expect(payloadOf(response)['updates']).toEqual([]);
  });

  it('asks about one node when the request named one', async () => {
    const asked: (bigint | undefined)[] = [];
    const handler = createOtaAvailableHandler(
      facade({
        availability: async nodeId => {
          asked.push(nodeId);
          return [];
        },
      }),
    );

    await handler(command({ nodeId: '1234605616436508552' }), signal());
    await handler(command({}), signal());

    expect(asked, 'a named node filters; an absent one asks about the fabric').toEqual([
      1234605616436508552n,
      undefined,
    ]);
  });

  it('carries every known update through to the wire', async () => {
    const handler = createOtaAvailableHandler(
      facade({
        availability: async () => [
          {
            nodeId: 7n,
            currentSoftwareVersion: 1,
            availableSoftwareVersion: 2,
            availableSoftwareVersionString: '1.0.2.0',
            imageSizeBytes: 640_000,
          },
        ],
      }),
    );

    const updates = payloadOf(await handler(command({}), signal()))['updates'] as Record<string, unknown>[];

    expect(updates).toHaveLength(1);
    expect(updates[0]?.['availableSoftwareVersion']).toBe(2);
    expect(updates[0]?.['imageSizeBytes']).toBe(640_000);
  });

  it('refuses a request the adapter cannot parse', async () => {
    const handler = createOtaAvailableHandler(facade({ availability: async () => [] }));
    const response = await handler(
      {
        commandKind: 'matter.ota.available',
        correlationId: CORRELATION_ID,
        payloadJson: '{ not json',
      } as AdapterCommand,
      signal(),
    );

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(HandlerErrorCode.InvalidPayload);
  });

  it('reports the controller as not ready rather than as an empty fabric', async () => {
    const handler = createOtaAvailableHandler(() => undefined);
    const response = await handler(command({}), signal());

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(HandlerErrorCode.NotReady);
  });

  it('carries the empty updates array on a failure, because the flow reads it before Success', async () => {
    const thrown = createOtaAvailableHandler(
      facade({
        availability: async () => {
          throw new Error('the map could not be read');
        },
      }),
    );

    expect(payloadOf(await thrown(command({}), signal()))['updates']).toEqual([]);
    expect(payloadOf(await createOtaAvailableHandler(() => undefined)(command({}), signal()))['updates'])
      .toEqual([]);
  });
});

describe('matter.ota.check', () => {
  it('names an unreachable ledger instead of reporting no update', async () => {
    const handler = createOtaCheckHandler(
      facade({ check: async () => undefined }),
      probes({ dcl: async () => false }),
    );

    const response = await handler(command({ nodeId: 7 }), signal());

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(OtaErrorCode.DclUnreachable);
  });

  it('names a full image volume instead of reporting no update', async () => {
    const handler = createOtaCheckHandler(
      facade({ check: async () => undefined }),
      probes({ freeBytes: async () => 1024 }),
    );

    const response = await handler(command({ nodeId: 7 }), signal());

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(OtaErrorCode.StorageFull);
    expect(response.errorMessage, 'the operator fixes this on the volume named by the probe')
      .toContain(probes().imagePath());
  });

  it('still offers an image already on the volume when the ledger cannot be reached', async () => {
    const handler = createOtaCheckHandler(
      facade({
        check: async () => ({ nodeId: 7n, currentSoftwareVersion: 1, availableSoftwareVersion: 2 }),
      }),
      probes({ dcl: async () => false }),
    );

    const response = await handler(command({ nodeId: 7 }), signal());

    expect(response.success).toBe(true);
    expect(payloadOf(response)['updateAvailable']).toBe(true);
  });

  it('answers plainly when a probe itself fails, rather than inventing a reason', async () => {
    const handler = createOtaCheckHandler(
      facade({ check: async () => undefined }),
      probes({
        freeBytes: async () => {
          throw new Error('ENOENT: no such file or directory, statfs');
        },
      }),
    );

    const response = await handler(command({ nodeId: 7 }), signal());

    expect(response.success).toBe(true);
    expect(payloadOf(response)['updateAvailable']).toBe(false);
  });

  it('reports a node the controller does not know', async () => {
    const handler = createOtaCheckHandler(
      facade({
        check: async () => {
          throw new MatterPeerUnknownError(7n);
        },
      }),
      probes(),
    );

    const response = await handler(command({ nodeId: 7 }), signal());

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(HandlerErrorCode.UnknownNode);
  });

  it('says an update is available when the check found one', async () => {
    const handler = createOtaCheckHandler(
      facade({
        check: async () => ({ nodeId: 7n, currentSoftwareVersion: 1, availableSoftwareVersion: 2 }),
      }),
      probes(),
    );

    const payload = payloadOf(await handler(command({ nodeId: 7 }), signal()));

    expect(payload['updateAvailable']).toBe(true);
    expect((payload['update'] as Record<string, unknown>)['availableSoftwareVersion']).toBe(2);
  });

  it('says so plainly when the ledger answered and had nothing', async () => {
    const handler = createOtaCheckHandler(facade({ check: async () => undefined }), probes());

    const payload = payloadOf(await handler(command({ nodeId: 7 }), signal()));

    expect(payload['success']).toBe(true);
    expect(payload['updateAvailable']).toBe(false);
  });

  it('gives up on its own deadline while the query keeps running', async () => {
    const handler = createOtaCheckHandler(
      facade({ check: () => new Promise(() => undefined) }),
      probes(),
    );

    const response = await handler(command({ nodeId: 7, timeoutSeconds: 0 }), signal());

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(OtaErrorCode.Timeout);
  });
});

describe('matter.ota.start', () => {
  it('succeeds when the announcement went out', async () => {
    const handler = createOtaStartHandler(facade({ start: async () => 'started' }));
    const response = await handler(command({ nodeId: 7, targetSoftwareVersion: 2 }), signal());
    expect(response.success).toBe(true);
  });

  it('carries the node and the confirmed version through unchanged', async () => {
    const asked: { nodeId: bigint; version: number }[] = [];
    const handler = createOtaStartHandler(
      facade({
        start: async (nodeId, version) => {
          asked.push({ nodeId, version });
          return 'started';
        },
      }),
    );

    await handler(command({ nodeId: '1234605616436508552', targetSoftwareVersion: 41 }), signal());

    expect(asked).toEqual([{ nodeId: 1234605616436508552n, version: 41 }]);
  });

  it('names a node that cannot take an update, rather than reporting it as queued', async () => {
    const handler = createOtaStartHandler(facade({ start: async () => 'not_applicable' }));

    const response = await handler(command({ nodeId: 7, targetSoftwareVersion: 2 }), signal());

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(OtaErrorCode.NotApplicable);
  });

  it('succeeds when the update was queued behind another transfer', async () => {
    const handler = createOtaStartHandler(facade({ start: async () => 'queued' }));
    const response = await handler(command({ nodeId: 7, targetSoftwareVersion: 2 }), signal());
    expect(response.success).toBe(true);
  });

  it('tells the caller the node is already updating', async () => {
    const handler = createOtaStartHandler(facade({ start: async () => 'already_in_progress' }));

    const response = await handler(command({ nodeId: 7, targetSoftwareVersion: 2 }), signal());

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(OtaErrorCode.AlreadyInProgress);
  });

  it('refuses a start with no target version, rather than picking one', async () => {
    const handler = createOtaStartHandler(facade({ start: async () => 'started' }));
    const response = await handler(command({ nodeId: 7 }), signal());
    expect(response.errorCode).toBe(HandlerErrorCode.InvalidPayload);
  });

  it('classifies the refusal matter.js itself throws when it declines to queue a node', async () => {
    const manager = { internal: { updateQueue: [] }, addUpdateConsent: async () => false };
    const forceUpdate = SoftwareUpdateManager.prototype.forceUpdate as (
      this: typeof manager,
      address: PeerAddress,
      target: SoftwareUpdateManager.UpdateTarget,
    ) => Promise<void>;
    const handler = createOtaStartHandler(
      facade({
        start: async () => {
          await forceUpdate.call(manager, { fabricIndex: 1, nodeId: 7 } as unknown as PeerAddress, {
            vendorId: VendorId(0xfff1), productId: 1, targetSoftwareVersion: 2,
          });
          return 'started';
        },
      }),
    );

    const response = await handler(command({ nodeId: 7, targetSoftwareVersion: 2 }), signal());

    expect(response.errorCode).toBe(OtaErrorCode.NotApplicable);
  });
});

describe('matter.ota.status', () => {
  it('carries the queue and the outcomes in one answer', async () => {
    const handler = createOtaStatusHandler(
      facade({
        status: async () => ({
          nodes: [{ nodeId: 7n, status: 'in-progress', phase: 'Downloading', transferredBytes: 1024 }],
          outcomes: [{ nodeId: 8n, outcome: 'done', completedUtc: '2026-09-02T00:00:00.000Z' }],
        }),
      }),
    );

    const payload = payloadOf(await handler(command({}), signal()));

    expect((payload['nodes'] as unknown[])).toHaveLength(1);
    expect((payload['outcomes'] as Record<string, unknown>[])[0]?.['outcome']).toBe('done');
  });

  it('asks about one node when the request named one', async () => {
    const asked: (bigint | undefined)[] = [];
    const handler = createOtaStatusHandler(
      facade({
        status: async nodeId => {
          asked.push(nodeId);
          return { nodes: [], outcomes: [] };
        },
      }),
    );

    await handler(command({ nodeId: '1234605616436508552' }), signal());
    await handler(command({}), signal());

    expect(asked).toEqual([1234605616436508552n, undefined]);
  });

  it('answers an idle adapter with two empty lists', async () => {
    const handler = createOtaStatusHandler(facade({ status: async () => ({ nodes: [], outcomes: [] }) }));

    const payload = payloadOf(await handler(command({}), signal()));

    expect(payload['nodes']).toEqual([]);
    expect(payload['outcomes']).toEqual([]);
  });

  it('carries both empty lists on a failure too, since the polling step reads them either way', async () => {
    const thrown = createOtaStatusHandler(
      facade({
        status: async () => {
          throw new Error('the queue could not be read');
        },
      }),
    );

    const failed = payloadOf(await thrown(command({}), signal()));
    expect(failed['success']).toBe(false);
    expect(failed['nodes']).toEqual([]);
    expect(failed['outcomes']).toEqual([]);

    const notReady = payloadOf(await createOtaStatusHandler(() => undefined)(command({}), signal()));
    expect(notReady['nodes']).toEqual([]);
    expect(notReady['outcomes']).toEqual([]);
  });
});

describe('matter.ota.cancel', () => {
  it('reports a cancel that took effect', async () => {
    const handler = createOtaCancelHandler(facade({ cancel: async () => 'cancelled' }));

    const payload = payloadOf(await handler(command({ nodeId: 7 }), signal()));

    expect(payload['success']).toBe(true);
    expect(payload['result']).toBe('cancelled');
  });

  it('succeeds with nothing_to_cancel rather than failing on an idle node', async () => {
    const handler = createOtaCancelHandler(facade({ cancel: async () => 'nothing_to_cancel' }));

    const response = await handler(command({ nodeId: 7 }), signal());

    expect(response.success).toBe(true);
    expect(payloadOf(response)['result']).toBe('nothing_to_cancel');
  });

  it('says the device will flash anyway once it has started applying', async () => {
    const handler = createOtaCancelHandler(facade({ cancel: async () => 'too_late' }));

    const response = await handler(command({ nodeId: 7 }), signal());

    expect(response.success).toBe(true);
    expect(payloadOf(response)['result']).toBe('too_late');
  });

  it('reports a node the controller does not know', async () => {
    const handler = createOtaCancelHandler(
      facade({
        cancel: async () => {
          throw new MatterPeerUnknownError(7n);
        },
      }),
    );

    const response = await handler(command({ nodeId: 7 }), signal());

    expect(response.errorCode).toBe(HandlerErrorCode.UnknownNode);
  });
});
