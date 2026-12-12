import type { ClientNode, ServerNode } from '@matter/main';
import { OtaUpdateStatus, SoftwareUpdateManager } from '@matter/node/behaviors/system/software-update';
import { describe, expect, it, vi } from 'vitest';

import {
  installOtaProvider,
  OtaFacade,
  OtaOutcomeLedger,
  ReeveSoftwareUpdateManager,
  sweepObsoleteUpdates,
  type OtaImageStore,
  type OtaProgress,
  type OtaProviderSeam,
} from '../src/matter/softwareUpdate.js';

function storedImage(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    filename: 'fff1.8000.prod.2',
    vendorId: 0xfff1,
    productId: 0x8000,
    softwareVersion: 2,
    softwareVersionString: '1.0.2',
    mode: 'prod',
    size: 640_000,
    ...overrides,
  } as never;
}

function fakeStore(images: unknown[]): OtaImageStore & { deleted: string[]; finds: unknown[] } {
  const deleted: string[] = [];
  const finds: unknown[] = [];
  return {
    deleted,
    finds,
    find: (async (options: unknown) => {
      finds.push(options);
      return images;
    }) as OtaImageStore['find'],
    delete: (async (options: { filename?: string }) => {
      deleted.push(options.filename!);
      return 1;
    }) as OtaImageStore['delete'],
  };
}

function fakePeer(nodeId: bigint, basicInformation?: Record<string, unknown>): ClientNode {
  return {
    peerAddress: { fabricIndex: 1, nodeId },
    maybeStateOf: () => basicInformation,
    stateOf: () => basicInformation,
  } as unknown as ClientNode;
}

function facadeOver(manager: Record<string, unknown>, peers: ClientNode[], ledger = new OtaOutcomeLedger()) {
  const seam: OtaProviderSeam = {
    withManager: async fn => fn(manager as never),
    peers: () => peers,
  };
  const logged: { level: string; message: string; fields: Record<string, unknown> | undefined }[] = [];
  const log = (level: string, message: string, fields?: Record<string, unknown>) =>
    logged.push({ level, message, fields });
  return { facade: new OtaFacade(seam, ledger, log as never), ledger, logged };
}

describe('the update-check gate', () => {
  it('defers to the stock check when the operator left checking automatic', async () => {
    const stock = vi
      .spyOn(SoftwareUpdateManager.prototype, 'checkForUpdates')
      .mockResolvedValue(undefined as never);
    const manager = Object.create(ReeveSoftwareUpdateManager.prototype) as ReeveSoftwareUpdateManager;
    ReeveSoftwareUpdateManager.settings.checkPolicy = 'automatic';

    await manager.checkForUpdates();

    expect(stock).toHaveBeenCalledOnce();
    stock.mockRestore();
  });

  it('asks the ledger nothing when checking is off, and still collects the garbage', async () => {
    const stock = vi
      .spyOn(SoftwareUpdateManager.prototype, 'checkForUpdates')
      .mockResolvedValue(undefined as never);
    const store = fakeStore([storedImage()]);
    const manager = Object.create(ReeveSoftwareUpdateManager.prototype) as ReeveSoftwareUpdateManager;
    Object.defineProperty(manager, 'internal', { value: { otaService: store } });
    Object.defineProperty(manager, 'state', { value: { allowTestOtaImages: false } });
    Object.assign(manager, {
      otaPeers: () => [fakePeer(1n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 5 })],
    });
    ReeveSoftwareUpdateManager.settings.checkPolicy = 'off';

    await manager.checkForUpdates();

    expect(stock).not.toHaveBeenCalled();
    expect(store.deleted).toEqual(['fff1.8000.prod.2']);
    stock.mockRestore();
    ReeveSoftwareUpdateManager.settings.checkPolicy = 'automatic';
  });
});

