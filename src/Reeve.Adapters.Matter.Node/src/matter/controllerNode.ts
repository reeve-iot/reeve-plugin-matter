import { ControllerBehavior, Environment, FabricId, NetworkClient, NodeId, ServerNode, VendorId } from '@matter/main';
import type { ClientNode } from '@matter/main';

import { MATTER_STORAGE_NAMESPACE, type LogSink } from './environment.js';

export const REEVE_ADMIN_NODE_ID = 112233n;

export const REEVE_FABRIC_ID = 0x52454556n;

export const REEVE_ADMIN_VENDOR_ID = 0xfff1;

export const REEVE_FABRIC_LABEL = 'Reeve';

export interface ControllerNodeOptions {
  readonly environment: Environment;
  readonly port?: number;
  readonly ble?: boolean;
  readonly acceptsInboundSessions?: boolean;
  readonly commissioning?: { readonly passcode: number; readonly discriminator: number };
  readonly log: LogSink;
}

export function controllerNetworkConfig(
  port: number,
  acceptsInboundSessions = false,
): { port: number; ble: false; tcp: { incoming: boolean; outgoing: true } } {
  return { port, ble: false, tcp: { incoming: acceptsInboundSessions, outgoing: true } };
}

export class ControllerIdentityError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ControllerIdentityError';
  }
}

export async function createControllerNode(options: ControllerNodeOptions): Promise<ServerNode> {
  const node = await ServerNode.create({
    environment: options.environment,
    id: MATTER_STORAGE_NAMESPACE,
    network: controllerNetworkConfig(options.port ?? 5550, options.acceptsInboundSessions ?? false),
    ...(options.commissioning === undefined ? {} : { commissioning: options.commissioning }),
    basicInformation: {
      vendorId: VendorId(REEVE_ADMIN_VENDOR_ID),
      vendorName: REEVE_FABRIC_LABEL,
      productId: 1,
      productName: 'Reeve Matter Controller',
    },
  });

  try {
    node.behaviors.require(ControllerBehavior, {
      adminNodeId: NodeId(REEVE_ADMIN_NODE_ID),
      adminFabricId: FabricId(REEVE_FABRIC_ID),
      adminFabricLabel: REEVE_FABRIC_LABEL,
      nodeIdAssignment: 'random',
      ble: options.ble ?? false,
    });

    options.log('info', 'matter controller node created', {
      id: node.id,
      port: options.port ?? 5550,
      acceptsInboundSessions: options.acceptsInboundSessions ?? false,
      adminNodeId: String(REEVE_ADMIN_NODE_ID),
      bleCentral: node.stateOf(ControllerBehavior).ble === true,
    });

    return node;
  } catch (error) {
    await node.close().catch(() => undefined);
    throw error;
  }
}

export const MATTER_PEER_DEFAULT_SUBSCRIPTION = {
  keepSubscriptions: true,
  attributes: [
    { endpointId: 0, clusterId: 0x0028 },
    { endpointId: 0, clusterId: 0x0046 },
    { endpointId: 0, clusterId: 0x002a },
  ],
  events: [{ endpointId: 0, clusterId: 0x0028 }],
};

export async function narrowPeerSubscription(peer: ClientNode): Promise<void> {
  await peer.setStateOf(NetworkClient, { defaultSubscription: MATTER_PEER_DEFAULT_SUBSCRIPTION });
  await peer.setStateOf(NetworkClient, { autoSubscribe: true });
}

export async function narrowStoredPeerSubscriptions(node: ServerNode): Promise<void> {
  for (const peer of node.peers) {
    if (peer.peerAddress === undefined) continue;
    try {
      await peer.setStateOf(NetworkClient, { defaultSubscription: MATTER_PEER_DEFAULT_SUBSCRIPTION });
      await peer.setStateOf(NetworkClient, { autoSubscribe: true });
    } catch (error) {
      console.warn('could not narrow matter.js subscription for stored peer', { peerId: String(peer.peerAddress.nodeId), error: String(error) });
    }
  }
}

export interface ControllerFabric {
  readonly rootNodeId: bigint;
  readonly rootVendorId: number;
  readonly fabricId: bigint;
  readonly label: string;
  readonly globalId: string;
  readonly operationalNodeId: bigint;
}

export async function readControllerFabrics(node: ServerNode): Promise<ControllerFabric[]> {
  const { FabricManager } = await import('@matter/protocol');
  const { GlobalFabricId } = await import('@matter/types');
  return [...(node.env.get(FabricManager).fabrics ?? [])].map(fabric => ({
    rootNodeId: BigInt(fabric.rootNodeId),
    rootVendorId: Number(fabric.rootVendorId),
    fabricId: BigInt(fabric.fabricId),
    label: fabric.label,
    globalId: GlobalFabricId.strOf(fabric.globalId),
    operationalNodeId: BigInt(fabric.nodeId),
  }));
}

export function summariseFabrics(
  fabrics: readonly ControllerFabric[],
): { globalId: string; fabrics: number } | undefined {
  const first = fabrics[0];
  if (first === undefined) {
    return undefined;
  }
  return {
    globalId: first.globalId,
    fabrics: fabrics.length,
  };
}

export function assertControllerIdentity(fabrics: readonly ControllerFabric[], log: LogSink): void {
  if (fabrics.length === 0) {
    log('info', 'no fabric yet — controller identity will be asserted after the first commissioning');
    return;
  }

  const wrong = fabrics.filter(
    fabric =>
      BigInt(fabric.rootNodeId) !== REEVE_ADMIN_NODE_ID ||
      Number(fabric.rootVendorId) !== REEVE_ADMIN_VENDOR_ID ||
      BigInt(fabric.fabricId) !== REEVE_FABRIC_ID,
  );

  if (wrong.length > 0) {
    const actual = wrong
      .map(f => `rootNodeId=${f.rootNodeId} rootVendorId=${f.rootVendorId} fabricId=${f.fabricId}`)
      .join('; ');
    throw new ControllerIdentityError(
      `The controller fabric does not carry the pinned identity (expected rootNodeId=${REEVE_ADMIN_NODE_ID}, ` +
        `rootVendorId=${REEVE_ADMIN_VENDOR_ID}, fabricId=${REEVE_FABRIC_ID}; found ${actual}). ` +
        `matter.js reuses an existing fabric found by CA root certificate WITHOUT consulting adminNodeId, ` +
        `so this cannot be corrected by restarting — the store holds a fabric built with the wrong admin ` +
        `identity and every device commissioned into it will report lost admin access. It must be wiped ` +
        `and the devices re-paired.`,
    );
  }

  log('info', 'controller identity asserted', {
    fabrics: fabrics.length,
    adminNodeId: String(REEVE_ADMIN_NODE_ID),
    vendorId: REEVE_ADMIN_VENDOR_ID,
    globalFabricIds: fabrics.map(f => f.globalId).join(','),
  });
}
