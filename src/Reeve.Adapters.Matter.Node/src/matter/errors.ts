export class MatterPeerUnknownError extends Error {
  constructor(readonly nodeId: bigint) {
    super(`node ${nodeId} is not a commissioned peer of this controller`);
    this.name = 'MatterPeerUnknownError';
  }
}

export class MatterSubscriptionNotLiveError extends Error {
  constructor(
    readonly nodeId: bigint,
    readonly budgetMs: number,
  ) {
    super(`no subscription to node ${nodeId} became live within ${budgetMs} ms`);
    this.name = 'MatterSubscriptionNotLiveError';
  }
}

export class MatterCommandRefusedError extends Error {
  constructor(
    message: string,
    readonly refusal: string,
    readonly clusterStatus: number | undefined,
  ) {
    super(message);
    this.name = 'MatterCommandRefusedError';
  }
}

const LONG_DIGIT_RUN = /\d{8,}/g;

export function redactCommissioningSecrets(message: string, ...literals: readonly string[]): string {
  let redacted = message;
  for (const literal of literals) {
    if (literal.length >= 4) {
      redacted = redacted.split(literal).join('«redacted»');
    }
  }
  return redacted.replace(LONG_DIGIT_RUN, '«redacted»');
}

export function isThreadDatasetUnavailable(error: unknown, depth = 0): boolean {
  if (depth > 8 || typeof error !== 'object' || error === null) return false;
  const candidate = error as { reeveThreadDatasetUnavailable?: unknown; cause?: unknown; errors?: unknown };
  if (candidate.reeveThreadDatasetUnavailable === true) return true;
  const nested = [candidate.cause, ...(Array.isArray(candidate.errors) ? candidate.errors : [])];
  return nested.some(inner => isThreadDatasetUnavailable(inner, depth + 1));
}

function hasErrorClass(error: unknown, names: readonly string[], depth = 0): boolean {
  if (depth > 8 || typeof error !== 'object' || error === null) return false;
  let proto: unknown = Object.getPrototypeOf(error);
  while (typeof proto === 'object' && proto !== null) {
    const name = (proto as { constructor?: { name?: string } }).constructor?.name;
    if (name !== undefined && names.includes(name)) return true;
    proto = Object.getPrototypeOf(proto);
  }
  const candidate = error as { cause?: unknown; errors?: unknown };
  const nested = [candidate.cause, ...(Array.isArray(candidate.errors) ? candidate.errors : [])];
  return nested.some(inner => hasErrorClass(inner, names, depth + 1));
}

export function isCommissioningStepFailure(error: unknown): boolean {
  return hasErrorClass(error, ['CommissioningError']);
}

export type CommissioningFailureKind = 'wrong_passcode' | 'fabrics_full' | 'no_discovery_transport' | 'device_not_found';

export function commissioningFailureKind(error: unknown): CommissioningFailureKind | undefined {
  if (hasErrorClass(error, ['PasscodeMismatchError'])) return 'wrong_passcode';
  if (hasErrorClass(error, ['MaximumCommissionedFabricsReachedError'])) return 'fabrics_full';
  if (isCommissioningStepFailure(error)) return undefined;
  if (hasErrorClass(error, ['NoDiscoveryTransportError'])) return 'no_discovery_transport';
  if (hasErrorClass(error, ['DeviceNotDiscoveredError'])) return 'device_not_found';
  return undefined;
}

export function findPeerUnreachable(error: unknown, depth = 0): Error | undefined {
  if (depth > 8 || typeof error !== 'object' || error === null) return undefined;
  if (error instanceof Error && error.constructor.name === 'PeerUnreachableError') return error;
  const candidate = error as { cause?: unknown; errors?: unknown };
  const nested = [candidate.cause, ...(Array.isArray(candidate.errors) ? candidate.errors : [])];
  for (const inner of nested) {
    const found = findPeerUnreachable(inner, depth + 1);
    if (found !== undefined) return found;
  }
  return undefined;
}
