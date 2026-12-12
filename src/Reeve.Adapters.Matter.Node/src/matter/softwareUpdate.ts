import { Node, VendorId, type ClientNode, type ServerNode } from '@matter/main';
import { BasicInformationClient } from '@matter/main/behaviors/basic-information';
import { OtaProviderEndpoint } from '@matter/main/endpoints/ota-provider';
import {
  OtaUpdateStatus,
  SoftwareUpdateManager,
  type SoftwareUpdateInfo,
} from '@matter/node/behaviors/system/software-update';
import type { DclOtaUpdateService, PeerAddress } from '@matter/protocol';

import type { LogSink } from './environment.js';
import { MatterPeerUnknownError } from './errors.js';

export type SoftwareUpdateCheckPolicy = 'automatic' | 'off';

const OTA_PROVIDER_ENDPOINT_ID = 'ota-provider';

export type OtaImageStore = Pick<DclOtaUpdateService, 'find' | 'delete'>;

export interface OtaProgress {
  readonly phase?: OtaUpdateStatus;
  readonly transferredBytes?: number;
  readonly totalBytes?: number;
}

export interface OtaOutcome {
  readonly nodeId: bigint;
  readonly outcome: 'done' | 'failed' | 'cancelled';
  readonly lastPhase?: string;
  readonly lastTransferredBytes?: number;
  readonly lastTotalBytes?: number;
  readonly completedUtc: string;
}

export interface OtaAvailability {
  readonly nodeId: bigint;
  readonly currentSoftwareVersion: number;
  readonly currentSoftwareVersionString?: string;
  readonly availableSoftwareVersion: number;
  readonly availableSoftwareVersionString?: string;
  readonly releaseNotesUrl?: string;
  readonly source?: string;
  readonly imageSizeBytes?: number;
}

export interface OtaNodeStatus {
  readonly nodeId: bigint;
  readonly status: 'queued' | 'in-progress' | 'stalled';
  readonly phase?: string;
  readonly targetSoftwareVersion?: number;
  readonly transferredBytes?: number;
  readonly totalBytes?: number;
  readonly lastProgressUtc?: string;
}

export interface OtaStatusSnapshot {
  readonly nodes: OtaNodeStatus[];
  readonly outcomes: OtaOutcome[];
}

export type OtaStartOutcome = 'started' | 'queued' | 'already_in_progress' | 'not_applicable';

export const OTA_CANCEL_OUTCOMES = ['cancelled', 'too_late', 'nothing_to_cancel'] as const;
export type OtaCancelOutcome = (typeof OTA_CANCEL_OUTCOMES)[number];

export class OtaOutcomeLedger {
  readonly #staged = new Map<bigint, OtaProgress>();
  readonly #outcomes = new Map<bigint, OtaOutcome>();
  readonly #cancelling = new Set<bigint>();

  stage(nodeId: bigint, progress: OtaProgress): void {
    const previous = this.#staged.get(nodeId);
    this.#staged.set(nodeId, {
      ...previous,
      ...(progress.phase === undefined ? {} : { phase: progress.phase }),
      ...(progress.transferredBytes === undefined ? {} : { transferredBytes: progress.transferredBytes }),
      ...(progress.totalBytes === undefined ? {} : { totalBytes: progress.totalBytes }),
    });
  }

  finish(nodeId: bigint, reported: 'done' | 'failed'): void {
    const staged = this.#staged.get(nodeId);
    this.#staged.delete(nodeId);
    const outcome = reported === 'failed' && this.#cancelling.has(nodeId) ? 'cancelled' : reported;
    this.#outcomes.set(nodeId, {
      nodeId,
      outcome,
      ...(staged?.phase === undefined ? {} : { lastPhase: OtaUpdateStatus[staged.phase] }),
      ...(staged?.transferredBytes === undefined
        ? {}
        : { lastTransferredBytes: staged.transferredBytes }),
      ...(staged?.totalBytes === undefined ? {} : { lastTotalBytes: staged.totalBytes }),
      completedUtc: new Date().toISOString(),
    });
  }

  async whileCancelling<R>(nodeId: bigint, cancel: () => Promise<R>): Promise<R> {
    this.#cancelling.add(nodeId);
    try {
      return await cancel();
    } finally {
      this.#cancelling.delete(nodeId);
    }
  }

  clear(nodeId: bigint): void {
    this.#outcomes.delete(nodeId);
    this.#staged.delete(nodeId);
  }

  outcomes(nodeId?: bigint): OtaOutcome[] {
    const all = [...this.#outcomes.values()];
    return nodeId === undefined ? all : all.filter(outcome => outcome.nodeId === nodeId);
  }
}

