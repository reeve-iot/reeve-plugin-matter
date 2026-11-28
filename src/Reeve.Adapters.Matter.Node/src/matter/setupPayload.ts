const QR_PREFIX = 'MT:';

export type CommissioningTarget = { passcode: number } & ({ discriminator: number } | { shortDiscriminator: number });

export async function commissioningTarget(setupPayload: string): Promise<CommissioningTarget> {
  const { ManualPairingCodeCodec, QrPairingCodeCodec } = await import('@matter/types');
  const trimmed = setupPayload.trim();
  if (!trimmed.startsWith(QR_PREFIX)) {
    const { passcode, shortDiscriminator } = ManualPairingCodeCodec.decode(trimmed);
    return { passcode, shortDiscriminator: shortDiscriminator! };
  }

  const payloads = QrPairingCodeCodec.decode(trimmed);
  if (payloads.length !== 1) {
    throw new Error(`the QR payload describes ${payloads.length} devices; commission each from its own code`);
  }
  const { passcode, discriminator } = payloads[0]!;
  return { passcode, discriminator };
}

export async function setupPasscode(setupPayload: string): Promise<string | undefined> {
  try {
    return String((await commissioningTarget(setupPayload)).passcode);
  } catch {
    return undefined;
  }
}

export async function isBleOnly(setupPayload: string): Promise<boolean> {
  try {
    const trimmed = setupPayload.trim();
    if (!trimmed.startsWith(QR_PREFIX)) return false;
    const { DiscoveryCapabilitiesSchema, QrPairingCodeCodec } = await import('@matter/types');
    const payloads = QrPairingCodeCodec.decode(trimmed);
    if (payloads.length !== 1) return false;
    const { ble, onIpNetwork } = DiscoveryCapabilitiesSchema.decode(payloads[0]!.discoveryCapabilities);
    return ble && !onIpNetwork;
  } catch {
    return false;
  }
}
