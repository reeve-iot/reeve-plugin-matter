import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

import { Matter } from '@matter/model';
import { expect } from 'vitest';

import { type AdapterRig, type EmittedFrame, parseExact, wireJson } from './AdapterRig.js';

export const CAPTURE_DIRECTORY_ENV = 'MATTER_CHIP_CAPTURE_DIR';

export const ROOT_ENDPOINT = 0;
export const DESCRIPTOR = 0x001d;
const DESCRIPTOR_DEVICE_TYPE_LIST = 0x0000;
const DESCRIPTOR_SERVER_LIST = 0x0001;
const DESCRIPTOR_CLIENT_LIST = 0x0002;
const DESCRIPTOR_PARTS_LIST = 0x0003;
const DEVICE_TYPE_STRUCT_DEVICE_TYPE = '0';
const ATTRIBUTE_LIST = 0xfffb;
const LIST_GLOBALS = [0xfff8, 0xfff9, ATTRIBUTE_LIST];

const ICD_MANAGEMENT = 0x0046;
const NETWORK_COMMISSIONING = 0x0031;
const NETWORKS = 0x0001;
const LAST_NETWORK_ID = 0x0006;
const GENERAL_DIAGNOSTICS = 0x0033;
const NETWORK_INTERFACES = 0x0000;
const ETHERNET_NETWORK_DIAGNOSTICS = 0x0037;
const ETHERNET_TRAFFIC_COUNTERS = [0x0002, 0x0003, 0x0004, 0x0005, 0x0006, 0x0008];

export const REPORT = 'matterClusterSubscribeEvent';
export const EVENT = 'matterClusterEvent';

export type Descriptor = Record<string, unknown>;
export type EndpointTree = Map<number, Descriptor>;

export interface Capture {
  readonly reads: Record<string, Record<string, unknown>>;
  readonly reports: Record<string, string[]>;
  readonly events: Record<string, string[]>;
}

interface Recorded {
  readonly endpoints: ReadonlySet<number>;
  readonly reads: Record<string, Record<string, unknown>>;
}

export const valueOf = (values: Record<string, unknown>, attributeId: number): unknown => values[String(attributeId)];

export function deviceTypesIn(descriptor: Descriptor): number[] {
  const list = valueOf(descriptor, DESCRIPTOR_DEVICE_TYPE_LIST) as Record<string, unknown>[];
  return list.map(entry => Number(entry[DEVICE_TYPE_STRUCT_DEVICE_TYPE]));
}

export const serversIn = (descriptor: Descriptor): number[] => valueOf(descriptor, DESCRIPTOR_SERVER_LIST) as number[];

export const clientsIn = (descriptor: Descriptor): number[] => valueOf(descriptor, DESCRIPTOR_CLIENT_LIST) as number[];

export const partsIn = (descriptor: Descriptor): number[] => valueOf(descriptor, DESCRIPTOR_PARTS_LIST) as number[];

export function specDeviceType(name: string) {
  const deviceType = Matter.deviceTypes.find(candidate => candidate.name === name);
  expect(deviceType, `the device type ${name} in the Matter specification model`).toBeDefined();
  return deviceType!;
}

const MANDATORY = new Set(['M']);
const MANDATORY_ON_AN_ACTIVE_NODE = new Set(['M', 'Active', 'Active, O']);

export type NodeActivity = 'always-active' | 'intermittently-connected';

export function required(
  name: string,
  element: 'serverCluster' | 'clientCluster' | 'deviceType',
  activity: NodeActivity,
): number[] {
  const conformances = activity === 'always-active' ? MANDATORY_ON_AN_ACTIVE_NODE : MANDATORY;
  return specDeviceType(name).requirements
    .filter(requirement => requirement.element === element && conformances.has(requirement.conformance.toString()))
    .map(requirement => Number(requirement.id));
}

