import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { ClusterEventReport, ClusterSubscriptionSinks, MatterController } from '../../matter/MatterController.js';
import {
  UINT16_MAX,
  UINT32_MAX,
  parsePayload,
  readBigInt,
  readOptionalBoolean,
  readOptionalUint,
  readOptionalUintArray,
  readString,
  readUint,
} from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import { MatterDataKind } from '../../protocol/matterSessionFrames.js';
import { encodeMatterValue, type MatterValue } from '../../protocol/matterValueJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { HandlerErrorCode, invalidPayload, peerFailureCode, safeMessage, typedFailure } from './common.js';

const SUBSCRIBE_FAILED = 'subscribe_failed';

const DEFAULT_MIN_INTERVAL_FLOOR_SECONDS = 1;
const DEFAULT_MAX_INTERVAL_CEILING_SECONDS = 300;
const DEFAULT_INCLUDE_EVENTS = true;

const UNCORRELATED = '00000000-0000-0000-0000-000000000000';

export function buildClusterEventPayload(
  nodeId: bigint,
  event: {
    endpointId: number;
    clusterId: number;
    eventId: number;
    eventNumber: bigint;
    priority: number;
    value: unknown;
  },
  seq: bigint,
  timestampIso: string,
): Record<string, unknown> {
  return {
    correlationId: UNCORRELATED,
    nodeId,
    endpointId: event.endpointId,
    clusterId: event.clusterId,
    eventId: event.eventId,
    eventNumber: event.eventNumber,
    priority: event.priority,
    ...(event.value === undefined ? {} : { payloadJson: encodeMatterValue(event.value as MatterValue) }),
    timestamp: timestampIso,
    seq,
  };
}

export function buildSubscriptionKeepAlivePayload(
  correlationId: string,
  subscriptionId: number,
  nodeId: bigint,
  endpointId: number,
  clusterId: number,
  timestampIso: string,
): Record<string, unknown> {
  return {
    correlationId,
    subscriptionId,
    nodeId,
    endpointId,
    clusterId,
    timestamp: timestampIso,
  };
}

export function buildSubscriptionEstablishedPayload(
  correlationId: string,
  subscriptionId: number,
  nodeId: bigint,
  endpointId: number,
  clusterId: number,
  grantedMaxIntervalSeconds: number,
  timestampIso: string,
): Record<string, unknown> {
  return {
    correlationId,
    subscriptionId,
    nodeId,
    endpointId,
    clusterId,
    grantedMaxIntervalSeconds,
    timestamp: timestampIso,
  };
}

export interface ClusterSubscribeDeps {
  readonly getController: () => MatterController | undefined;
  readonly emitData: (payload: unknown, dataKind: string) => Promise<boolean>;
  readonly log: (level: 'info' | 'warn' | 'error', message: string, fields?: Record<string, unknown>) => void;
}

interface OpenHandle {
  readonly close: () => Promise<void>;
  readonly live: () => boolean;
}

export class SubscriptionRegistry {
  private readonly open = new Map<string, { handle: OpenHandle; ticket: { revision: number } }>();
  private readonly revisions = new Map<string, number>();
  private revisionSequence = 0;
  private reportSeq = 0n;
  private eventSeq = 0n;

  nextReportSeq(): bigint {
    return ++this.reportSeq;
  }

  nextEventSeq(): bigint {
    return ++this.eventSeq;
  }

  static keyFor(
    nodeId: bigint,
    endpointId: number,
    clusterId: number,
    _attributeIds?: readonly number[],
  ): string {
    return `${nodeId}:${endpointId}:${clusterId}`;
  }

  reserve(_nodeId: bigint, key: string): { revision: number } {
    const revision = ++this.revisionSequence;
    this.revisions.set(key, revision);
    return { revision };
  }

  isCurrent(_nodeId: bigint, key: string, ticket: { revision: number }): boolean {
    return this.revisions.get(key) === ticket.revision;
  }

  release(nodeId: bigint, key: string, ticket: { revision: number }): void {
    if (!this.isCurrent(nodeId, key, ticket)) return;
    const owner = this.open.get(key);
    if (owner === undefined) this.revisions.delete(key);
    else this.revisions.set(key, owner.ticket.revision);
  }