export interface SweepOptions {
  readonly peers: Iterable<ClientNode>;
  readonly store: OtaImageStore;
  readonly allowTestOtaImages: boolean;
  readonly log?: LogSink;
}

export async function sweepObsoleteUpdates(options: SweepOptions): Promise<string[]> {
  const { peers, store, allowTestOtaImages } = options;

  const lowestVersion = new Map<string, number>();
  for (const peer of peers) {
    const information = peer.maybeStateOf(BasicInformationClient);
    if (information === undefined) {
      continue;
    }
    const key = productKey(information.vendorId, information.productId);
    const known = lowestVersion.get(key);
    if (known === undefined || information.softwareVersion < known) {
      lowestVersion.set(key, information.softwareVersion);
    }
  }

  const deleted: string[] = [];
  for (const image of await store.find({})) {
    if (image.mode === 'local') {
      continue;
    }
    const unofferable = image.mode === 'test' && !allowTestOtaImages;
    const lowest = lowestVersion.get(productKey(image.vendorId, image.productId));
    if (!unofferable && (lowest === undefined || image.softwareVersion > lowest)) {
      continue;
    }
    try {
      await store.delete({ filename: image.filename });
      deleted.push(image.filename);
    } catch (error) {
      options.log?.('warn', 'an obsolete OTA image could not be deleted', {
        filename: image.filename,
        error: String(error),
      });
    }
  }
  return deleted;
}

export class ReeveSoftwareUpdateManager extends SoftwareUpdateManager {
  static readonly settings: {
    checkPolicy: SoftwareUpdateCheckPolicy;
    observeProgress: ((peerAddress: PeerAddress, progress: OtaProgress) => void) | undefined;
  } = { checkPolicy: 'automatic', observeProgress: undefined };

  override async checkForUpdates() {
    if (ReeveSoftwareUpdateManager.settings.checkPolicy === 'automatic') {
      return super.checkForUpdates();
    }
    await sweepObsoleteUpdates({
      peers: this.otaPeers(),
      store: this.internal.otaService,
      allowTestOtaImages: this.state.allowTestOtaImages,
    });
  }

  override onOtaStatusChange(peerAddress: PeerAddress, status: OtaUpdateStatus, toVersion?: number) {
    const pending = this.queuedUpdates.find(entry => nodeIdOf(entry.peerAddress) === nodeIdOf(peerAddress));
    const ending = status === OtaUpdateStatus.Done || status === OtaUpdateStatus.Cancelled;
    const phase = ending ? pending?.lastProgressStatus : status;
    ReeveSoftwareUpdateManager.settings.observeProgress?.(peerAddress, {
      ...(phase === undefined ? {} : { phase }),
      ...(pending?.bdxTransferredBytes === undefined
        ? {}
        : { transferredBytes: pending.bdxTransferredBytes }),
      ...(pending?.bdxDataLength === undefined ? {} : { totalBytes: pending.bdxDataLength }),
    });
    super.onOtaStatusChange(peerAddress, status, toVersion);
  }

  protected otaPeers(): Iterable<ClientNode> {
    return (Node.forEndpoint(this.endpoint) as ServerNode).peers;
  }
}

export interface OtaProviderSeam {
  readonly withManager: <R>(fn: (manager: SoftwareUpdateManager) => R | Promise<R>) => Promise<R>;
  readonly peers: () => Iterable<ClientNode>;
}

export class OtaFacade {
  readonly #seam: OtaProviderSeam;
  readonly #ledger: OtaOutcomeLedger;
  readonly #log: LogSink | undefined;

  constructor(seam: OtaProviderSeam, ledger: OtaOutcomeLedger, log?: LogSink) {
    this.#seam = seam;
    this.#ledger = ledger;
    this.#log = log;
  }