describe('the obsolete-image sweep', () => {
  it('deletes an image every node with that product has already outgrown', async () => {
    const store = fakeStore([storedImage({ softwareVersion: 2 })]);

    await sweepObsoleteUpdates({
      peers: [fakePeer(1n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 3 })],
      store,
      allowTestOtaImages: false,
    });

    expect(store.deleted).toEqual(['fff1.8000.prod.2']);
  });

  it('keeps an image a node still needs', async () => {
    const store = fakeStore([storedImage({ softwareVersion: 9 })]);

    await sweepObsoleteUpdates({
      peers: [fakePeer(1n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 3 })],
      store,
      allowTestOtaImages: false,
    });

    expect(store.deleted).toEqual([]);
  });

  it('keeps an image belonging to a product no commissioned node has', async () => {
    const store = fakeStore([storedImage({ vendorId: 0x1234, softwareVersion: 2 })]);

    await sweepObsoleteUpdates({
      peers: [fakePeer(1n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 9 })],
      store,
      allowTestOtaImages: false,
    });

    expect(store.deleted).toEqual([]);
  });

  it('purges a test-mode image while test images are refused, and never a local one', async () => {
    const store = fakeStore([
      storedImage({ filename: 'a.test.9', softwareVersion: 9, mode: 'test' }),
      storedImage({ filename: 'a.local.9', softwareVersion: 9, mode: 'local' }),
    ]);

    await sweepObsoleteUpdates({
      peers: [fakePeer(1n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
      store,
      allowTestOtaImages: false,
    });

    expect(store.deleted).toEqual(['a.test.9']);
  });

  it('leaves a test-mode image alone once test images are allowed', async () => {
    const store = fakeStore([storedImage({ filename: 'a.test.9', softwareVersion: 9, mode: 'test' })]);

    await sweepObsoleteUpdates({
      peers: [fakePeer(1n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
      store,
      allowTestOtaImages: true,
    });

    expect(store.deleted).toEqual([]);
  });
});

describe('the outcome ledger', () => {
  it('reports a finished update with the phase and byte counts it last observed', async () => {
    const ledger = new OtaOutcomeLedger();
    ledger.stage(7n, { phase: OtaUpdateStatus.Applying, transferredBytes: 640_000, totalBytes: 640_000 });

    ledger.finish(7n, 'done');

    const [outcome] = ledger.outcomes(7n);
    expect(outcome?.outcome).toBe('done');
    expect(outcome?.lastPhase).toBe('Applying');
    expect(outcome?.lastTransferredBytes).toBe(640_000);
    expect(outcome?.lastTotalBytes).toBe(640_000);
  });

  it('reads a failure the operator did not ask for as failed', async () => {
    const ledger = new OtaOutcomeLedger();
    ledger.finish(7n, 'failed');
    expect(ledger.outcomes(7n)[0]?.outcome).toBe('failed');
  });

  it('reads the failure a cancel produces as cancelled', async () => {
    const ledger = new OtaOutcomeLedger();
    await ledger.whileCancelling(7n, async () => {
      ledger.finish(7n, 'failed');
    });

    expect(ledger.outcomes(7n)[0]?.outcome).toBe('cancelled');
  });

  it('leaves a second node untouched while the first one is being cancelled', async () => {
    const ledger = new OtaOutcomeLedger();
    await ledger.whileCancelling(7n, async () => {
      ledger.finish(8n, 'failed');
    });

    expect(ledger.outcomes(8n)[0]?.outcome).toBe('failed');
  });

  it('forgets the previous outcome when a new update is started for that node', async () => {
    const ledger = new OtaOutcomeLedger();
    ledger.finish(7n, 'failed');

    ledger.clear(7n);

    expect(ledger.outcomes(7n)).toEqual([]);
  });

  it('answers for the whole fabric when no node is named', async () => {
    const ledger = new OtaOutcomeLedger();
    ledger.finish(7n, 'done');
    ledger.finish(8n, 'failed');

    expect(ledger.outcomes().map(o => o.nodeId).sort()).toEqual([7n, 8n]);
  });
});

describe('what the adapter already knows', () => {
  function managerWithKnownUpdate(extra: Record<string, unknown> = {}) {
    return {
      internal: {
        knownUpdates: new Map([
          [
            { fabricIndex: 1, nodeId: 7n },
            {
              softwareVersion: 2,
              softwareVersionString: '1.0.2.0',
              releaseNotesUrl: 'https://example.invalid/notes',
              source: 'dcl-prod',
              otaFileName: 'fff1.8000.prod.2',
            },
          ],
        ]),
        otaService: { find: async () => [], delete: async () => undefined },
      },
      ...extra,
    };
  }

  it('reports the version the device says it is running, not the one the ledger assumed', async () => {
    const { facade } = facadeOver(
      managerWithKnownUpdate(),
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1, softwareVersionString: '1.0.1.0' })],
    );

    const [update] = await facade.availability();

    expect(update?.currentSoftwareVersion).toBe(1);
    expect(update?.currentSoftwareVersionString).toBe('1.0.1.0');
    expect(update?.availableSoftwareVersion).toBe(2);
  });

  it('drops an offer the device has already outgrown, which nothing else prunes', async () => {
    const { facade } = facadeOver(
      managerWithKnownUpdate(),
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 2 })],
    );

    expect(await facade.availability()).toEqual([]);
  });

  it('drops an offer older than what the device is running', async () => {
    const { facade } = facadeOver(
      managerWithKnownUpdate(),
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 9 })],
    );

    expect(await facade.availability()).toEqual([]);
  });

  it('offers nothing for a node whose running version it cannot read, rather than reading it as zero', async () => {
    const { facade } = facadeOver(managerWithKnownUpdate(), [fakePeer(7n)]);

    expect(await facade.availability()).toEqual([]);
  });

  it('says so where production can read it when a running version is what it could not read', async () => {
    const { facade, logged } = facadeOver(managerWithKnownUpdate(), [fakePeer(7n)]);

    await facade.availability();

    const warning = logged.find(entry => entry.level === 'warn');
    expect(warning, 'an unreadable running version is not the same answer as "already newer"').toBeDefined();
    expect(warning?.fields?.['nodeId']).toBe('7');
  });

  it('refuses the per-node check with a reason instead of answering "nothing newer"', async () => {
    const { facade } = facadeOver(
      managerWithKnownUpdate({ queryUpdates: async () => undefined }),
      [fakePeer(7n)],
    );

    await expect(facade.check(7n)).rejects.toThrow(/cannot read the version/);
  });

  it('still answers "nothing newer" for a device that really is at the offered version', async () => {
    const { facade } = facadeOver(
      managerWithKnownUpdate({ queryUpdates: async () => undefined }),
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 2 })],
    );

    expect(await facade.check(7n)).toBeUndefined();
  });

  it('filters to the node that was asked about', async () => {
    const { facade } = facadeOver(managerWithKnownUpdate(), [fakePeer(7n, { softwareVersion: 1 })]);

    expect(await facade.availability(7n)).toHaveLength(1);
    expect(await facade.availability(8n), 'a node with nothing pending is not invented').toEqual([]);
  });

  it('offers no update that comes from a locally placed image, which a QueryImage would not serve', async () => {
    const manager = managerWithKnownUpdate({ queryUpdates: async () => undefined });
    const [[address, info]] = [...manager.internal.knownUpdates];
    manager.internal.knownUpdates = new Map([[address, { ...info, source: 'local' }]] as never);
    const { facade } = facadeOver(manager, [fakePeer(7n, { softwareVersion: 1 })]);

    expect(await facade.availability(7n)).toEqual([]);
    expect(await facade.check(7n)).toBeUndefined();
  });

  it('leaves the release notes out rather than carrying an empty link', async () => {
    const manager = managerWithKnownUpdate();
    const [[address, info]] = [...manager.internal.knownUpdates];
    const { releaseNotesUrl: _dropped, ...withoutNotes } = info;
    manager.internal.knownUpdates = new Map([[address, withoutNotes]] as never);
    const { facade } = facadeOver(manager, [fakePeer(7n, { softwareVersion: 1 })]);

    expect((await facade.availability())[0]?.releaseNotesUrl).toBeUndefined();
  });

  it('asks the ledger about the named peer and then answers from what that left behind', async () => {
    const asked: unknown[] = [];
    const { facade } = facadeOver(
      managerWithKnownUpdate({
        queryUpdates: async (options: Record<string, unknown>) => {
          asked.push(options);
        },
      }),
      [fakePeer(7n, { softwareVersion: 1 })],
    );

    const found = await facade.check(7n);

    expect(asked, 'stored images are part of the answer, so the query must include them')
      .toEqual([{ peerToCheck: expect.anything(), includeStoredUpdates: true }]);
    expect(found?.availableSoftwareVersion).toBe(2);
  });
});

