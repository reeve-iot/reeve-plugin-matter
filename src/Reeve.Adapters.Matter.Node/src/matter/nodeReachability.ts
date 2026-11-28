export interface ReachabilityPeer {
  readonly address: { readonly nodeId: bigint | number } | undefined;
  readonly service: {
    readonly addresses: { readonly size: number };
    readonly status: { readonly isReachable: boolean; readonly isResolving: boolean };
  };
  readonly timeOffline: number;
  readonly descriptor?: { readonly operationalAddress?: { readonly ip?: string } | undefined };
}

export interface NodeReachabilityEntry {
  readonly nodeId: bigint;
  readonly addressCount: number;
  readonly isReachable: boolean;
  readonly isResolving: boolean;
  readonly timeOfflineMs: number;
  readonly lastKnownAddress?: string;
}

export interface NodeReachabilityPayload {
  readonly nodes: readonly NodeReachabilityEntry[];
  readonly timestamp: string;
}

export function toNodeReachabilityPayload(
  peers: Iterable<ReachabilityPeer>,
  timestampIso: string,
): NodeReachabilityPayload {
  const nodes: NodeReachabilityEntry[] = [];
  for (const peer of peers) {
    const nodeId = peer.address?.nodeId;
    if (nodeId === undefined) continue;
    const lastKnownAddress = peer.descriptor?.operationalAddress?.ip;
    nodes.push({
      nodeId: BigInt(nodeId),
      addressCount: peer.service.addresses.size,
      isReachable: peer.service.status.isReachable,
      isResolving: peer.service.status.isResolving,
      timeOfflineMs: peer.timeOffline,
      ...(lastKnownAddress === undefined || lastKnownAddress === '' ? {} : { lastKnownAddress }),
    });
  }
  return { nodes, timestamp: timestampIso };
}

export interface RoutePeer {
  readonly hasSession: boolean;
  readonly service: {
    readonly addresses: { readonly size: number };
    readonly status: { readonly isReachable: boolean };
  };
}

export function holdsNoRoute(peer: RoutePeer): boolean {
  return !peer.hasSession && !peer.service.status.isReachable && peer.service.addresses.size === 0;
}
