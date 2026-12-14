export const MatterCommandKind = {
  Discover: 'matter.discover',
  Commission: 'matter.commission',
  CommissionByAddress: 'matter.commission.by-address',
  Decommission: 'matter.decommission',
  ClusterRead: 'matter.cluster.read',
  ClusterWrite: 'matter.cluster.write',
  ClusterInvoke: 'matter.cluster.invoke',
  ClusterSubscribe: 'matter.cluster.subscribe',
  FabricReset: 'matter.fabric.reset',
  OpenCommissioningWindow: 'matter.commissioning.open-window',
  RevokeCommissioningWindow: 'matter.commissioning.revoke-window',
  GetThreadDataset: 'matter.thread.get-dataset',
  SetThreadNetwork: 'matter.thread.set-network',
  ReadSharedThreadDataset: 'matter.thread.read-shared-dataset',
  ListSharingCodeOffers: 'matter.thread.list-sharing-code-offers',
  OtaAvailable: 'matter.ota.available',
  OtaCheck: 'matter.ota.check',
  OtaStart: 'matter.ota.start',
  OtaStatus: 'matter.ota.status',
  OtaCancel: 'matter.ota.cancel',
  CameraProvideOffer: 'matter.camera.provide-offer',
  CameraProvideIceCandidates: 'matter.camera.provide-ice-candidates',
  CameraEndSession: 'matter.camera.end-session',
  VendorSchemaLoad: 'matter.vendor-schema.load',
  ForgetNode: 'matter.node.forget',
} as const;

export type MatterCommandKind = (typeof MatterCommandKind)[keyof typeof MatterCommandKind];

export const MATTER_COMMAND_KINDS: readonly MatterCommandKind[] = [
  MatterCommandKind.Discover,
  MatterCommandKind.Commission,
  MatterCommandKind.Decommission,
  MatterCommandKind.ClusterRead,
  MatterCommandKind.ClusterWrite,
  MatterCommandKind.ClusterInvoke,
  MatterCommandKind.ClusterSubscribe,
  MatterCommandKind.FabricReset,
  MatterCommandKind.OpenCommissioningWindow,
  MatterCommandKind.CommissionByAddress,
  MatterCommandKind.GetThreadDataset,
  MatterCommandKind.SetThreadNetwork,
  MatterCommandKind.ReadSharedThreadDataset,
  MatterCommandKind.ListSharingCodeOffers,
  MatterCommandKind.OtaAvailable,
  MatterCommandKind.OtaCheck,
  MatterCommandKind.OtaStart,
  MatterCommandKind.OtaStatus,
  MatterCommandKind.OtaCancel,
  MatterCommandKind.CameraProvideOffer,
  MatterCommandKind.CameraProvideIceCandidates,
  MatterCommandKind.CameraEndSession,
  MatterCommandKind.RevokeCommissioningWindow,
  MatterCommandKind.VendorSchemaLoad,
  MatterCommandKind.ForgetNode,
];

export const MatterDataKind = {
  ClusterSubscribeEvent: 'matterClusterSubscribeEvent',
  SubscriptionKeepAlive: 'matterSubscriptionKeepAlive',
  SubscriptionEstablished: 'matterSubscriptionEstablished',
  ClusterEvent: 'matterClusterEvent',
  ThreadStatus: 'matterThreadStatus',
  BleProxyLinkStatus: 'matterBleProxyLinkStatus',
  IcdCheckin: 'matterIcdCheckin',
  KvRequest: 'matterKvRequest',
  AdapterStarted: 'matterAdapterStarted',

  NodeReachability: 'matterNodeReachability',

  CameraSignal: 'matterCameraSignal',

  AdapterHealth: 'health',
} as const;

export type MatterDataKind = (typeof MatterDataKind)[keyof typeof MatterDataKind];

export const MATTER_DATA_KINDS: readonly MatterDataKind[] = [
  MatterDataKind.ClusterSubscribeEvent,
  MatterDataKind.SubscriptionKeepAlive,
  MatterDataKind.SubscriptionEstablished,
  MatterDataKind.ClusterEvent,
  MatterDataKind.ThreadStatus,
  MatterDataKind.BleProxyLinkStatus,
  MatterDataKind.IcdCheckin,
  MatterDataKind.KvRequest,
  MatterDataKind.AdapterStarted,
  MatterDataKind.NodeReachability,
  MatterDataKind.CameraSignal,
  MatterDataKind.AdapterHealth,
];

export interface MatterAdapterStartedEvent {
  readonly processId: string;
  readonly version?: string;
  readonly startedAtUtc: string;
}

export const MatterReverseCommandKind = {
  KvResponse: 'matter.kv.response',
} as const;

export type MatterReverseCommandKind =
  (typeof MatterReverseCommandKind)[keyof typeof MatterReverseCommandKind];

export const MATTER_REVERSE_COMMAND_KINDS: readonly MatterReverseCommandKind[] = [
  MatterReverseCommandKind.KvResponse,
];

export const MatterControlCommandKind = {
  CancelCommand: 'matter.command.cancel',
} as const;

export type MatterControlCommandKind =
  (typeof MatterControlCommandKind)[keyof typeof MatterControlCommandKind];

export const MATTER_CONTROL_COMMAND_KINDS: readonly MatterControlCommandKind[] = [
  MatterControlCommandKind.CancelCommand,
];

export const MatterKvOp = {
  Load: 'load',
  Save: 'save',
  Check: 'check',
} as const;

export type MatterKvOp = (typeof MatterKvOp)[keyof typeof MatterKvOp];

export const MATTER_KV_OPS: readonly MatterKvOp[] = [MatterKvOp.Load, MatterKvOp.Save, MatterKvOp.Check];

export const MatterKvErrorCode = {
  GenerationConflict: 'generation_conflict',
  StorageUnavailable: 'storage_unavailable',
  MigrationInProgress: 'migration_in_progress',
  MalformedRequest: 'malformed_request',
  Internal: 'internal_error',
} as const;

export type MatterKvErrorCode = (typeof MatterKvErrorCode)[keyof typeof MatterKvErrorCode];

export interface MatterKvRequest {
  readonly requestId: string;
  readonly op: MatterKvOp;
  readonly expectedGeneration: number;
  readonly writerId: string;
  readonly store?: string;
}

export interface MatterKvResponse {
  readonly requestId: string;
  readonly success: boolean;
  readonly generation: number;
  readonly writerId?: string;
  readonly store?: string;
  readonly errorCode?: string;
  readonly errorMessage?: string;
}

export function isFastLane(commandKind: string): boolean {
  return (
    commandKind === MatterCommandKind.ClusterRead ||
    commandKind === MatterCommandKind.ClusterWrite ||
    commandKind === MatterCommandKind.ClusterInvoke ||
    commandKind === MatterCommandKind.ClusterSubscribe ||
    commandKind === MatterCommandKind.GetThreadDataset ||
    commandKind === MatterCommandKind.OtaAvailable ||
    commandKind === MatterCommandKind.OtaStatus ||
    commandKind === MatterCommandKind.OtaCancel
  );
}