export function requiredServersOf(deviceTypeId: number, activity: NodeActivity): number[] {
  const deviceType = Matter.deviceTypes.find(candidate => candidate.id === deviceTypeId);
  expect(deviceType, `the device type ${deviceTypeId} in the Matter specification model`).toBeDefined();
  return required(deviceType!.name, 'serverCluster', activity);
}

const ACCESS_CONTROL = 0x001f;
const ACL = 0x0000;
const ACL_SUBJECTS = '3';

export async function controllerNodeIds(rig: AdapterRig, nodeId: bigint): Promise<bigint[]> {
  const entries = valueOf(await rig.read(nodeId, ROOT_ENDPOINT, ACCESS_CONTROL, [ACL]), ACL) as Record<string, unknown>[];
  return entries.flatMap(entry => ((entry[ACL_SUBJECTS] as (bigint | number)[] | null) ?? []).map(BigInt));
}

export const definedBySpecification = (deviceTypeId: number): boolean =>
  Matter.deviceTypes.some(candidate => candidate.id === deviceTypeId);

export const isReport = (endpointId: number, clusterId: number, attributeId: number, valueJson: string) =>
  (frame: EmittedFrame): boolean =>
    frame.dataKind === REPORT
    && frame.payload['endpointId'] === endpointId
    && frame.payload['clusterId'] === clusterId
    && frame.payload['attributeId'] === attributeId
    && frame.payload['valueJson'] === valueJson;

export const isEvent = (endpointId: number, clusterId: number, eventId: number) =>
  (frame: EmittedFrame): boolean =>
    frame.dataKind === EVENT
    && frame.payload['endpointId'] === endpointId
    && frame.payload['clusterId'] === clusterId
    && frame.payload['eventId'] === eventId;

export const eventFields = (frame: EmittedFrame): Record<string, unknown> =>
  parseExact(frame.payload['payloadJson'] as string) as Record<string, unknown>;

export async function unreadableAttributes(rig: AdapterRig, nodeId: bigint, tree: EndpointTree): Promise<string[]> {
  const unreadable: string[] = [];
  for (const [endpointId, descriptor] of tree) {
    for (const clusterId of serversIn(descriptor)) {
      const failures = await rig.readFailures(nodeId, endpointId, clusterId);
      unreadable.push(...Object.keys(failures).map(attributeId => `${endpointId}/${clusterId}/${attributeId}`));
    }
  }
  return unreadable;
}

export async function scalarAttributesOf(
  rig: AdapterRig,
  nodeId: bigint,
  clustersByEndpoint: ReadonlyMap<number, readonly number[]>,
): Promise<string[]> {
  const names: string[] = [];
  for (const [endpointId, clusters] of clustersByEndpoint) {
    for (const clusterId of clusters) {
      const listed = valueOf(await rig.read(nodeId, endpointId, clusterId, [ATTRIBUTE_LIST]), ATTRIBUTE_LIST) as number[];
      names.push(...listed.filter(id => !LIST_GLOBALS.includes(id)).map(id => `${endpointId}/${clusterId}/${id}`));
    }
  }
  return names;
}

const WAKE_ON_LAN = 0x0503;
const WAKE_ON_LAN_MAC_ADDRESS = 0x0000;
const WAKE_ON_LAN_LINK_LOCAL_ADDRESS = 0x0001;

const HOST_ATTRIBUTES = new Map<number, readonly number[]>([
  [NETWORK_COMMISSIONING, [NETWORKS, LAST_NETWORK_ID]],
  [GENERAL_DIAGNOSTICS, [NETWORK_INTERFACES]],
  [ETHERNET_NETWORK_DIAGNOSTICS, ETHERNET_TRAFFIC_COUNTERS],
  [WAKE_ON_LAN, [WAKE_ON_LAN_MAC_ADDRESS, WAKE_ON_LAN_LINK_LOCAL_ADDRESS]],
]);

const describesTheHost = (clusterId: unknown, attributeId: unknown): boolean =>
  HOST_ATTRIBUTES.get(Number(clusterId))?.includes(Number(attributeId)) ?? false;