describe('watching an update move', () => {
  function managerWatching(queue: Record<string, unknown>[]) {
    const manager = Object.create(ReeveSoftwareUpdateManager.prototype) as ReeveSoftwareUpdateManager;
    Object.defineProperty(manager, 'queuedUpdates', { value: queue });
    return manager;
  }

  it('mirrors the phase and the byte counters out of the queue entry', async () => {
    const seen: OtaProgress[] = [];
    const manager = managerWatching([
      {
        peerAddress: { fabricIndex: 1, nodeId: 7n },
        lastProgressStatus: OtaUpdateStatus.Downloading,
        bdxTransferredBytes: 2048,
        bdxDataLength: 4096,
      },
    ]);
    ReeveSoftwareUpdateManager.settings.observeProgress = (_address, progress) => seen.push(progress);
    const stock = vi
      .spyOn(SoftwareUpdateManager.prototype, 'onOtaStatusChange')
      .mockReturnValue(undefined as never);

    manager.onOtaStatusChange({ fabricIndex: 1, nodeId: 7n } as never, OtaUpdateStatus.Downloading);

    expect(seen).toEqual([
      { phase: OtaUpdateStatus.Downloading, transferredBytes: 2048, totalBytes: 4096 },
    ]);
    expect(stock, 'the stock handling still has to run').toHaveBeenCalledOnce();
    stock.mockRestore();
    ReeveSoftwareUpdateManager.settings.observeProgress = undefined;
  });

  it('reports the phase an update ENDED in, which the terminal status itself does not carry', async () => {
    const seen: OtaProgress[] = [];
    const manager = managerWatching([
      {
        peerAddress: { fabricIndex: 1, nodeId: 7n },
        lastProgressStatus: OtaUpdateStatus.Applying,
      },
    ]);
    ReeveSoftwareUpdateManager.settings.observeProgress = (_address, progress) => seen.push(progress);
    const stock = vi
      .spyOn(SoftwareUpdateManager.prototype, 'onOtaStatusChange')
      .mockReturnValue(undefined as never);

    manager.onOtaStatusChange({ fabricIndex: 1, nodeId: 7n } as never, OtaUpdateStatus.Done);

    expect(seen[0]?.phase).toBe(OtaUpdateStatus.Applying);
    stock.mockRestore();
    ReeveSoftwareUpdateManager.settings.observeProgress = undefined;
  });
});

