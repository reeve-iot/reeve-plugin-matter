import { Millis, Seconds } from '@matter/general';
import { Specification } from '@matter/model';
import {
  AttributeId,
  ClusterId,
  CommandId,
  EndpointNumber,
  EventId,
  IcdClient,
  type ClientNode,
  type ServerNode,
} from '@matter/main';
import { IcdManagementClient } from '@matter/main/behaviors/icd-management';
import { BasicInformationClient } from '@matter/main/behaviors/basic-information';
import { PeerSet, type ClientRead } from '@matter/main/protocol';
import { Status } from '@matter/types';

import type { LogSink } from './environment.js';
import { inMemoryEventMarkStore, type EventMarkStore } from './eventMarks.js';
import { REEVE_ADMIN_VENDOR_ID, narrowPeerSubscription } from './controllerNode.js';
import { describeRefusal } from './clusterRefusal.js';
import { MatterCommandRefusedError, MatterPeerUnknownError, MatterSubscriptionNotLiveError } from './errors.js';
import { attributeElement, eventElement } from './modelElement.js';
import { holdsNoRoute, toNodeReachabilityPayload, type NodeReachabilityPayload } from './nodeReachability.js';
import { createReadPayloadCapture, type ReadPayloadCapture } from './readPayloadCapture.js';
import { commissioningTarget } from './setupPayload.js';
import { threadGateFlow } from './threadGateFlow.js';
import { toNumberedValue } from './valueShape.js';
import { encodeNormalizedTlv, schemaForAttribute, schemaForCommand, toNamedFields } from './valueToTlv.js';

const INTERACTION_MODEL_REVISION = Specification.INTERACTION_MODEL_REVISION;

const TIMED_INVOKE_BUDGET_MS = 10_000;

const DECOMMISSION_REACH_BUDGET_MS = 10_000;
const SUBSCRIBE_ESTABLISH_BUDGET_MS = 30_000;

const ADMINISTRATOR_COMMISSIONING = 0x3c;
const OPEN_COMMISSIONING_WINDOW = 0x00;
const REVOKE_COMMISSIONING = 0x02;

const LIT_SPECIFICATION_FLOOR = 0x01040000;

const DELIVERY_SETTLE_BUDGET_MS = 1_000;

const WILDCARD_ENDPOINT_ID = 0xffff;
const WILDCARD_CLUSTER_ID = 0xffffffff;

function attributePathsFor(
  endpointId: number,
  clusterId: number,
  attributeIds: readonly number[] | undefined,
): { endpointId?: EndpointNumber; clusterId?: ClusterId; attributeId?: AttributeId }[] {
  const scopeOfPath = {
    ...(endpointId === WILDCARD_ENDPOINT_ID ? {} : { endpointId: EndpointNumber(endpointId) }),
    ...(clusterId === WILDCARD_CLUSTER_ID ? {} : { clusterId: ClusterId(clusterId) }),
  };
  return attributeIds === undefined
    ? [scopeOfPath]
    : attributeIds.map(attributeId => ({ ...scopeOfPath, attributeId: AttributeId(attributeId) }));
}

function eventPathsFor(
  endpointId: number,
  clusterId: number,
): { endpointId?: EndpointNumber; clusterId?: ClusterId; eventId?: EventId; isUrgent?: boolean }[] {
  return [
    {
      ...(endpointId === WILDCARD_ENDPOINT_ID ? {} : { endpointId: EndpointNumber(endpointId) }),
      ...(clusterId === WILDCARD_CLUSTER_ID ? {} : { clusterId: ClusterId(clusterId) }),
      isUrgent: true,
    },
  ];
}

export interface IcdCheckIn {
  readonly nodeId: bigint;
  readonly icdCounter: number;
}

export interface ClusterSubscriptionSinks {
  readonly onReport: (report: {
    endpointId: number;
    clusterId: number;
    attributeId: number;
    value: unknown;
  }) => void;
  readonly onEvent?: (event: ClusterEventReport) => EventDelivery;
  readonly onKeepAlive?: () => void;
  readonly onReestablished?: (established: { subscriptionId: number; maxIntervalSeconds: number }) => void;
}

export interface ClusterEventReport {
  readonly endpointId: number;
  readonly clusterId: number;
  readonly eventId: number;
  readonly eventNumber: bigint;
  readonly priority: number;
  readonly value: unknown;
}

export type EventDelivery = void | boolean | PromiseLike<void | boolean>;

function primaryDeviceType(node: ClientNode): number | undefined {
  const parts = (node as unknown as { parts?: Iterable<{ state?: Record<string, unknown> }> }).parts;
  if (parts === undefined) {
    return undefined;
  }
  for (const part of parts) {
    const descriptor = part.state?.['descriptor'] as { deviceTypeList?: { deviceType?: number }[] } | undefined;
    const first = descriptor?.deviceTypeList?.[0]?.deviceType;
    if (typeof first === 'number') {
      return first;
    }
  }
  return undefined;
}

const OPERATIONAL_CREDENTIALS_CLUSTER_ID = 0x003e;

function fabricFilteredFor(clusterId: number): boolean {
  return clusterId !== OPERATIONAL_CREDENTIALS_CLUSTER_ID;
}

function bytesToHex(bytes: Uint8Array): string {
  return Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
}

