import { Environment } from '@matter/main';
import { SessionProtocol } from '@reeve-iot/workload-client';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import { serializeDataEnvelope } from '../../src/session/dataEnvelopeJson.js';
import { createClusterInvokeHandler } from '../../src/session/handlers/clusterInvoke.js';
import { createClusterReadHandler } from '../../src/session/handlers/clusterRead.js';
import { createClusterWriteHandler } from '../../src/session/handlers/clusterWrite.js';
import { SubscriptionRegistry, createClusterSubscribeHandler } from '../../src/session/handlers/clusterSubscribe.js';
import { createCommissionHandler, createDecommissionHandler } from '../../src/session/handlers/commissioning.js';
import type { Closeable } from '../e2e/teardown.js';

const WILDCARD_ENDPOINT = 0xffff;
const WILDCARD_CLUSTER = 0xffffffff;
const WAIT_TIMEOUT_MS = 30_000;

export interface EmittedFrame {
  readonly dataKind: string;
  readonly payload: Readonly<Record<string, unknown>>;
}

export interface HandlerResult {
  readonly success: boolean;
  readonly correlationId: string;
  readonly payloadJson?: string;
  readonly errorMessage?: string;
}

export interface Commissioned {
  readonly nodeId: bigint;
  readonly vendorId: number;
  readonly productId: number;
  readonly deviceTypeId: number;
}

const TAGGED_BIGINT = /"bigint:(-?\d+)"/g;
const INTEGER_SOURCE = /^-?\d+$/;

export function wireJson(payload: unknown, indent?: number): string {
  return JSON.stringify(payload, (_key, value: unknown) => (typeof value === 'bigint' ? `bigint:${value}` : value), indent)
    .replace(TAGGED_BIGINT, '$1');
}

export function parseExact(json: string): unknown {
  return JSON.parse(json, (_key, value: unknown, context?: { source?: string }) =>
    typeof value === 'number' && !Number.isSafeInteger(value) && INTEGER_SOURCE.test(context?.source ?? '')
      ? BigInt(context!.source!)
      : value);
}

function nodeIdOf(payloadJson: string): bigint {
  const match = /"nodeId":"?(\d+)/.exec(payloadJson);
  if (match === null) throw new Error(`no nodeId in ${payloadJson}`);
  return BigInt(match[1]!);
}

export interface CommissionableDevice {
  readonly qrPayload: string;
  log(): string;
}

const DEVICE_LOG_TAIL_LINES = 80;

export class AdapterRig {
  readonly frames: EmittedFrame[] = [];
  #sequence = 0;
  readonly #frameWaiters = new Set<() => void>();

  private constructor(
    readonly controller: MatterController,
    readonly registry: SubscriptionRegistry,
  ) {}

  static async start(teardown: Closeable[]): Promise<AdapterRig> {
    const environment = new Environment('chip-rig', Environment.default);
    environment.vars.set('storage.path', `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/controller`);
    const node = await createControllerNode({ environment, port: 0, log: () => {} });
    await node.start();
    teardown.push({ what: 'the controller node', close: () => node.close() });
    const registry = new SubscriptionRegistry();
    teardown.push({ what: 'the subscription registry', close: () => registry.closeAll() });
    const controller = new MatterController({ node, log: () => {}, attestationMode: 'test' });
    return new AdapterRig(controller, registry);
  }