  async availability(nodeId?: bigint): Promise<OtaAvailability[]> {
    return (await this.#knownUpdates(nodeId)).offers;
  }

  async #knownUpdates(
    nodeId?: bigint,
  ): Promise<{ offers: OtaAvailability[]; unreadable: bigint[] }> {
    return this.#seam.withManager(async manager => {
      const found: OtaAvailability[] = [];
      const unreadable: bigint[] = [];
      for (const [address, info] of manager.internal.knownUpdates) {
        const peerNodeId = nodeIdOf(address);
        if (nodeId !== undefined && peerNodeId !== nodeId) {
          continue;
        }
        if (info.source === 'local') {
          continue;
        }
        const { commissioned, running } = this.#runningVersionOf(peerNodeId);
        if (running === undefined) {
          unreadable.push(peerNodeId);
          this.#log?.('warn', 'a firmware offer is held back: the running version could not be read', {
            nodeId: String(peerNodeId),
            commissioned,
            availableSoftwareVersion: info.softwareVersion,
          });
          continue;
        }
        if (info.softwareVersion <= running.softwareVersion) {
          continue;
        }
        const size = await imageSize(manager.internal.otaService, info);
        found.push({
          nodeId: peerNodeId,
          currentSoftwareVersion: running.softwareVersion,
          ...(running.softwareVersionString === undefined
            ? {}
            : { currentSoftwareVersionString: running.softwareVersionString }),
          availableSoftwareVersion: info.softwareVersion,
          availableSoftwareVersionString: info.softwareVersionString,
          ...(info.releaseNotesUrl === undefined ? {} : { releaseNotesUrl: info.releaseNotesUrl }),
          source: info.source,
          ...(size === undefined ? {} : { imageSizeBytes: size }),
        });
      }
      return { offers: found, unreadable };
    });
  }

  async check(nodeId: bigint): Promise<OtaAvailability | undefined> {
    const peer = this.#peerFor(nodeId);
    await this.#seam.withManager(manager =>
      manager.queryUpdates({ peerToCheck: peer, includeStoredUpdates: true }),
    );
    const { offers, unreadable } = await this.#knownUpdates(nodeId);
    if (offers.length === 0 && unreadable.length > 0) {
      throw new Error(
        `node ${nodeId} has firmware waiting, but this controller cannot read the version the device is running`,
      );
    }
    return offers[0];
  }

  async start(nodeId: bigint, targetSoftwareVersion: number): Promise<OtaStartOutcome> {
    const peer = this.#peerFor(nodeId);
    const address = addressOf(peer, nodeId);
    const { vendorId, productId } = peer.stateOf(BasicInformationClient);

    return this.#seam.withManager(async manager => {
      const queue = manager.queuedUpdates;
      const live = (entry: (typeof queue)[number]) =>
        entry.status !== 'stalled' && entry.lastProgressStatus !== OtaUpdateStatus.Unknown;
      const running = (candidate: bigint) =>
        queue.some(
          entry =>
            nodeIdOf(entry.peerAddress) === candidate && entry.status === 'in-progress' && live(entry),
        );
      if (running(nodeId)) {
        return 'already_in_progress';
      }
      this.#ledger.clear(nodeId);

      const busy = queue.some(entry => nodeIdOf(entry.peerAddress) !== nodeId && live(entry));
      if (busy) {
        const queued = await manager.addUpdateConsent(address, {
          vendorId: VendorId(vendorId), productId, targetSoftwareVersion,
        });
        if (!queued) {
          await this.#withdrawConsent(manager, address);
          return 'not_applicable';
        }
        return 'queued';
      }
      try {
        await manager.forceUpdate(address, { vendorId: VendorId(vendorId), productId, targetSoftwareVersion });
      } catch (error) {
        await this.#withdrawConsent(manager, address);
        throw error;
      }
      return 'started';
    });
  }

  async #withdrawConsent(manager: SoftwareUpdateManager, address: PeerAddress): Promise<void> {
    try {
      await manager.removeConsent(address);
    } catch (error) {
      this.#log?.('warn', 'the consent left by a failed OTA start could not be withdrawn', {
        nodeId: String(nodeIdOf(address)),
        error: String(error),
      });
    }
  }

  async status(nodeId?: bigint): Promise<OtaStatusSnapshot> {
    const nodes = await this.#seam.withManager(manager =>
      manager.queuedUpdates
        .filter(entry => nodeId === undefined || nodeIdOf(entry.peerAddress) === nodeId)
        .map(entry => ({
          nodeId: nodeIdOf(entry.peerAddress),
          status: entry.status,
          ...(entry.lastProgressStatus === undefined
            ? {}
            : { phase: OtaUpdateStatus[entry.lastProgressStatus] }),
          targetSoftwareVersion: entry.targetSoftwareVersion,
          ...(entry.bdxTransferredBytes === undefined
            ? {}
            : { transferredBytes: entry.bdxTransferredBytes }),
          ...(entry.bdxDataLength === undefined ? {} : { totalBytes: entry.bdxDataLength }),
          ...(entry.lastProgressUpdateTime === undefined
            ? {}
            : { lastProgressUtc: new Date(Number(entry.lastProgressUpdateTime)).toISOString() }),
        })),
    );
    for (const node of nodes) {
      this.#ledger.stage(node.nodeId, {
        ...(node.phase === undefined ? {} : { phase: OtaUpdateStatus[node.phase as keyof typeof OtaUpdateStatus] }),
        ...(node.transferredBytes === undefined ? {} : { transferredBytes: node.transferredBytes }),
        ...(node.totalBytes === undefined ? {} : { totalBytes: node.totalBytes }),
      });
    }
    return { nodes, outcomes: this.#ledger.outcomes(nodeId) };
  }

  async cancel(nodeId: bigint): Promise<OtaCancelOutcome> {
    const peer = this.#peerFor(nodeId);
    const address = addressOf(peer, nodeId);

    return this.#seam.withManager(async manager => {
      const entry = manager.queuedUpdates.find(pending => nodeIdOf(pending.peerAddress) === nodeId);
      if (entry === undefined && !manager.hasConsent(address)) {
        return 'nothing_to_cancel';
      }
      if (
        entry?.lastProgressStatus === OtaUpdateStatus.Applying ||
        entry?.lastProgressStatus === OtaUpdateStatus.Done
      ) {
        await manager.removeConsent(address);
        return 'too_late';
      }
      await this.#ledger.whileCancelling(nodeId, () => manager.removeConsent(address));
      return 'cancelled';
    });
  }

  #peerFor(nodeId: bigint): ClientNode {
    for (const peer of this.#seam.peers()) {
      if (peer.peerAddress !== undefined && nodeIdOf(peer.peerAddress) === nodeId) {
        return peer;
      }
    }
    throw new MatterPeerUnknownError(nodeId);
  }

  #runningVersionOf(nodeId: bigint) {
    for (const peer of this.#seam.peers()) {
      if (peer.peerAddress !== undefined && nodeIdOf(peer.peerAddress) === nodeId) {
        return { commissioned: true, running: peer.maybeStateOf(BasicInformationClient) };
      }
    }
    return { commissioned: false, running: undefined };
  }
}