export interface DiscoveredDevice {
  readonly instanceName: string;
  readonly vendorId: number;
  readonly productId: number;
  readonly deviceTypeId: number;
  readonly discriminator: number;
  readonly productName: string | undefined;
  readonly vendorName: string | undefined;
}

export interface InvokeStatusEntry {
  readonly status: string;
  readonly clusterStatus?: number | undefined;
}

export interface AttributeStatusEntry {
  readonly attributeId: number;
  readonly status: string;
}

export interface ClusterReadOutcome {
  readonly values: ReadonlyMap<number, unknown>;
  readonly statuses: readonly AttributeStatusEntry[];
}

export function statusName(status: Status): string {
  const name = Status[status];
  if (name === undefined) {
    return `STATUS_${status}`;
  }
  return name.replace(/([a-z0-9])([A-Z])/g, '$1_$2').toUpperCase();
}

export interface NetworkCredentials {
  readonly wifi?: { readonly ssid: string; readonly passphrase: string };
  readonly threadOperationalDataset?: string;
}

function networkOptions(credentials: NetworkCredentials): Record<string, unknown> {
  return {
    ...(credentials.wifi === undefined
      ? {}
      : { wifiNetwork: { wifiSsid: credentials.wifi.ssid, wifiCredentials: credentials.wifi.passphrase } }),
    ...(credentials.threadOperationalDataset === undefined
      ? {}
      : { threadNetwork: { operationalDataset: credentials.threadOperationalDataset } }),
  };
}

export interface CommissionOptions {
  readonly threadDatasetMissingMessage?: string;
}

export interface MatterControllerOptions {
  readonly node: ServerNode;
  readonly log: LogSink;
  readonly attestationMode?: 'test' | 'production';
  readonly eventMarks?: EventMarkStore;
  readonly readPayloadCapture?: ReadPayloadCapture;
  readonly stopBleScan?: () => Promise<void>;
  readonly onFabricChanged?: () => void | Promise<void>;
  readonly onPeerReleased?: (nodeId: bigint) => void | Promise<void>;
  readonly decommissionReachBudgetMs?: number;
  readonly subscribeEstablishBudgetMs?: number;
}

interface LiveSubscription {
  readonly subscriptionId: number;
  readonly maxIntervalSeconds: number;
}

interface SustainedHandle {
  readonly subscriptionId: number;
  readonly maxInterval: number;
  readonly active: {
    readonly value: boolean;
    on(observer: (active: boolean) => void): void;
  };
  readonly done?: Promise<void>;
  close(): void;
}

export class MatterController {
  private readonly node: ServerNode;
  private readonly log: LogSink;
  private readonly attestationMode: 'test' | 'production';
  private readonly readPayloadCapture: ReadPayloadCapture;
  private readonly stopBleScan: (() => Promise<void>) | undefined;
  private readonly onFabricChanged: (() => void | Promise<void>) | undefined;
  private readonly onPeerReleased: ((nodeId: bigint) => void | Promise<void>) | undefined;
  private readonly decommissionReachBudgetMs: number;
  private readonly subscribeEstablishBudgetMs: number;
  private readonly legacyLitRegistrationAttempted = new Set<bigint>();
  private readonly forwardedEventMark = new Map<bigint, bigint>();
  private readonly withheldEvents = new Map<bigint, Set<bigint>>();
  private readonly pendingDeliveries = new Map<bigint, Set<Promise<void>>>();
  private readonly icdCheckInDetach = new Map<bigint, () => void>();
  private readonly eventDeliveryGeneration = new Map<bigint, object>();
  private readonly eventMarks: EventMarkStore;
  private readonly peerNodeIds = new WeakMap<object, bigint>();