describe('starting an update', () => {
  it('queues behind a transfer that is already running for another node', async () => {
    const consents: unknown[] = [];
    const forced: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [{ peerAddress: { fabricIndex: 1, nodeId: 8n }, status: 'in-progress' }],
        addUpdateConsent: async (...args: unknown[]) => {
          consents.push(args);
          return true;
        },
        forceUpdate: async (...args: unknown[]) => {
          forced.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 41)).toBe('queued');
    expect(consents, 'the consent carries the version the operator confirmed')
      .toEqual([[{ fabricIndex: 1, nodeId: 7n }, { vendorId: 0xfff1, productId: 0x8000, targetSoftwareVersion: 41 }]]);
    expect(forced).toEqual([]);
  });

  it('reports a node matter.js declines to queue, instead of calling it queued', async () => {
    const { facade } = facadeOver(
      {
        queuedUpdates: [{ peerAddress: { fabricIndex: 1, nodeId: 8n }, status: 'in-progress' }],
        addUpdateConsent: async () => false,
        forceUpdate: async () => undefined,
        removeConsent: async () => undefined,
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 2)).toBe('not_applicable');
  });

  it('withdraws the consent a declined queueing left behind, so nothing installs unattended later', async () => {
    const removed: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [{ peerAddress: { fabricIndex: 1, nodeId: 8n }, status: 'in-progress' }],
        addUpdateConsent: async () => false,
        forceUpdate: async () => undefined,
        removeConsent: async (...args: unknown[]) => {
          removed.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 2)).toBe('not_applicable');
    expect(removed).toEqual([[{ fabricIndex: 1, nodeId: 7n }]]);
  });

  it('withdraws the consent when the announcement itself throws', async () => {
    const removed: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [],
        addUpdateConsent: async () => false,
        forceUpdate: async () => {
          throw new Error('Node at 7 is not currently applicable for OTA updates');
        },
        removeConsent: async (...args: unknown[]) => {
          removed.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    await expect(facade.start(7n, 2)).rejects.toThrow(/not currently applicable/);
    expect(removed, 'the operator saw the failure; nothing may install on that consent later')
      .toEqual([[{ fabricIndex: 1, nodeId: 7n }]]);
  });

  it('queues behind a transfer that has been announced but has not reported progress yet', async () => {
    const forced: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [{ peerAddress: { fabricIndex: 1, nodeId: 8n }, status: 'queued' }],
        addUpdateConsent: async () => true,
        forceUpdate: async (...args: unknown[]) => {
          forced.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 41)).toBe('queued');
    expect(forced).toEqual([]);
  });

  it('announces past a stalled transfer, which is a quarter of an hour with no byte and no status', async () => {
    const forced: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [{ peerAddress: { fabricIndex: 1, nodeId: 8n }, status: 'stalled' }],
        addUpdateConsent: async () => true,
        forceUpdate: async (...args: unknown[]) => {
          forced.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 41)).toBe('started');
    expect(forced).toHaveLength(1);
  });

  it('announces past an entry the stack has already given up on once and re-announced', async () => {
    const forced: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [
          {
            peerAddress: { fabricIndex: 1, nodeId: 8n },
            status: 'in-progress',
            lastProgressStatus: OtaUpdateStatus.Unknown,
          },
        ],
        addUpdateConsent: async () => true,
        forceUpdate: async (...args: unknown[]) => {
          forced.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 41)).toBe('started');
    expect(forced).toHaveLength(1);
  });

  it('queues behind another node whose device is reporting its own progress', async () => {
    const forced: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [
          {
            peerAddress: { fabricIndex: 1, nodeId: 8n },
            status: 'in-progress',
            lastProgressStatus: OtaUpdateStatus.Downloading,
            bdxTransferredBytes: 2048,
          },
        ],
        addUpdateConsent: async () => true,
        forceUpdate: async (...args: unknown[]) => {
          forced.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 41)).toBe('queued');
    expect(forced).toEqual([]);
  });

  it('announces immediately when nothing else is transferring', async () => {
    const forced: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [],
        addUpdateConsent: async () => true,
        forceUpdate: async (...args: unknown[]) => {
          forced.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 41)).toBe('started');
    expect(forced, 'the announcement carries the version the operator confirmed')
      .toEqual([[{ fabricIndex: 1, nodeId: 7n }, { vendorId: 0xfff1, productId: 0x8000, targetSoftwareVersion: 41 }]]);
  });

  it('reports a start for a node already mid-transfer instead of silently doing nothing', async () => {
    const forced: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [{ peerAddress: { fabricIndex: 1, nodeId: 7n }, status: 'in-progress' }],
        addUpdateConsent: async () => true,
        forceUpdate: async (...args: unknown[]) => {
          forced.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 2)).toBe('already_in_progress');
    expect(forced).toEqual([]);
  });

  it('retries a node whose own entry the stack gave up on, instead of calling it mid-transfer forever', async () => {
    const forced: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [
          {
            peerAddress: { fabricIndex: 1, nodeId: 7n },
            status: 'in-progress',
            lastProgressStatus: OtaUpdateStatus.Unknown,
          },
        ],
        addUpdateConsent: async () => true,
        forceUpdate: async (...args: unknown[]) => {
          forced.push(args);
        },
      },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );

    expect(await facade.start(7n, 2)).toBe('started');
    expect(forced).toHaveLength(1);
  });

  it('drops the previous outcome, which the flow would otherwise read as this attempt', async () => {
    const { facade, ledger } = facadeOver(
      { queuedUpdates: [], addUpdateConsent: async () => true, forceUpdate: async () => undefined },
      [fakePeer(7n, { vendorId: 0xfff1, productId: 0x8000, softwareVersion: 1 })],
    );
    ledger.finish(7n, 'failed');

    await facade.start(7n, 2);

    expect(ledger.outcomes(7n)).toEqual([]);
  });

  it('refuses a node this controller has not commissioned', async () => {
    const { facade } = facadeOver({ queuedUpdates: [] }, []);
    await expect(facade.start(7n, 2)).rejects.toThrow(/not a commissioned peer/);
  });
});