  #command(commandKind: string, payload: Readonly<Record<string, unknown>>) {
    this.#sequence += 1;
    return {
      commandKind,
      correlationId: `frame-${this.#sequence}`,
      payloadJson: wireJson({ correlationId: `payload-${this.#sequence}`, ...payload }),
    };
  }

  async commission(device: CommissionableDevice): Promise<Commissioned> {
    const response = (await createCommissionHandler(() => this.controller)(
      this.#command('matter.commission', { setupPayload: device.qrPayload, timeoutSeconds: 120 }),
      new AbortController().signal,
    )) as HandlerResult;
    if (!response.success) {
      const tail = device.log().split('\n').slice(-DEVICE_LOG_TAIL_LINES).join('\n');
      throw new Error(`commissioning failed: ${response.errorMessage}\nThe device's last ${DEVICE_LOG_TAIL_LINES} log lines:\n${tail}`);
    }
    const { vendorId, productId, deviceTypeId } = JSON.parse(response.payloadJson!) as Omit<Commissioned, 'nodeId'>;
    return { nodeId: nodeIdOf(response.payloadJson!), vendorId, productId, deviceTypeId };
  }

  async read(nodeId: bigint, endpointId: number, clusterId: number, attributeIds?: readonly number[]) {
    const { attributeValuesJson } = await this.#read(nodeId, endpointId, clusterId, attributeIds);
    return parseExact(attributeValuesJson) as Record<string, unknown>;
  }

  async readFailures(nodeId: bigint, endpointId: number, clusterId: number): Promise<Record<string, string>> {
    const { attributeStatusesJson } = await this.#read(nodeId, endpointId, clusterId);
    return attributeStatusesJson === undefined ? {} : (JSON.parse(attributeStatusesJson) as Record<string, string>);
  }

  async #read(nodeId: bigint, endpointId: number, clusterId: number, attributeIds?: readonly number[]) {
    const response = (await createClusterReadHandler(() => this.controller)(
      this.#command('matter.cluster.read', {
        nodeId,
        endpointId,
        clusterId,
        ...(attributeIds === undefined ? {} : { attributeIds }),
      }),
      new AbortController().signal,
    )) as HandlerResult;
    if (!response.success) {
      throw new Error(`read of ${endpointId}/0x${clusterId.toString(16)} failed: ${response.errorMessage}`);
    }
    return JSON.parse(response.payloadJson!) as { attributeValuesJson: string; attributeStatusesJson?: string };
  }

  async invoke(
    nodeId: bigint,
    endpointId: number,
    clusterId: number,
    commandId: number,
    fields: Readonly<Record<string, unknown>> = {},
    timedInvokeTimeoutMs?: number,
  ): Promise<HandlerResult> {
    return (await createClusterInvokeHandler(() => this.controller)(
      this.#command('matter.cluster.invoke', {
        nodeId,
        endpointId,
        clusterId,
        commandId,
        commandJson: wireJson(fields),
        ...(timedInvokeTimeoutMs === undefined ? {} : { timedInvokeTimeoutMs }),
      }),
      new AbortController().signal,
    )) as HandlerResult;
  }

  async write(
    nodeId: bigint,
    endpointId: number,
    clusterId: number,
    attributeId: number,
    value: unknown,
  ): Promise<HandlerResult> {
    return (await createClusterWriteHandler(() => this.controller)(
      this.#command('matter.cluster.write', {
        nodeId,
        endpointId,
        clusterId,
        attributeId,
        valueJson: JSON.stringify(value),
      }),
      new AbortController().signal,
    )) as HandlerResult;
  }

  async subscribeAll(nodeId: bigint): Promise<HandlerResult> {
    const handler = createClusterSubscribeHandler(
      {
        getController: () => this.controller,
        emitData: async (payload, dataKind) => {
          serializeDataEnvelope(SessionProtocol.createData(payload, dataKind));
          this.frames.push({ dataKind, payload: payload as Record<string, unknown> });
          for (const wake of this.#frameWaiters) wake();
          return true;
        },
        log: () => {},
      },
      this.registry,
    );
    return (await handler(
      this.#command('matter.cluster.subscribe', {
        nodeId,
        endpointId: WILDCARD_ENDPOINT,
        clusterId: WILDCARD_CLUSTER,
        minIntervalFloorSeconds: 0,
        maxIntervalCeilingSeconds: 10,
      }),
      new AbortController().signal,
    )) as HandlerResult;
  }

  async decommission(nodeId: bigint): Promise<HandlerResult> {
    return (await createDecommissionHandler(() => this.controller)(
      this.#command('matter.decommission', { nodeId }),
      new AbortController().signal,
    )) as HandlerResult;
  }

  async waitForFrame(
    predicate: (frame: EmittedFrame) => boolean,
    what: string,
    after = 0,
    timeoutMs = WAIT_TIMEOUT_MS,
  ): Promise<EmittedFrame> {
    const deadline = Date.now() + timeoutMs;
    for (;;) {
      const found = this.frames.slice(after).find(predicate);
      if (found !== undefined) return found;
      const remaining = deadline - Date.now();
      if (remaining <= 0) {
        const seen = this.frames.slice(after).map(f => `${f.dataKind} ${wireJson(f.payload)}`).join('\n');
        throw new Error(`timed out waiting for ${what}. Frames since the mark:\n${seen}`);
      }
      await new Promise<void>(resolve => {
        const wake = (): void => {
          clearTimeout(timer);
          this.#frameWaiters.delete(wake);
          resolve();
        };
        const timer = setTimeout(wake, remaining);
        this.#frameWaiters.add(wake);
      });
    }
  }
}