  async replace(
    nodeId: bigint,
    key: string,
    handle: OpenHandle,
    ticket: { revision: number },
  ): Promise<void> {
    if (!this.isCurrent(nodeId, key, ticket)) {
      await handle.close().catch(() => undefined);
      return;
    }
    const previous = this.open.get(key);
    this.open.set(key, { handle, ticket });
    if (previous !== undefined) {
      await previous.handle.close().catch(() => undefined);
    }
  }

  get size(): number {
    return this.open.size;
  }

  isReestablishing(nodeId: bigint): boolean {
    const prefix = `${nodeId}:`;
    for (const [key, owner] of this.open) {
      if (key.startsWith(prefix) && !owner.handle.live()) return true;
    }
    return false;
  }

  async forgetNode(nodeId: bigint): Promise<void> {
    const prefix = `${nodeId}:`;
    const handles: { close: () => Promise<void> }[] = [];
    for (const key of this.revisions.keys()) {
      if (key.startsWith(prefix)) this.revisions.delete(key);
    }
    for (const [key, handle] of this.open) {
      if (key.startsWith(prefix)) {
        this.open.delete(key);
        handles.push(handle.handle);
      }
    }
    await Promise.all(handles.map(handle => handle.close().catch(() => undefined)));
  }

  async closeAll(): Promise<void> {
    const handles = [...this.open.values()].map(owner => owner.handle);
    this.open.clear();
    this.revisions.clear();
    await Promise.all(handles.map(handle => handle.close().catch(() => undefined)));
  }
}

interface SubscribeRequest {
  readonly correlationId: string;
  readonly nodeId: bigint;
  readonly endpointId: number;
  readonly clusterId: number;
  readonly attributeIds: readonly number[] | undefined;
  readonly minIntervalFloorSeconds: number;
  readonly maxIntervalCeilingSeconds: number;
  readonly includeEvents: boolean;
}

interface SubscriptionOutcome {
  subscriptionId: number;
  maxIntervalSeconds: number;
}

type InFlightSubscribes = Map<
  string,
  {
    promise: Promise<SubscriptionOutcome>;
    ticket: { revision: number };
  }
>;

interface SubscribeContext {
  readonly deps: ClusterSubscribeDeps;
  readonly registry: SubscriptionRegistry;
  readonly inFlight: InFlightSubscribes;
  readonly request: SubscribeRequest;
  readonly scopeKey: string;
  readonly joinKey: string;
  readonly startedAt: number;
}

interface Ownership {
  fail?: (reason: unknown) => void;
  ticket?: { revision: number };
}

interface EstablishState {
  established: { subscriptionId: number } | undefined;
  readonly queued: (() => void)[];
  readonly queuedEventAnswers: ((delivered: boolean) => void)[];
}

function parseSubscribeRequest(payloadJson: string | undefined): SubscribeRequest {
  const payload = parsePayload(payloadJson);
  const correlationId = readString(payload, 'correlationId');
  const nodeId = readBigInt(payload, 'nodeId');
  const endpointId = readUint(payload, 'endpointId', UINT16_MAX);
  const clusterId = readUint(payload, 'clusterId', UINT32_MAX);
  const attributeIds = readOptionalUintArray(payload, 'attributeIds', UINT32_MAX);
  const minIntervalFloorSeconds = readOptionalUint(
    payload,
    'minIntervalFloorSeconds',
    UINT16_MAX,
    DEFAULT_MIN_INTERVAL_FLOOR_SECONDS,
  );
  const maxIntervalCeilingSeconds = readOptionalUint(
    payload,
    'maxIntervalCeilingSeconds',
    UINT16_MAX,
    DEFAULT_MAX_INTERVAL_CEILING_SECONDS,
  );
  const includeEvents = readOptionalBoolean(payload, 'includeEvents', DEFAULT_INCLUDE_EVENTS);
  return {
    correlationId,
    nodeId,
    endpointId,
    clusterId,
    attributeIds,
    minIntervalFloorSeconds,
    maxIntervalCeilingSeconds,
    includeEvents,
  };
}

function answerQueuedEvents(answers: readonly ((delivered: boolean) => void)[]): void {
  for (const answer of answers) answer(false);
}

