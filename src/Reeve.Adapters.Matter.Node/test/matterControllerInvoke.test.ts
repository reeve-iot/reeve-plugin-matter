import { afterEach, describe, expect, it, vi } from 'vitest';

import { MatterController } from '../src/matter/MatterController.js';
import { encoding } from '../src/matter/modelElement.js';
import { loadVendorClusters, unloadVendorClusters, type VendorSchemaCluster } from '../src/matter/vendorModel.js';

const ACME_EFFECTS = 0xfff1fc10;
const START_EFFECT = 0xfff10000;
const NODE_ID = 1n;

const acmeWithResponse: VendorSchemaCluster = {
  id: ACME_EFFECTS,
  name: 'AcmeEffects',
  attributes: [],
  commands: [
    { id: START_EFFECT, name: 'StartEffect', direction: 'request', response: 'StartEffectResponse', fields: [] },
    {
      id: START_EFFECT,
      name: 'StartEffectResponse',
      direction: 'response',
      fields: [{ id: 0, name: 'Result', type: { base: 'AcmeResult' }, optional: false, nullable: false }],
    },
  ],
  structs: [
    { name: 'AcmeResult', fields: [{ id: 0, name: 'Code', type: { base: 'uint8' }, optional: false, nullable: false }] },
  ],
};

afterEach(() => {
  unloadVendorClusters();
  vi.restoreAllMocks();
});

describe('invokeCommand reshapes the response against the request-time scope', () => {
  it('keeps field ids even when a vendor load swaps the model mid-invoke', async () => {
    loadVendorClusters('h-invoke-1', [acmeWithResponse]);
    const capturedMembersOf = vi.spyOn(encoding().scope, 'membersOf');

    let newerMembersOf: ReturnType<typeof vi.spyOn> | undefined;

    const controller = Object.create(MatterController.prototype) as MatterController;
    Object.assign(controller, {
      log: () => {},
      peerFor: () => ({
        interaction: {
          invoke: async function* () {
            loadVendorClusters('h-invoke-2', []);
            newerMembersOf = vi.spyOn(encoding().scope, 'membersOf');
            yield [{ kind: 'cmd-response', data: { result: { code: 7 } } }];
          },
        },
      }),
    });

    const outcome = await controller.invokeCommand(NODE_ID, 1, ACME_EFFECTS, START_EFFECT, {}, undefined);

    expect(outcome.response).toEqual({ '0': { '0': 7 } });
    expect(newerMembersOf).not.toHaveBeenCalled();
    expect(capturedMembersOf).toHaveBeenCalled();
  });
});
