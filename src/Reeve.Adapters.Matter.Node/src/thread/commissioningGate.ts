export interface NetworkFeature {
  readonly wiFiNetworkInterface?: boolean;
  readonly threadNetworkInterface?: boolean;
  readonly ethernetNetworkInterface?: boolean;
}

export function needsThreadDataset(
  features: readonly NetworkFeature[],
  connected: readonly boolean[],
  threadOffered: boolean,
): boolean {
  if (threadOffered) return false;
  const thread = features.some(feature => feature.threadNetworkInterface === true);
  const other = features.some(
    feature => feature.wiFiNetworkInterface === true || feature.ethernetNetworkInterface === true,
  );
  return thread && !other && !connected.some(Boolean);
}