function subscribeSuccess(
  request: SubscribeRequest,
  subscriptionId: number,
  startedAt: number,
): AdapterCommandResponse {
  const { correlationId, nodeId, endpointId, clusterId } = request;
  return {
    correlationId,
    success: true,
    payloadJson: encodeResponsePayload({
      correlationId,
      success: true,
      nodeId,
      endpointId,
      clusterId,
      subscriptionId,
      durationMs: performance.now() - startedAt,
    }),
    durationMs: performance.now() - startedAt,
  };
}

function emitJoinedEstablished(
  ctx: SubscribeContext,
  joinedTicket: { revision: number },
  shared: SubscriptionOutcome,
): void {
  const { deps, registry, request, scopeKey } = ctx;
  const { correlationId, nodeId, endpointId, clusterId } = request;
  void Promise.resolve()
    .then(async () => {
      if (!registry.isCurrent(nodeId, scopeKey, joinedTicket)) return false;
      return deps.emitData(
        buildSubscriptionEstablishedPayload(
          correlationId,
          shared.subscriptionId,
          nodeId,
          endpointId,
          clusterId,
          shared.maxIntervalSeconds,
          new Date().toISOString(),
        ),
        MatterDataKind.SubscriptionEstablished,
      );
    })
    .catch(error => {
      deps.log('warn', 'subscription-established frame could not be emitted for a joined subscribe', {
        error: String(error),
      });
    });
}

async function joinInFlightSubscribe(
  ctx: SubscribeContext,
  joinable: { promise: Promise<SubscriptionOutcome>; ticket: { revision: number } },
): Promise<AdapterCommandResponse> {
  const { registry, request, scopeKey, startedAt } = ctx;
  const shared = await joinable.promise;
  if (!registry.isCurrent(request.nodeId, scopeKey, joinable.ticket)) {
    throw new Error('subscription establish was superseded');
  }
  emitJoinedEstablished(ctx, joinable.ticket, shared);
  return subscribeSuccess(request, shared.subscriptionId, startedAt);
}

function emitReportFrame(
  ctx: SubscribeContext,
  state: EstablishState,
  report: { endpointId: number; clusterId: number; attributeId: number; value: unknown },
): void {
  const { deps, registry, request } = ctx;
  const { correlationId, nodeId } = request;
  const subscriptionId = state.established?.subscriptionId ?? 0;
  void Promise.resolve()
    .then(async () =>
      deps.emitData(
        {
          correlationId,
          subscriptionId,
          nodeId,
          endpointId: report.endpointId,
          clusterId: report.clusterId,
          attributeId: report.attributeId,
          valueJson: encodeMatterValue(report.value as MatterValue),
          timestamp: new Date().toISOString(),
          seq: registry.nextReportSeq(),
        },
        MatterDataKind.ClusterSubscribeEvent,
      ),
    )
    .then(delivered => {
      if (!delivered) {
        deps.log('warn', 'subscription report dropped: no live session', {
          nodeId: String(nodeId),
          clusterId: report.clusterId,
          attributeId: report.attributeId,
        });
      }
    })
    .catch(error => {
      deps.log('warn', 'subscription report could not be emitted', { error: String(error) });
    });
}

function emitKeepAliveFrame(ctx: SubscribeContext, state: EstablishState): void {
  const { deps, request } = ctx;
  const { correlationId, nodeId, endpointId, clusterId } = request;
  void Promise.resolve()
    .then(async () =>
      deps.emitData(
        buildSubscriptionKeepAlivePayload(
          correlationId,
          state.established?.subscriptionId ?? 0,
          nodeId,
          endpointId,
          clusterId,
          new Date().toISOString(),
        ),
        MatterDataKind.SubscriptionKeepAlive,
      ),
    )
    .then(delivered => {
      if (!delivered) {
        deps.log('warn', 'subscription keep-alive dropped: no live session', {
          nodeId: String(nodeId),
          clusterId,
        });
      }
    })
    .catch(error => {
      deps.log('warn', 'subscription keep-alive could not be emitted', { error: String(error) });
    });
}

function emitEventFrame(
  ctx: SubscribeContext,
  event: {
    endpointId: number;
    clusterId: number;
    eventId: number;
    eventNumber: bigint;
    priority: number;
    value: unknown;
  },
): Promise<boolean> {
  const { deps, registry, request } = ctx;
  const { nodeId } = request;
  return Promise.resolve()
    .then(async () =>
      deps.emitData(
        buildClusterEventPayload(nodeId, event, registry.nextEventSeq(), new Date().toISOString()),
        MatterDataKind.ClusterEvent,
      ),
    )
    .then(delivered => {
      if (!delivered) {
        deps.log('warn', 'cluster event dropped: no live session', {
          nodeId: String(nodeId),
          clusterId: event.clusterId,
          eventId: event.eventId,
        });
      }
      return delivered;
    })
    .catch(error => {
      deps.log('warn', 'cluster event could not be emitted', { error: String(error) });
      return false;
    });
}