  #nodeIdOf(peer: ClientNode): bigint | undefined {
    const address = peer.peerAddress;
    if (address !== undefined) this.peerNodeIds.set(peer, BigInt(address.nodeId));
    return this.peerNodeIds.get(peer);
  }

  async releasePeer(nodeId: bigint): Promise<void> {
    this.eventDeliveryGeneration.delete(nodeId);
    this.forwardedEventMark.delete(nodeId);
    this.withheldEvents.delete(nodeId);
    this.pendingDeliveries.delete(nodeId);
    this.legacyLitRegistrationAttempted.delete(nodeId);
    this.icdCheckInDetach.get(nodeId)?.();
    this.icdCheckInDetach.delete(nodeId);
    await this.onPeerReleased?.(nodeId);
  }

  async forgetNode(nodeId: bigint): Promise<void> {
    await this.releasePeer(nodeId);
    this.eventMarks.delete(nodeId);
  }

  async releasePeers(): Promise<void> {
    const ids = [...this.node.peers].flatMap(peer => this.#nodeIdOf(peer) ?? []);
    await Promise.all(ids.map(nodeId => this.releasePeer(nodeId)));
  }

  constructor(options: MatterControllerOptions) {
    this.node = options.node;
    this.log = options.log;
    this.attestationMode = options.attestationMode ?? 'test';
    this.eventMarks = options.eventMarks ?? inMemoryEventMarkStore();
    this.readPayloadCapture = options.readPayloadCapture ?? createReadPayloadCapture({ enabled: false });
    this.stopBleScan = options.stopBleScan;
    this.onFabricChanged = options.onFabricChanged;
    this.onPeerReleased = options.onPeerReleased;
    this.decommissionReachBudgetMs = options.decommissionReachBudgetMs ?? DECOMMISSION_REACH_BUDGET_MS;
    this.subscribeEstablishBudgetMs = options.subscribeEstablishBudgetMs ?? SUBSCRIBE_ESTABLISH_BUDGET_MS;
    this.node.peers.deleted?.on(node => {
      const nodeId = this.#nodeIdOf(node as ClientNode);
      if (nodeId !== undefined) void this.releasePeer(nodeId);
    });
  }

  private get onAttestationFailure(): boolean {
    return this.attestationMode !== 'production';
  }

  peerFor(nodeId: bigint): ClientNode {
    for (const peer of this.node.peers) {
      const address = peer.peerAddress;
      if (address !== undefined) this.#nodeIdOf(peer);
      if (address !== undefined && BigInt(address.nodeId) === nodeId) {
        return peer;
      }
    }
    throw new MatterPeerUnknownError(nodeId);
  }

  nodeReachability(timestampIso: string): NodeReachabilityPayload {
    return toNodeReachabilityPayload(this.node.env.get(PeerSet), timestampIso);
  }

  holdsNoRoute(nodeId: bigint): boolean | undefined {
    for (const peer of this.node.env.get(PeerSet)) {
      if (peer.address !== undefined && BigInt(peer.address.nodeId) === nodeId) {
        return holdsNoRoute(peer);
      }
    }
    return undefined;
  }

  private deliveredMark(nodeId: bigint): bigint {
    const cached = this.forwardedEventMark.get(nodeId);
    if (cached !== undefined) {
      return cached;
    }
    const stored = this.eventMarks.get(nodeId) ?? 0n;
    this.forwardedEventMark.set(nodeId, stored);
    return stored;
  }

  private eventFloorFor(nodeId: bigint): bigint {
    let floor = this.deliveredMark(nodeId) + 1n;
    for (const withheld of this.withheldEvents.get(nodeId) ?? []) {
      if (withheld < floor) floor = withheld;
    }
    return floor;
  }

  private noteWithheldEvent(nodeId: bigint, eventNumber: bigint): void {
    let withheld = this.withheldEvents.get(nodeId);
    if (withheld === undefined) {
      withheld = new Set<bigint>();
      this.withheldEvents.set(nodeId, withheld);
    }
    withheld.add(eventNumber);
  }

  private noteForwardedEvent(nodeId: bigint, eventNumber: bigint): void {
    if (eventNumber > this.deliveredMark(nodeId)) {
      this.forwardedEventMark.set(nodeId, eventNumber);
    }
    this.withheldEvents.get(nodeId)?.delete(eventNumber);
    const floor = this.eventFloorFor(nodeId);
    if (floor > 1n) this.eventMarks.set(nodeId, floor - 1n);
  }

  private alreadyForwarded(nodeId: bigint, eventNumber: bigint): boolean {
    if (eventNumber <= 0n) {
      return false;
    }
    return eventNumber <= this.deliveredMark(nodeId) && this.withheldEvents.get(nodeId)?.has(eventNumber) !== true;
  }

  private noteWhenDelivered(nodeId: bigint, eventNumber: bigint, delivery: EventDelivery): void {
    if (delivery === false) {
      this.noteWithheldEvent(nodeId, eventNumber);
      return;
    }
    if (delivery === undefined || delivery === true) {
      this.noteForwardedEvent(nodeId, eventNumber);
      return;
    }
    this.noteWithheldEvent(nodeId, eventNumber);
    let generation = this.eventDeliveryGeneration.get(nodeId);
    if (generation === undefined) {
      generation = {};
      this.eventDeliveryGeneration.set(nodeId, generation);
    }
    let pending = this.pendingDeliveries.get(nodeId);
    if (pending === undefined) {
      pending = new Set<Promise<void>>();
      this.pendingDeliveries.set(nodeId, pending);
    }
    const outstanding = pending;
    const settled: Promise<void> = Promise.resolve(delivery)
      .then(
        delivered => {
          if (this.eventDeliveryGeneration.get(nodeId) !== generation) return;
          if (delivered !== false) {
            this.noteForwardedEvent(nodeId, eventNumber);
          }
        },
        (error: unknown) => {
          this.log('warn', 'a cluster event could not be delivered; it stays below the subscription floor', {
            nodeId: String(nodeId),
            eventNumber: String(eventNumber),
            error: String(error),
          });
        },
      )
      .finally(() => {
        outstanding.delete(settled);
      });
    outstanding.add(settled);
  }

  private async settleEventDeliveries(nodeId: bigint): Promise<void> {
    const pending = this.pendingDeliveries.get(nodeId);
    if (pending === undefined || pending.size === 0) {
      return;
    }
    let timer: NodeJS.Timeout | undefined;
    const expired = new Promise<'expired'>(resolve => {
      timer = setTimeout(() => resolve('expired'), DELIVERY_SETTLE_BUDGET_MS);
      timer.unref();
    });
    try {
      while (pending.size > 0) {
        const outcome = await Promise.race([
          Promise.allSettled(pending).then(() => 'settled' as const),
          expired,
        ]);
        if (outcome === 'expired') {
          this.log('warn', 'a subscribe did not wait out every pending event delivery; the device may replay one', {
            nodeId: String(nodeId),
            budgetMs: DELIVERY_SETTLE_BUDGET_MS,
          });
          return;
        }
      }
    } finally {
      if (timer !== undefined) clearTimeout(timer);
    }
  }

  private async registerLegacyLitCheckIns(nodeId: bigint, peer: ClientNode): Promise<void> {
    if (this.legacyLitRegistrationAttempted.has(nodeId) || !peer.behaviors.has(IcdClient)) {
      return;
    }
    const features = peer.maybeFeaturesOf(IcdManagementClient);
    const specificationVersion = peer.maybeStateOf(BasicInformationClient)?.specificationVersion ?? 0;
    const eligible =
      peer.maybeStateOf(IcdManagementClient)?.operatingMode === 1 &&
      features?.checkInProtocolSupport === true &&
      features?.longIdleTimeSupport === true &&
      specificationVersion < LIT_SPECIFICATION_FLOOR &&
      peer.maybeStateOf(IcdClient)?.key === undefined;
    if (!eligible) {
      return;
    }
    this.legacyLitRegistrationAttempted.add(nodeId);

    try {
      await peer.act('icd-legacy-lit-register', async agent => {
        await agent.get(IcdClient).register({ allowMultiAdmin: true });
      });
      this.log('info', 'registered for Check-Ins despite a pre-1.4.0 specification version', {
        nodeId: String(nodeId),
        specificationVersion: `0x${specificationVersion.toString(16).padStart(8, '0')}`,
      });
    } catch (error) {
      this.log('warn', 'Check-In registration for a pre-1.4.0 LIT peer failed — its events stay lost', {
        nodeId: String(nodeId),
        specificationVersion: `0x${specificationVersion.toString(16).padStart(8, '0')}`,
        error: String(error),
      });
    }
  }

  private logIcdFacts(node: ClientNode): void {
    try {
      const address = node.peerAddress;
      const icd = node.maybeStateOf(IcdManagementClient);
      const features = node.maybeFeaturesOf(IcdManagementClient);
      const specificationVersion = node.maybeStateOf(BasicInformationClient)?.specificationVersion;
      const registered = node.maybeStateOf(IcdClient)?.key !== undefined;
      const operatingMode = icd?.operatingMode;
      const operatesLit = operatingMode === 1;

      const facts = {
        ...(address === undefined ? {} : { nodeId: String(address.nodeId) }),
        operatingMode: operatingMode === undefined ? 'unknown' : operatesLit ? 'LIT' : 'SIT',
        longIdleTimeSupport: features?.longIdleTimeSupport === true,
        checkInProtocolSupport: features?.checkInProtocolSupport === true,
        specificationVersion:
          specificationVersion === undefined ? 'unknown' : `0x${specificationVersion.toString(16).padStart(8, '0')}`,
        litSupported: IcdClient.litSupported(node),
        registered,
      };

      if (operatesLit && !registered) {
        this.log(
          'warn',
          'ICD peer operates LIT and this controller is NOT registered for its Check-Ins — its events are being lost between wake-ups',
          facts,
        );
        return;
      }
      this.log('info', 'ICD peer', facts);
    } catch (error) {
      this.log('warn', 'could not read a peer’s ICD registration state', { error: String(error) });
    }
  }

  watchIcdCheckIns(onCheckIn: (checkIn: IcdCheckIn) => void): () => void {
    const detach: (() => void)[] = [];

    const attach = (node: ClientNode): void => {
      this.#nodeIdOf(node);
      const address = node.peerAddress;
      if (
        address === undefined ||
        ![...this.node.peers].includes(node) ||
        this.icdCheckInDetach.has(BigInt(address.nodeId)) ||
        !node.behaviors.has(IcdClient)
      ) {
        return;
      }
      this.logIcdFacts(node);
      let events: { checkedIn?: { on: (l: (c: { counter: number }) => void) => void; off: (l: (c: { counter: number }) => void) => void } };
      try {
        events = node.eventsOf(IcdClient) as typeof events;
      } catch (error) {
        this.log('warn', 'could not attach to a peer’s ICD check-ins', { error: String(error) });
        return;
      }
      const checkedIn = events.checkedIn;
      if (checkedIn === undefined) {
        return;
      }

      const listener = (checkIn: { counter: number }): void => {
        const address = node.peerAddress;
        if (address === undefined) {
          return;
        }
        onCheckIn({ nodeId: BigInt(address.nodeId), icdCounter: checkIn.counter });
      };

      checkedIn.on(listener);
      const nodeId = BigInt(address.nodeId);
      const dispose = () => {
        checkedIn.off(listener);
        this.icdCheckInDetach.delete(nodeId);
        const index = detach.indexOf(dispose);
        if (index >= 0) detach.splice(index, 1);
      };
      this.icdCheckInDetach.set(nodeId, dispose);
      detach.push(dispose);
    };

    for (const peer of this.node.peers) {
      attach(peer);
    }

    const onInstalled = (endpoint: unknown): void => {
      const node = endpoint as ClientNode;
      if (node.peerAddress !== undefined) {
        attach(node);
      }
    };
    this.node.peers.clusterInstalled(IcdManagementClient).on(onInstalled);
    detach.push(() => this.node.peers.clusterInstalled(IcdManagementClient).off(onInstalled));

    return () => {
      for (const off of detach.splice(0)) {
        try {
          off();
        } catch {
        }
      }
    };
  }

  async readCluster(
    nodeId: bigint,
    endpointId: number,
    clusterId: number,
    attributeIds: readonly number[] | undefined,
    signal?: AbortSignal,
  ): Promise<ClusterReadOutcome> {
    const peer = this.peerFor(nodeId);

    const attributeRequests = attributePathsFor(endpointId, clusterId, attributeIds);

    const values = new Map<number, unknown>();
    const statuses: AttributeStatusEntry[] = [];

    const request: ClientRead = {
      attributeRequests,
      isFabricFiltered: fabricFilteredFor(clusterId),
      includeKnownVersions: true,
    };

    for await (const chunk of peer.interaction.read(request)) {
      for await (const report of chunk) {
        signal?.throwIfAborted();
        if (report.kind === 'attr-value') {
          const attributeId = Number(report.path.attributeId);
          const reportedCluster = Number(report.path.clusterId);
          const normalised = toNumberedValue(attributeElement(reportedCluster, attributeId), report.value);
          values.set(attributeId, normalised);

          const captured = this.readPayloadCapture.offer(
            reportedCluster,
            attributeId,
            report.value,
            normalised,
          );
          if (captured !== undefined) {
            this.log('info', 'read payload captured', { nodeId: String(nodeId), ...captured });
          }
        } else if (report.kind === 'attr-status') {
          statuses.push({
            attributeId: Number(report.path.attributeId),
            status: statusName(report.status),
          });
        }
      }
    }

    this.log('info', 'cluster read complete', {
      nodeId: String(nodeId),
      endpointId,
      clusterId,
      values: values.size,
      statuses: statuses.length,
    });

    return { values, statuses };
  }

  async writeAttribute(
    nodeId: bigint,
    endpointId: number,
    clusterId: number,
    attributeId: number,
    value: unknown,
  ): Promise<AttributeStatusEntry[]> {
    const peer = this.peerFor(nodeId);
    const { element, schema } = schemaForAttribute(clusterId, attributeId);

    const result = await peer.interaction.write({
      writeRequests: [
        {
          path: {
            endpointId: EndpointNumber(endpointId),
            clusterId: ClusterId(clusterId),
            attributeId: AttributeId(attributeId),
          },
          data: encodeNormalizedTlv(element, schema, value),
        },
      ],
      timedRequest: false,
      suppressResponse: false,
      interactionModelRevision: INTERACTION_MODEL_REVISION,
      moreChunkedMessages: false,
    });

    return (Array.isArray(result) ? result : [])
      .filter(entry => entry.status !== Status.Success)
      .map(entry => ({
        attributeId: Number(entry.path.attributeId),
        status: statusName(entry.status),
      }));
  }

  async discover(timeoutSeconds: number): Promise<DiscoveredDevice[]> {
    const found = await this.node.peers.discover({ timeout: Seconds(timeoutSeconds) });

    return found.map(node => {
      const commissioning = (node.state as { commissioning?: Record<string, unknown> }).commissioning ?? {};
      const numberOr = (key: string, fallback: number): number => {
        const raw = commissioning[key];
        return typeof raw === 'number' ? raw : fallback;
      };
      const stringOrUndefined = (key: string): string | undefined => {
        const raw = commissioning[key];
        return typeof raw === 'string' ? raw : undefined;
      };
      return {
        instanceName: stringOrUndefined('deviceIdentifier') ?? node.id,
        vendorId: numberOr('vendorId', 0),
        productId: numberOr('productId', 0),
        deviceTypeId: numberOr('deviceType', 0),
        discriminator: numberOr('discriminator', 0),
        productName: stringOrUndefined('deviceName'),
        vendorName: undefined,
      };
    });
  }

  async commission(
    setupPayload: string,
    timeoutSeconds: number,
    credentials: NetworkCredentials = {},
    options: CommissionOptions = {},
    signal?: AbortSignal,
  ): Promise<{ nodeId: bigint; vendorId: number; productId: number; deviceTypeId: number }> {
    signal?.throwIfAborted();
    const target = await commissioningTarget(setupPayload);
    const before = this.#peerIds();
    let peer: ClientNode;
    let unhook = (): void => {};
    try {
      const attempt = this.node.peers.commission({
        ...target,
        timeout: Seconds(timeoutSeconds),
        autoSubscribe: false,
        onAttestationFailure: this.onAttestationFailure,
        ...networkOptions(credentials),
        ...(options.threadDatasetMissingMessage === undefined || credentials.threadOperationalDataset !== undefined
          ? {}
          : { commissioningFlowImpl: threadGateFlow(options.threadDatasetMissingMessage) }),
      } as never);
      unhook = stopOnAbort(attempt, signal);
      peer = await attempt;
    } catch (error) {
      await this.#discardStubsAddedSince(before);
      throw error;
    } finally {
      unhook();
      await this.stopBleScan?.().catch((error: unknown) => {
        this.log('warn', 'could not stop the BLE scan after commissioning', { error: String(error) });
      });
    }

    await this.#narrowSubscription(peer);
    const joined = this.identify(peer);
    await this.#reportFabricChanged();
    return joined;
  }

  async commissionByAddress(
    ipAddress: string,
    port: number,
    passcode: number,
    discriminator: number | undefined,
    timeoutSeconds: number,
    signal?: AbortSignal,
  ): Promise<{ nodeId: bigint; vendorId: number; productId: number; deviceTypeId: number }> {
    signal?.throwIfAborted();
    const before = this.#peerIds();
    let node: ClientNode;
    try {
      node = await this.node.peers.forDescriptor({
        addresses: [{ type: 'udp', ip: ipAddress, port }],
        ...(discriminator === undefined ? {} : { discriminator }),
      } as never);

      await node.commission({
        passcode,
        ...(discriminator === undefined ? {} : { discriminator }),
        timeout: Seconds(timeoutSeconds),
        ...(signal === undefined ? {} : { abort: signal }),
        autoSubscribe: false,
        onAttestationFailure: this.onAttestationFailure,
      } as never);
    } catch (error) {
      await this.#discardStubsAddedSince(before);
      throw error;
    }

    await this.#narrowSubscription(node);
    const joined = this.identify(node);
    await this.#reportFabricChanged();
    return joined;
  }

  async #narrowSubscription(peer: ClientNode): Promise<void> {
    try {
      await narrowPeerSubscription(peer);
    } catch (error) {
      this.log('warn', 'could not set the peer default subscription', { error: String(error) });
    }
  }

  #peerIds(): ReadonlySet<string> {
    return new Set([...this.node.peers].map(peer => peer.id));
  }

  async #discardStubsAddedSince(before: ReadonlySet<string>): Promise<void> {
    for (const peer of [...this.node.peers]) {
      if (before.has(peer.id) || peer.peerAddress !== undefined) continue;
      try {
        await peer.delete();
        this.log('info', 'removed the placeholder a failed commissioning left behind', { peer: peer.id });
      } catch (error) {
        this.log('warn', 'could not remove the placeholder a failed commissioning left behind', {
          peer: peer.id,
          error: String(error),
        });
      }
    }
  }

  async decommission(nodeId: bigint): Promise<{ confirmed: boolean }> {
    const peer = this.peerFor(nodeId);
    const removal = peer.decommission();
    let timer: NodeJS.Timeout | undefined;
    const unreachable = new Promise<never>((_, reject) => {
      timer = setTimeout(
        () => reject(new Error(`no answer within ${this.decommissionReachBudgetMs} ms`)),
        this.decommissionReachBudgetMs,
      );
      timer.unref();
    });
    try {
      await Promise.race([removal, unreachable]);
      return { confirmed: true };
    } catch (error) {
      this.log('warn', 'decommission could not reach the device; removing it locally', {
        nodeId: String(nodeId),
        error: String(error),
      });
      removal.catch(() => undefined);
      await peer.delete();
      return { confirmed: false };
    } finally {
      clearTimeout(timer);
      if (![...this.node.peers].includes(peer)) await this.forgetNode(nodeId);
      await this.#reportFabricChanged();
    }
  }

  async forget(nodeId: bigint): Promise<void> {
    const peer = this.peerFor(nodeId);
    try {
      await peer.delete();
    } finally {
      if (![...this.node.peers].includes(peer)) await this.forgetNode(nodeId);
      await this.#reportFabricChanged();
    }
  }

  async #reportFabricChanged(): Promise<void> {
    try {
      await this.onFabricChanged?.();
    } catch (error) {
      this.log('warn', 'the fabric-composition report faulted', { error: String(error) });
    }
  }

  async openCommissioningWindow(
    nodeId: bigint,
    timeoutSeconds: number,
  ): Promise<{ manualCode: string; qrCode: string; discriminator: number }> {
    const [{ PaseClient }, { Crypto }, { ManualPairingCodeCodec, QrPairingCodeCodec }] = await Promise.all([
      import('@matter/protocol'),
      import('@matter/general'),
      import('@matter/types'),
    ]);

    const crypto = this.node.env.get(Crypto);
    const passcode = PaseClient.generateRandomPasscode(crypto);
    const discriminator = PaseClient.generateRandomDiscriminator(crypto);
    const salt = crypto.randomBytes(32);
    const iterations = 1000;
    const verifier = await PaseClient.generatePakePasscodeVerifier(crypto, passcode, { iterations, salt });

    const outcome = await this.invokeCommand(
      nodeId,
      0,
      ADMINISTRATOR_COMMISSIONING,
      OPEN_COMMISSIONING_WINDOW,
      {
        '0': timeoutSeconds,
        '1': bytesToHex(verifier),
        '2': discriminator,
        '3': iterations,
        '4': bytesToHex(salt),
      },
      TIMED_INVOKE_BUDGET_MS,
    );

    const refusal = outcome.statuses.find(entry => entry.status !== 'SUCCESS');
    if (refusal !== undefined) {
      const named = describeRefusal(ADMINISTRATOR_COMMISSIONING, refusal.status, refusal.clusterStatus);
      throw new MatterCommandRefusedError(
        `the device refused to open a commissioning window: ${named}`,
        named,
        refusal.clusterStatus,
      );
    }

    return {
      manualCode: ManualPairingCodeCodec.encode({ discriminator, passcode }),
      qrCode: QrPairingCodeCodec.encode([
        {
          version: 0,
          vendorId: REEVE_ADMIN_VENDOR_ID,
          productId: 1,
          flowType: 0,
          discriminator,
          passcode,
          discoveryCapabilities: { onIpNetwork: true },
        },
      ] as never),
      discriminator,
    };
  }

  async revokeCommissioningWindow(nodeId: bigint): Promise<void> {
    const outcome = await this.invokeCommand(
      nodeId,
      0,
      ADMINISTRATOR_COMMISSIONING,
      REVOKE_COMMISSIONING,
      {},
      TIMED_INVOKE_BUDGET_MS,
    );

    const refusal = outcome.statuses.find(entry => entry.status !== 'SUCCESS');
    if (refusal !== undefined) {
      const named = describeRefusal(ADMINISTRATOR_COMMISSIONING, refusal.status, refusal.clusterStatus);
      throw new MatterCommandRefusedError(
        `the device refused to close its commissioning window: ${named}`,
        named,
        refusal.clusterStatus,
      );
    }
  }

  peerCount(): number {
    return [...this.node.peers].filter(peer => peer.peerAddress !== undefined && this.#nodeIdOf(peer) !== undefined).length;
  }

  async resetFabric(): Promise<{ peersRemoved: number; fabricsRemoved: number }> {
    const { FabricManager } = await import('@matter/protocol');

    const peers = [...this.node.peers];
    const nodeIds = peers.flatMap(peer => this.#nodeIdOf(peer) ?? []);
    for (const peer of peers) {
      await peer.delete().catch(() => undefined);
    }

    const fabrics = this.node.env.get(FabricManager);
    const fabricsRemoved = fabrics.length;
    await fabrics.clear();
    await Promise.all(nodeIds.map(nodeId => this.forgetNode(nodeId)));

    await this.#reportFabricChanged();

    this.log('warn', 'fabric reset: the controller no longer holds a fabric', {
      peersRemoved: peers.length,
      fabricsRemoved,
    });

    return { peersRemoved: peers.length, fabricsRemoved };
  }

  private identify(node: ClientNode): {
    nodeId: bigint;
    vendorId: number;
    productId: number;
    deviceTypeId: number;
  } {
    const state = node.state as {
      commissioning?: Record<string, unknown>;
      basicInformation?: Record<string, unknown>;
    };
    const commissioning = state.commissioning ?? {};
    const basic = state.basicInformation ?? {};
    const numberFrom = (source: Record<string, unknown>, key: string): number | undefined => {
      const raw = source[key];
      return typeof raw === 'number' ? raw : undefined;
    };
    const address = node.peerAddress;
    if (address === undefined) {
      throw new Error('the device was commissioned but reported no peer address');
    }
    return {
      nodeId: BigInt(address.nodeId),
      vendorId: numberFrom(commissioning, 'vendorId') ?? numberFrom(basic, 'vendorId') ?? 0,
      productId: numberFrom(commissioning, 'productId') ?? numberFrom(basic, 'productId') ?? 0,
      deviceTypeId: numberFrom(commissioning, 'deviceType') ?? primaryDeviceType(node) ?? 0,
    };
  }

  async subscribeCluster(
    nodeId: bigint,
    endpointId: number,
    clusterId: number,
    attributeIds: readonly number[] | undefined,
    minIntervalFloorSeconds: number,
    maxIntervalCeilingSeconds: number,
    sinks: ClusterSubscriptionSinks,
  ): Promise<{
    subscriptionId: number;
    maxIntervalSeconds: number;
    close: () => Promise<void>;
    live: () => boolean;
  }> {
    const { onReport, onEvent, onKeepAlive } = sinks;
    const peer = this.peerFor(nodeId);

    if (onEvent !== undefined) await this.settleEventDeliveries(nodeId);

    const attributeRequests = attributePathsFor(endpointId, clusterId, attributeIds);

    const subscription = await peer.interaction.subscribe({
      sustain: true,
      attributeRequests,
      ...(onEvent === undefined
        ? {}
        : {
            eventRequests: eventPathsFor(endpointId, clusterId),
            eventFilters: [{ eventMin: this.eventFloorFor(nodeId) }],
          }),
      isFabricFiltered: true,
      keepSubscriptions: true,
      ...(onEvent === undefined
        ? {}
        : { refreshRequest: (previous: object) => ({ ...previous, eventFilters: [{ eventMin: this.eventFloorFor(nodeId) }] }) }),
      minIntervalFloor: Seconds(minIntervalFloorSeconds),
      maxIntervalCeiling: Seconds(maxIntervalCeilingSeconds),
      ...(onKeepAlive === undefined ? {} : { keepaliveReceived: onKeepAlive }),
      updated: async (data: AsyncIterable<unknown>) => {
        for await (const chunk of data) {
          for await (const report of chunk as AsyncIterable<{
            kind: string;
            path: { endpointId: number; clusterId: number; attributeId: number; eventId?: number };
            value: unknown;
            number?: bigint;
            priority?: number;
          }>) {
            if (report.kind === 'attr-value') {
              const reportedCluster = Number(report.path.clusterId);
              const reportedAttribute = Number(report.path.attributeId);
              onReport({
                endpointId: Number(report.path.endpointId),
                clusterId: reportedCluster,
                attributeId: reportedAttribute,
                value: toNumberedValue(attributeElement(reportedCluster, reportedAttribute), report.value),
              });
              continue;
            }

            if (report.kind === 'event-value' && onEvent !== undefined) {
              const reportedCluster = Number(report.path.clusterId);
              const reportedEvent = Number(report.path.eventId);
              const eventNumber = BigInt(report.number ?? 0n);
              if (this.alreadyForwarded(nodeId, eventNumber)) continue;
              const delivery = onEvent({
                endpointId: Number(report.path.endpointId),
                clusterId: reportedCluster,
                eventId: reportedEvent,
                eventNumber,
                priority: Number(report.priority ?? 0),
                value: toNumberedValue(eventElement(reportedCluster, reportedEvent), report.value),
              });
              this.noteWhenDelivered(nodeId, eventNumber, delivery);
            }
          }
        }
      },
    } as never);

    const sustained = subscription as unknown as SustainedHandle;
    const established = await this.#untilLive(sustained, nodeId, sinks.onReestablished);

    void this.registerLegacyLitCheckIns(nodeId, peer);

    this.log('info', 'cluster subscription established', {
      nodeId: String(nodeId),
      endpointId,
      clusterId,
      subscriptionId: established.subscriptionId,
      minIntervalFloorSeconds,
      maxIntervalCeilingSeconds,
      grantedMaxIntervalSeconds: established.maxIntervalSeconds,
    });

    return {
      subscriptionId: established.subscriptionId,
      maxIntervalSeconds: established.maxIntervalSeconds,
      close: async () => {
        sustained.close();
        await sustained.done?.catch(() => undefined);
      },
      live: () => sustained.active.value,
    };
  }

  async #untilLive(
    sustained: SustainedHandle,
    nodeId: bigint,
    onReestablished: ClusterSubscriptionSinks['onReestablished'],
  ): Promise<LiveSubscription> {
    const liveNow = (): LiveSubscription => ({
      subscriptionId: sustained.subscriptionId,
      maxIntervalSeconds:
        Number.isInteger(sustained.maxInterval) && sustained.maxInterval > 0 ? sustained.maxInterval : 0,
    });
    let first = true;
    let timer: NodeJS.Timeout | undefined;
    const established = new Promise<LiveSubscription>((resolve, reject) => {
      const observer = (active: boolean): void => {
        if (!active) return;
        const live = liveNow();
        if (first) {
          first = false;
          resolve(live);
          return;
        }
        this.log('info', 'cluster subscription established again after the peer was lost', {
          nodeId: String(nodeId),
          subscriptionId: live.subscriptionId,
          grantedMaxIntervalSeconds: live.maxIntervalSeconds,
        });
        onReestablished?.(live);
      };
      sustained.active.on(observer);
      if (sustained.active.value) observer(true);
      timer = setTimeout(() => reject(new MatterSubscriptionNotLiveError(nodeId, this.subscribeEstablishBudgetMs)), this.subscribeEstablishBudgetMs);
      timer.unref();
    });
    try {
      return await established;
    } catch (error) {
      sustained.close();
      await sustained.done?.catch(() => undefined);
      throw error;
    } finally {
      clearTimeout(timer);
    }
  }

  async invokeCommand(
    nodeId: bigint,
    endpointId: number,
    clusterId: number,
    commandId: number,
    fields: unknown,
    timedInvokeTimeoutMs: number | undefined,
  ): Promise<{ response: unknown; statuses: readonly InvokeStatusEntry[] }> {
    const peer = this.peerFor(nodeId);
    const { element, schema, responseSchema, responseElement, clusterName, largeMessage, scope } = schemaForCommand(
      clusterId,
      commandId,
    );

    const timed = timedInvokeTimeoutMs !== undefined && timedInvokeTimeoutMs > 0;
    const named = toNamedFields(element, schema, fields);

    const commandEntry = {
      cluster: { id: ClusterId(clusterId), name: clusterName },
      endpoint: EndpointNumber(endpointId),
      command: {
        requestId: CommandId(commandId),
        requestSchema: schema,
        responseSchema,
        timed,
      },
      fields: named,
    };

    let response: unknown;
    const statuses: InvokeStatusEntry[] = [];

    for await (const chunk of peer.interaction.invoke({
      invokeRequests: [
        {
          commandPath: {
            endpointId: EndpointNumber(endpointId),
            clusterId: ClusterId(clusterId),
            commandId: CommandId(commandId),
          },
          commandFields: encodeNormalizedTlv(element, schema, fields),
          timed,
        },
      ],
      timedRequest: timed,
      ...(timed ? { timeout: Millis(timedInvokeTimeoutMs) } : {}),
      suppressResponse: false,
      interactionModelRevision: INTERACTION_MODEL_REVISION,
      commands: new Map([[undefined, commandEntry as never]]),
      largeMessage,
    } as never)) {
      for (const entry of chunk) {
        if (entry.kind === 'cmd-response') {
          response = toNumberedValue(responseElement, entry.data, scope);
        } else if (entry.kind === 'cmd-status') {
          statuses.push({ status: statusName(entry.status), clusterStatus: entry.clusterStatus });
        }
      }
    }

    this.log('info', 'cluster invoke complete', {
      nodeId: String(nodeId),
      endpointId,
      clusterId,
      commandId,
      hasResponse: response !== undefined,
      statuses: statuses.length,
    });

    return { response, statuses };
  }
}

export function createMatterController(
  options: Omit<MatterControllerOptions, 'onPeerReleased'>,
  registry: { forgetNode(nodeId: bigint): Promise<void> },
): MatterController {
  return new MatterController({ ...options, onPeerReleased: nodeId => registry.forgetNode(nodeId) });
}

function stopOnAbort(attempt: unknown, signal: AbortSignal | undefined): () => void {
  if (signal === undefined) return () => {};
  const stop = (): void => (attempt as { stop?: () => void }).stop?.();
  if (signal.aborted) {
    stop();
    return () => {};
  }
  signal.addEventListener('abort', stop, { once: true });
  return () => signal.removeEventListener('abort', stop);
}