export interface InstallOtaProviderOptions {
  readonly node: ServerNode;
  readonly checkPolicy: SoftwareUpdateCheckPolicy;
  readonly log: LogSink;
}

export async function installOtaProvider(options: InstallOtaProviderOptions): Promise<OtaFacade> {
  ReeveSoftwareUpdateManager.settings.checkPolicy = options.checkPolicy;

  const endpoint = await options.node.add(OtaProviderEndpoint.with(ReeveSoftwareUpdateManager), {
    id: OTA_PROVIDER_ENDPOINT_ID,
    [SoftwareUpdateManager.id]: {
      announceAsDefaultProvider: false,
      allowTestOtaImages: false,
    },
  } as never);

  const ledger = new OtaOutcomeLedger();
  ReeveSoftwareUpdateManager.settings.observeProgress = (address, progress) =>
    ledger.stage(nodeIdOf(address), progress);

  const events = endpoint.eventsOf(ReeveSoftwareUpdateManager);
  events.updateDone.on(address => ledger.finish(nodeIdOf(address), 'done'));
  events.updateFailed.on(address => ledger.finish(nodeIdOf(address), 'failed'));

  options.log('info', 'matter OTA provider installed', { checkPolicy: options.checkPolicy });

  return new OtaFacade(
    {
      withManager: fn =>
        Promise.resolve(endpoint.act(agent => fn(agent.get(ReeveSoftwareUpdateManager)))),
      peers: () => options.node.peers,
    },
    ledger,
    options.log,
  );
}

function productKey(vendorId: number, productId: number): string {
  return `${vendorId}-${productId}`;
}

function nodeIdOf(address: PeerAddress): bigint {
  return BigInt(address.nodeId);
}

function addressOf(peer: ClientNode, nodeId: bigint): PeerAddress {
  if (peer.peerAddress === undefined) {
    throw new MatterPeerUnknownError(nodeId);
  }
  return peer.peerAddress;
}

async function imageSize(store: OtaImageStore, info: SoftwareUpdateInfo): Promise<number | undefined> {
  const stored = await store.find({ vendorId: info.vendorId, productId: info.productId });
  return stored.find(image => image.softwareVersion === info.softwareVersion)?.size;
}