function subscriptionSinks(
  ctx: SubscribeContext,
  state: EstablishState,
  ticket: { revision: number },
): ClusterSubscriptionSinks {
  const onReport: ClusterSubscriptionSinks['onReport'] = report => {
    if (state.established === undefined) {
      state.queued.push(() => emitReportFrame(ctx, state, report));
      return;
    }
    emitReportFrame(ctx, state, report);
  };
  const onEvent = (event: ClusterEventReport): Promise<boolean> => {
    if (state.established === undefined) {
      return new Promise<boolean>(resolve => {
        state.queuedEventAnswers.push(resolve);
        state.queued.push(() => resolve(emitEventFrame(ctx, event)));
      });
    }
    return emitEventFrame(ctx, event);
  };
  return {
    onReport,
    ...(ctx.request.includeEvents ? { onEvent } : {}),
    onKeepAlive: () => emitKeepAliveFrame(ctx, state),
    onReestablished: established => {
      if (state.established === undefined || !ctx.registry.isCurrent(ctx.request.nodeId, ctx.scopeKey, ticket)) return;
      state.established = { subscriptionId: established.subscriptionId };
      emitFreshEstablished(ctx, established);
    },
  };
}

function emitFreshEstablished(ctx: SubscribeContext, subscription: SubscriptionOutcome): void {
  const { deps, request } = ctx;
  const { correlationId, nodeId, endpointId, clusterId } = request;
  void Promise.resolve()
    .then(async () => {
      return deps.emitData(
        buildSubscriptionEstablishedPayload(
          correlationId,
          subscription.subscriptionId,
          nodeId,
          endpointId,
          clusterId,
          subscription.maxIntervalSeconds,
          new Date().toISOString(),
        ),
        MatterDataKind.SubscriptionEstablished,
      );
    })
    .then(delivered => {
      if (!delivered) {
        deps.log('warn', 'subscription-established frame dropped: no live session', {
          nodeId: String(nodeId),
          clusterId,
          grantedMaxIntervalSeconds: subscription.maxIntervalSeconds,
        });
      }
    })
    .catch(error => {
      deps.log('warn', 'subscription-established frame could not be emitted', { error: String(error) });
    });
}

function scheduleQueuedFlush(
  ctx: SubscribeContext,
  state: EstablishState,
  registryTicket: { revision: number },
): void {
  const { deps, registry, request, scopeKey } = ctx;
  const flush = state.queued.splice(0);
  setImmediate(() => {
    if (!registry.isCurrent(request.nodeId, scopeKey, registryTicket)) {
      answerQueuedEvents(state.queuedEventAnswers);
      return;
    }
    for (const send of flush) {
      try {
        send();
      } catch (error) {
        deps.log('warn', 'a primed subscription frame could not be built', {
          error: String(error),
        });
      }
    }
  });
}

async function establishSubscribe(
  ctx: SubscribeContext,
  controller: MatterController,
  ownership: Ownership,
  queuedEventAnswers: ((delivered: boolean) => void)[],
): Promise<AdapterCommandResponse> {
  const { registry, inFlight, request, scopeKey, joinKey, startedAt } = ctx;
  const { nodeId } = request;
  const registryTicket = registry.reserve(nodeId, scopeKey);
  ownership.ticket = registryTicket;

  let settle!: (value: SubscriptionOutcome) => void;
  const outcome = new Promise<SubscriptionOutcome>((resolve, reject) => {
    settle = resolve;
    ownership.fail = reject;
  });
  void outcome.catch(() => undefined);
  inFlight.set(joinKey, { promise: outcome, ticket: registryTicket });

  const state: EstablishState = { established: undefined, queued: [], queuedEventAnswers };
  const subscription = await controller.subscribeCluster(
    nodeId,
    request.endpointId,
    request.clusterId,
    request.attributeIds,
    request.minIntervalFloorSeconds,
    request.maxIntervalCeilingSeconds,
    subscriptionSinks(ctx, state, registryTicket),
  );

  state.established = subscription;
  await registry.replace(nodeId, scopeKey, subscription, registryTicket);
  if (!registry.isCurrent(nodeId, scopeKey, registryTicket)) {
    answerQueuedEvents(queuedEventAnswers);
    throw new Error('subscription establish was superseded');
  }
  settle({ subscriptionId: subscription.subscriptionId, maxIntervalSeconds: subscription.maxIntervalSeconds });

  emitFreshEstablished(ctx, subscription);
  if (state.queued.length > 0) scheduleQueuedFlush(ctx, state, registryTicket);
  return subscribeSuccess(request, subscription.subscriptionId, startedAt);
}