export class NodeCapture {
  readonly #rig: AdapterRig;
  readonly #nodeId: bigint;
  readonly #entries = new Map<string, Recorded>();
  #failed = false;

  constructor(rig: AdapterRig, nodeId: bigint) {
    this.#rig = rig;
    this.#nodeId = nodeId;
  }

  async descriptorOf(endpointId: number): Promise<Descriptor> {
    return this.#rig.read(this.#nodeId, endpointId, DESCRIPTOR);
  }

  async activity(): Promise<NodeActivity> {
    return serversIn(await this.descriptorOf(ROOT_ENDPOINT)).includes(ICD_MANAGEMENT)
      ? 'intermittently-connected'
      : 'always-active';
  }

  async tree(endpointId: number): Promise<EndpointTree> {
    const tree: EndpointTree = new Map();
    const pending = [endpointId];
    while (pending.length > 0) {
      const next = pending.shift()!;
      if (tree.has(next)) continue;
      const descriptor = await this.descriptorOf(next);
      tree.set(next, descriptor);
      pending.push(...partsIn(descriptor));
    }
    return tree;
  }

  async record(name: string, tree: EndpointTree): Promise<void> {
    this.#entries.set(name, { endpoints: new Set(tree.keys()), reads: await this.#readEveryCluster(tree) });
  }

  noteFailure(): void {
    this.#failed = true;
  }

  writeIfRequested(suite: string, expected: readonly string[]): void {
    const directory = process.env[CAPTURE_DIRECTORY_ENV];
    if (directory === undefined || directory === '') return;
    if (this.#failed) throw new Error(`the ${suite} capture was not written because a test failed`);
    const missing = expected.filter(name => !this.#entries.has(name));
    if (missing.length > 0) {
      throw new Error(
        `the ${suite} capture was not written: ${missing.length} of ${expected.length} entries not recorded; run the whole suite`,
      );
    }
    const captures: Record<string, Capture> = {};
    for (const [name, recorded] of this.#entries) {
      captures[name] = { reads: recorded.reads, ...this.#dataOn(recorded.endpoints) };
    }
    mkdirSync(directory, { recursive: true });
    writeFileSync(join(directory, `${suite}.json`), `${wireJson(captures, 2)}\n`);
  }

  async #readEveryCluster(tree: EndpointTree): Promise<Record<string, Record<string, unknown>>> {
    const values: Record<string, Record<string, unknown>> = {};
    for (const [endpointId, descriptor] of tree) {
      for (const clusterId of serversIn(descriptor)) {
        const attributes = await this.#rig.read(this.#nodeId, endpointId, clusterId);
        expect(Object.keys(attributes).length, `endpoint ${endpointId} cluster ${clusterId} answered a read`)
          .toBeGreaterThan(0);
        values[`${endpointId}/${clusterId}`] = Object.fromEntries(
          Object.entries(attributes).filter(([attributeId]) => !describesTheHost(clusterId, Number(attributeId))),
        );
      }
    }
    return values;
  }

  #dataOn(endpoints: ReadonlySet<number>): Pick<Capture, 'reports' | 'events'> {
    const reports: Record<string, string[]> = {};
    const events: Record<string, string[]> = {};
    for (const { dataKind, payload } of this.#rig.frames) {
      const endpointId = payload['endpointId'];
      if (typeof endpointId !== 'number' || !endpoints.has(endpointId)) continue;
      const clusterId = String(payload['clusterId']);
      if (dataKind === REPORT && !describesTheHost(payload['clusterId'], payload['attributeId'])) {
        (reports[`${endpointId}/${clusterId}/${String(payload['attributeId'])}`] ??= []).push(payload['valueJson'] as string);
      }
      if (dataKind === EVENT) {
        (events[`${endpointId}/${clusterId}/${String(payload['eventId'])}`] ??= []).push(payload['payloadJson'] as string);
      }
    }
    return { reports, events };
  }
}
