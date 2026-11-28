import type { AdapterHealthMessage, AdapterStatus } from '@reeve-iot/workload-client';

export const ADAPTER_TYPE = 'matter';

export interface HealthInputs {
  readonly instanceId: string;
  readonly version: string;
  readonly status: AdapterStatus;
  readonly implementedKinds: readonly string[];
  readonly lastErrorMessage?: string;
  readonly fabric?: FabricSummary;
}

export interface FabricSummary {
  readonly globalId: string;
  readonly fabrics: number;
  readonly peers: number;
}

export function buildHealth(inputs: HealthInputs): AdapterHealthMessage {
  return {
    adapterType: ADAPTER_TYPE,
    instanceId: inputs.instanceId,
    status: inputs.status,
    version: inputs.version,
    capabilities: [...inputs.implementedKinds],
    ...(inputs.lastErrorMessage === undefined ? {} : { lastErrorMessage: inputs.lastErrorMessage }),
    timestamp: new Date().toISOString(),
    metadata: {
      stack: 'matter.js',
      implemented: String(inputs.implementedKinds.length),
      ...(inputs.fabric === undefined
        ? {}
        : {
            fabricGlobalId: inputs.fabric.globalId,
            fabrics: String(inputs.fabric.fabrics),
            peers: String(inputs.fabric.peers),
          }),
    },
  };
}

export function describeReadiness(inputs: {
  readonly storageFatal: string | undefined;
  readonly storageBootstrapped: boolean;
  readonly storageLastError: string | undefined;
  readonly implementedKinds: readonly string[];
  readonly allKinds: readonly string[];
}): string | undefined {
  if (inputs.storageFatal !== undefined) {
    return `Matter storage is no longer writable: ${inputs.storageFatal}`;
  }
  if (!inputs.storageBootstrapped) {
    return inputs.storageLastError === undefined
      ? 'Matter storage has not been hydrated from the plugin yet — no fabric state is available.'
      : `Matter storage has not been hydrated from the plugin: ${inputs.storageLastError}`;
  }
  const missing = inputs.allKinds.filter(kind => !inputs.implementedKinds.includes(kind));
  if (missing.length === 0) {
    return undefined;
  }
  return `Matter operations are partially implemented (${inputs.implementedKinds.length}/${inputs.allKinds.length}); not implemented: ${missing.join(', ')}.`;
}