function refusalWhenNoRoute(
  deps: ClusterSubscribeDeps,
  controller: MatterController,
  request: SubscribeRequest,
  startedAt: number,
): AdapterCommandResponse | undefined {
  if (controller.holdsNoRoute(request.nodeId) !== true) return undefined;
  const { correlationId, nodeId, endpointId, clusterId } = request;
  deps.log('warn', 'refusing a subscribe to a node matter.js has no route to', {
    nodeId: nodeId.toString(),
    endpointId,
    clusterId,
    hint: 'no session, no address and no reachable service; the plugin subscribes again on its next stale check',
  });
  return typedFailure(
    correlationId,
    { nodeId, endpointId, clusterId, subscriptionId: 0 },
    HandlerErrorCode.PeerUnreachable,
    'matter.js holds no session, no address and no reachable service for the node',
    startedAt,
  );
}

function joinKeyOf(request: SubscribeRequest, scopeKey: string): string {
  const attributeTerm = request.attributeIds === undefined ? '*' : [...request.attributeIds].join(',');
  return `${scopeKey}|${attributeTerm}|${request.minIntervalFloorSeconds}|${request.maxIntervalCeilingSeconds}|${request.includeEvents}`;
}

export function createClusterSubscribeHandler(
  deps: ClusterSubscribeDeps,
  registry: SubscriptionRegistry,
): MatterCommandHandler {
  const inFlight: InFlightSubscribes = new Map();

  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let request: SubscribeRequest;
    try {
      request = parseSubscribeRequest(command.payloadJson);
    } catch (error) {
      return invalidPayload(command, error, 'cluster.subscribe', startedAt);
    }

    const { correlationId, nodeId, endpointId, clusterId, attributeIds } = request;
    const identity = { nodeId, endpointId, clusterId };

    const controller = deps.getController();
    if (controller === undefined) {
      return typedFailure(
        correlationId,
        { ...identity, subscriptionId: 0 },
        HandlerErrorCode.NotReady,
        'the Matter controller is not ready yet',
        startedAt,
      );
    }

    const refusal = refusalWhenNoRoute(deps, controller, request, startedAt);
    if (refusal !== undefined) return refusal;

    const scopeKey = SubscriptionRegistry.keyFor(nodeId, endpointId, clusterId, attributeIds);
    const joinKey = joinKeyOf(request, scopeKey);
    const ctx: SubscribeContext = { deps, registry, inFlight, request, scopeKey, joinKey, startedAt };

    const ownership: Ownership = {};
    const queuedEventAnswers: ((delivered: boolean) => void)[] = [];

    try {
      const joinable = inFlight.get(joinKey);
      if (joinable !== undefined && registry.isCurrent(nodeId, scopeKey, joinable.ticket)) {
        return await joinInFlightSubscribe(ctx, joinable);
      }
      if (joinable !== undefined) inFlight.delete(joinKey);

      return await establishSubscribe(ctx, controller, ownership, queuedEventAnswers);
    } catch (error) {
      answerQueuedEvents(queuedEventAnswers);
      ownership.fail?.(error);
      if (ownership.ticket !== undefined) registry.release(nodeId, scopeKey, ownership.ticket);
      return typedFailure(
        correlationId,
        { ...identity, subscriptionId: 0 },
        peerFailureCode(error, SUBSCRIBE_FAILED),
        safeMessage(error, 'the subscription could not be established'),
        startedAt,
      );
    } finally {
      if (ownership.fail !== undefined && inFlight.get(joinKey)?.ticket === ownership.ticket) inFlight.delete(joinKey);
    }
  };
}
