import { CommissioningError, ControllerCommissioningFlow } from '@matter/protocol';

import { needsThreadDataset } from '../thread/commissioningGate.js';

export class ThreadDatasetUnavailableError extends CommissioningError {
  readonly reeveThreadDatasetUnavailable = true;
}

type FlowArgs = ConstructorParameters<typeof ControllerCommissioningFlow>;

export function threadGateFlow(message: string): typeof ControllerCommissioningFlow {
  return class ThreadGatedCommissioningFlow extends ControllerCommissioningFlow {
    constructor(...args: FlowArgs) {
      super(...args);
      const validate = this.commissioningSteps.find(step => step.name === 'NetworkCommissioning.Validate');
      if (validate === undefined) return;
      const original = validate.stepLogic;
      validate.stepLogic = async () => {
        const collected = this.collectedCommissioningData;
        const blocked = needsThreadDataset(
          (collected.networkFeatures ?? []).map(entry => entry.value),
          (collected.networkStatus ?? []).flatMap(entry => entry.value.map(network => network.connected)),
          this.commissioningOptions.threadNetwork?.operationalDataset !== undefined,
        );
        if (blocked) throw new ThreadDatasetUnavailableError(message);
        return original();
      };
    }
  };
}
