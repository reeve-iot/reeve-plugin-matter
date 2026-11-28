export const DISCRIMINATOR_SPACE = 4096;

export const E2E_DISCRIMINATOR_BASE_ENV = 'MATTER_E2E_DISCRIMINATOR_BASE';

export const E2E_DISCRIMINATOR_SLOTS = {
  controllerIdentity: 0,
  controllerIdentityRestore: 1,
  controllerIdentityFresh: 2,
  controllerIdentityNodeId: 3,
  clusterRead: 4,
  clusterWriteInvoke: 5,
  clusterSubscribe: 6,
  clusterEvent: 7,
  commissioning: 8,
  commissioningByAddress: 9,
  fabric: 10,
  openCommissioningWindow: 11,
  icdCheckin: 12,
  switchEvent: 13,
  nodeReachability: 14,
  commissioningAttestation: 15,
  otaUpdate: 16,
  inboundPostureCamera: 17,
  inboundPostureBootstrap: 18,
  inboundPostureBridgedCamera: 19,
  webrtcRequestorInbound: 20,
  vendorCluster: 21,
  kvStorageRestart: 22,
} as const;

function baseFrom(env: NodeJS.ProcessEnv): number {
  const raw = env[E2E_DISCRIMINATOR_BASE_ENV];
  const parsed = Number(raw);
  if (raw === undefined || raw === '' || !Number.isInteger(parsed) || parsed < 0) {
    throw new Error(
      `${E2E_DISCRIMINATOR_BASE_ENV} must be a non-negative integer (got ${JSON.stringify(raw)}). `
        + 'It is set by vitest.e2e.config.ts — run the e2e suite through that config.',
    );
  }
  return parsed % DISCRIMINATOR_SPACE;
}

export function suiteDiscriminator(slot: number, env: NodeJS.ProcessEnv = process.env): number {
  return (baseFrom(env) + slot * SLOT_STRIDE) % DISCRIMINATOR_SPACE;
}

export const SLOT_STRIDE = 128;

const drawn = new Map<number, number>();

export function nextDiscriminator(slot: number, env: NodeJS.ProcessEnv = process.env): number {
  const nth = (drawn.get(slot) ?? 0) + 1;
  drawn.set(slot, nth);
  if (nth > SLOT_STRIDE) {
    throw new Error(`slot ${slot} has handed out ${SLOT_STRIDE} discriminators — more than a suite should need`);
  }
  return (baseFrom(env) + slot * SLOT_STRIDE + nth) % DISCRIMINATOR_SPACE;
}