describe('the status snapshot', () => {
  it('reports a stalled transfer as stalled, with the time its counters last moved', async () => {
    const lastProgress = 1_700_000_000_000;
    const { facade } = facadeOver(
      {
        queuedUpdates: [
          {
            peerAddress: { fabricIndex: 1, nodeId: 7n },
            status: 'stalled',
            targetSoftwareVersion: 2,
            lastProgressStatus: OtaUpdateStatus.Downloading,
            lastProgressUpdateTime: lastProgress,
          },
        ],
      },
      [fakePeer(7n)],
    );

    const snapshot = await facade.status();

    expect(snapshot.nodes[0]?.status).toBe('stalled');
    expect(snapshot.nodes[0]?.phase).toBe('Downloading');
    expect(snapshot.nodes[0]?.lastProgressUtc).toBe(new Date(lastProgress).toISOString());
    expect(snapshot.outcomes, 'a stall is not a verdict').toEqual([]);
  });

  it('carries the byte counters of a running transfer', async () => {
    const { facade } = facadeOver(
      {
        queuedUpdates: [
          {
            peerAddress: { fabricIndex: 1, nodeId: 7n },
            status: 'in-progress',
            bdxTransferredBytes: 1_024,
            bdxDataLength: 640_000,
          },
        ],
      },
      [fakePeer(7n)],
    );

    const snapshot = await facade.status();

    expect(snapshot.nodes[0]?.transferredBytes).toBe(1_024);
    expect(snapshot.nodes[0]?.totalBytes).toBe(640_000);
  });

  it('answers about one node only when one is named', async () => {
    const { facade } = facadeOver(
      {
        queuedUpdates: [
          { peerAddress: { fabricIndex: 1, nodeId: 7n }, status: 'queued' },
          { peerAddress: { fabricIndex: 1, nodeId: 8n }, status: 'queued' },
        ],
      },
      [fakePeer(7n), fakePeer(8n)],
    );

    const snapshot = await facade.status(8n);

    expect(snapshot.nodes.map(n => n.nodeId)).toEqual([8n]);
  });
});

