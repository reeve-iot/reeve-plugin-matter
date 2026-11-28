export const AdministratorCommissioningStatus = {
  Busy: 0x02,
  PakeParameterError: 0x03,
  WindowNotOpen: 0x04,
} as const;

const ADMINISTRATOR_COMMISSIONING_NAMES: ReadonlyMap<number, string> = new Map([
  [AdministratorCommissioningStatus.Busy, 'BUSY'],
  [AdministratorCommissioningStatus.PakeParameterError, 'PAKE_PARAMETER_ERROR'],
  [AdministratorCommissioningStatus.WindowNotOpen, 'WINDOW_NOT_OPEN'],
]);

const CLUSTER_STATUS_NAMES: ReadonlyMap<number, ReadonlyMap<number, string>> = new Map([
  [0x003c, ADMINISTRATOR_COMMISSIONING_NAMES],
]);

export function clusterStatusName(clusterId: number, clusterStatus: number): string | undefined {
  return CLUSTER_STATUS_NAMES.get(clusterId)?.get(clusterStatus);
}

export function describeRefusal(
  clusterId: number,
  status: string,
  clusterStatus: number | undefined,
): string {
  if (clusterStatus === undefined) {
    return status;
  }
  return clusterStatusName(clusterId, clusterStatus) ?? `${status} (cluster status ${clusterStatus})`;
}
