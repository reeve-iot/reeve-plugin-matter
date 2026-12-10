import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { ClusterEventReport, MatterController } from '../../matter/MatterController.js';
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

export class SubscriptionRegistry {
  private readonly open = new Map<string, { close: () => Promise<void> }>();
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
    if (this.isCurrent(nodeId, key, ticket) && !this.open.has(key)) this.revisions.delete(key);
  }

  async replace(
    nodeId: bigint,
    key: string,
    handle: { close: () => Promise<void> },
    ticket: { revision: number },
  ): Promise<void> {
    if (!this.isCurrent(nodeId, key, ticket)) {
      await handle.close().catch(() => undefined);
      return;
    }
    const previous = this.open.get(key);
    this.open.set(key, handle);
    if (previous !== undefined) {
      await previous.close().catch(() => undefined);
    }
  }

  get size(): number {
    return this.open.size;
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
        handles.push(handle);
      }
    }
    await Promise.all(handles.map(handle => handle.close().catch(() => undefined)));
  }

  async closeAll(): Promise<void> {
    const handles = [...this.open.values()];
    this.open.clear();
    this.revisions.clear();
    await Promise.all(handles.map(handle => handle.close().catch(() => undefined)));
  }
}

export function createClusterSubscribeHandler(
  deps: ClusterSubscribeDeps,
  registry: SubscriptionRegistry,
): MatterCommandHandler {
  const inFlight = new Map<
    string,
    {
      promise: Promise<{ subscriptionId: number; maxIntervalSeconds: number }>;
      ticket: { revision: number };
    }
  >();

  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    let endpointId: number;
    let clusterId: number;
    let attributeIds: readonly number[] | undefined;
    let minIntervalFloorSeconds: number;
    let maxIntervalCeilingSeconds: number;
    let includeEvents: boolean;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
      endpointId = readUint(payload, 'endpointId', UINT16_MAX);
      clusterId = readUint(payload, 'clusterId', UINT32_MAX);
      attributeIds = readOptionalUintArray(payload, 'attributeIds', UINT32_MAX);
      minIntervalFloorSeconds = readOptionalUint(
        payload,
        'minIntervalFloorSeconds',
        UINT16_MAX,
        DEFAULT_MIN_INTERVAL_FLOOR_SECONDS,
      );
      maxIntervalCeilingSeconds = readOptionalUint(
        payload,
        'maxIntervalCeilingSeconds',
        UINT16_MAX,
        DEFAULT_MAX_INTERVAL_CEILING_SECONDS,
      );
      includeEvents = readOptionalBoolean(payload, 'includeEvents', DEFAULT_INCLUDE_EVENTS);
    } catch (error) {
      return invalidPayload(command, error, 'cluster.subscribe', startedAt);
    }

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

    if (controller.holdsNoRoute(nodeId) === true) {
      deps.log('warn', 'subscribing to a node matter.js has no route to', {
        nodeId: nodeId.toString(),
        endpointId,
        clusterId,
        hint: 'the node is unreachable rather than asleep unless an address resolves shortly',
      });
    }

    const scopeKey = SubscriptionRegistry.keyFor(nodeId, endpointId, clusterId, attributeIds);
    const attributeTerm = attributeIds === undefined ? '*' : [...attributeIds].join(',');
    const joinKey = `${scopeKey}|${attributeTerm}|${minIntervalFloorSeconds}|${maxIntervalCeilingSeconds}|${includeEvents}`;

    let owned: { fail: (reason: unknown) => void } | undefined;
    let ownedTicket: { revision: number } | undefined;
    const queuedEventAnswers: ((delivered: boolean) => void)[] = [];

    try {
      const joinable = inFlight.get(joinKey);
      if (joinable !== undefined && registry.isCurrent(nodeId, scopeKey, joinable.ticket)) {
        const shared = await joinable.promise;
        if (!registry.isCurrent(nodeId, scopeKey, joinable.ticket)) {
          throw new Error('subscription establish was superseded');
        }

        void Promise.resolve()
          .then(async () => {
            if (!registry.isCurrent(nodeId, scopeKey, joinable.ticket)) return false;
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

        return {
          correlationId,
          success: true,
          payloadJson: encodeResponsePayload({
            correlationId,
            success: true,
            ...identity,
            subscriptionId: shared.subscriptionId,
            durationMs: performance.now() - startedAt,
          }),
          durationMs: performance.now() - startedAt,
        };
      }
      if (joinable !== undefined) inFlight.delete(joinKey);

      const registryTicket = registry.reserve(nodeId, scopeKey);
      ownedTicket = registryTicket;

      let settle!: (value: { subscriptionId: number; maxIntervalSeconds: number }) => void;
      const outcome = new Promise<{ subscriptionId: number; maxIntervalSeconds: number }>(
        (resolve, reject) => {
          settle = resolve;
          owned = { fail: reject };
        },
      );
      void outcome.catch(() => undefined);
      inFlight.set(joinKey, { promise: outcome, ticket: registryTicket });

      let established: { subscriptionId: number } | undefined;
      const queued: (() => void)[] = [];

      const emitReport = (report: {
        endpointId: number;
        clusterId: number;
        attributeId: number;
        value: unknown;
      }): void => {
        const subscriptionId = established?.subscriptionId ?? 0;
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
      };

      const emitKeepAlive = (): void => {
        void Promise.resolve()
          .then(async () =>
            deps.emitData(
              buildSubscriptionKeepAlivePayload(
                correlationId,
                established?.subscriptionId ?? 0,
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
      };

      const emitEvent = (event: {
        endpointId: number;
        clusterId: number;
        eventId: number;
        eventNumber: bigint;
        priority: number;
        value: unknown;
      }): Promise<boolean> => {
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
      };

      const subscription = await controller.subscribeCluster(
        nodeId,
        endpointId,
        clusterId,
        attributeIds,
        minIntervalFloorSeconds,
        maxIntervalCeilingSeconds,
        {
          onReport: report => {
            if (established === undefined) {
              queued.push(() => emitReport(report));
              return;
            }
            emitReport(report);
          },
          ...(includeEvents
            ? {
                onEvent: (event: ClusterEventReport) => {
                  if (established === undefined) {
                    return new Promise<boolean>(resolve => {
                      queuedEventAnswers.push(resolve);
                      queued.push(() => resolve(emitEvent(event)));
                    });
                  }
                  return emitEvent(event);
                },
              }
            : {}),
          onKeepAlive: emitKeepAlive,
        },
      );

      established = subscription;
      await registry.replace(nodeId, scopeKey, subscription, registryTicket);
      if (!registry.isCurrent(nodeId, scopeKey, registryTicket)) {
        for (const answer of queuedEventAnswers) answer(false);
        throw new Error('subscription establish was superseded');
      }
      settle({ subscriptionId: subscription.subscriptionId, maxIntervalSeconds: subscription.maxIntervalSeconds });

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

      if (queued.length > 0) {
        const flush = queued.splice(0);
        setImmediate(() => {
          if (!registry.isCurrent(nodeId, scopeKey, registryTicket)) {
            for (const answer of queuedEventAnswers) answer(false);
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

      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          ...identity,
          subscriptionId: subscription.subscriptionId,
          durationMs: performance.now() - startedAt,
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      for (const answer of queuedEventAnswers) answer(false);
      owned?.fail(error);
      if (ownedTicket !== undefined) registry.release(nodeId, scopeKey, ownedTicket);
      return typedFailure(
        correlationId,
        { ...identity, subscriptionId: 0 },
        peerFailureCode(error, SUBSCRIBE_FAILED),
        safeMessage(error, 'the subscription could not be established'),
        startedAt,
      );
    } finally {
      if (owned !== undefined && inFlight.get(joinKey)?.ticket === ownedTicket) inFlight.delete(joinKey);
    }
  };
}