describe('cancelling an update', () => {
  it('withdraws the consent and reports the cancel', async () => {
    const removed: unknown[] = [];
    const { facade, ledger } = facadeOver(
      {
        queuedUpdates: [
          {
            peerAddress: { fabricIndex: 1, nodeId: 7n },
            status: 'in-progress',
            lastProgressStatus: OtaUpdateStatus.Downloading,
          },
        ],
        removeConsent: async (...args: unknown[]) => {
          removed.push(args);
        },
      },
      [fakePeer(7n)],
    );

    expect(await facade.cancel(7n)).toBe('cancelled');
    expect(removed).toHaveLength(1);
    expect(ledger.outcomes(7n), 'the outcome comes from the event, not from the request').toEqual([]);
  });

  it('says it is too late once the device has started flashing', async () => {
    const { facade } = facadeOver(
      {
        queuedUpdates: [
          {
            peerAddress: { fabricIndex: 1, nodeId: 7n },
            status: 'in-progress',
            lastProgressStatus: OtaUpdateStatus.Applying,
          },
        ],
        removeConsent: async () => undefined,
      },
      [fakePeer(7n)],
    );

    expect(await facade.cancel(7n)).toBe('too_late');
  });

  it('says there was nothing to cancel rather than failing', async () => {
    const removed: unknown[] = [];
    const { facade } = facadeOver(
      {
        queuedUpdates: [],
        hasConsent: () => false,
        removeConsent: async (...args: unknown[]) => {
          removed.push(args);
        },
      },
      [fakePeer(7n)],
    );

    expect(await facade.cancel(7n)).toBe('nothing_to_cancel');
    expect(removed).toEqual([]);
  });
});

describe('installing the provider', () => {
  it('refuses to announce itself to the fabric, and refuses test images', async () => {
    const added: { type: unknown; options: Record<string, Record<string, unknown>> }[] = [];
    const node = {
      add: async (type: unknown, options: Record<string, Record<string, unknown>>) => {
        added.push({ type, options });
        return {
          act: async (fn: (agent: unknown) => unknown) => fn({ get: () => ({}) }),
          eventsOf: () => ({ updateDone: { on: () => undefined }, updateFailed: { on: () => undefined } }),
        };
      },
      peers: [],
    } as unknown as ServerNode;

    await installOtaProvider({ node, checkPolicy: 'automatic', log: () => {} });

    const state = added[0]?.options[SoftwareUpdateManager.id];
    expect(state?.['announceAsDefaultProvider']).toBe(false);
    expect(state?.['allowTestOtaImages']).toBe(false);
  });

  it('carries the check policy the operator chose into the manager class', async () => {
    const node = {
      add: async () => ({
        act: async (fn: (agent: unknown) => unknown) => fn({ get: () => ({}) }),
        eventsOf: () => ({ updateDone: { on: () => undefined }, updateFailed: { on: () => undefined } }),
      }),
      peers: [],
    } as unknown as ServerNode;

    await installOtaProvider({ node, checkPolicy: 'off', log: () => {} });

    expect(ReeveSoftwareUpdateManager.settings.checkPolicy).toBe('off');
    ReeveSoftwareUpdateManager.settings.checkPolicy = 'automatic';
  });
});
