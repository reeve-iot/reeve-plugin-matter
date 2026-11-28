const UNCORRELATED = '00000000-0000-0000-0000-000000000000';

export function buildIcdCheckinPayload(
  checkIn: { nodeId: bigint; icdCounter: number },
  timestampIso: string,
): Record<string, unknown> {
  return {
    correlationId: UNCORRELATED,
    nodeId: checkIn.nodeId,
    icdCounter: checkIn.icdCounter,
    timestamp: timestampIso,
  };
}
