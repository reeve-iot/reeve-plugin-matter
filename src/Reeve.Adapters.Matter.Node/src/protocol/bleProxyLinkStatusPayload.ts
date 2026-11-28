export const BleProxyErrorReasons = {
  CertificateUntrusted: 'untrusted',
  PlainTransportRefused: 'insecure',
} as const;

export interface BleProxyLinkStatus {
  readonly isConnected: boolean;
  readonly errorReason?: string;
}

export function buildBleProxyLinkStatusPayload(
  status: BleProxyLinkStatus,
  timestampIso: string,
): { isConnected: boolean; errorReason?: string; timestamp: string } {
  return {
    isConnected: status.isConnected,
    ...(status.errorReason === undefined ? {} : { errorReason: status.errorReason }),
    timestamp: timestampIso,
  };
}
