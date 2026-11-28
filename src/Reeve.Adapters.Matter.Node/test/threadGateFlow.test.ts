import { describe, expect, it } from 'vitest';

import { isThreadDatasetUnavailable } from '../src/matter/errors.js';
import { threadGateFlow } from '../src/matter/threadGateFlow.js';

type Step = { name: string; stepLogic: () => Promise<unknown> };
type Inner = { commissioningSteps: Step[]; collectedCommissioningData: unknown };

function flowFor(channelType: string, options: Record<string, unknown>, collected: unknown): Inner {
  const Flow = threadGateFlow('configure threadBorderRouterUrl or threadDataset');
  const flow = new Flow({ channelType } as never, {} as never, { label: 'reeve' } as never, options as never, async () => undefined);
  const inner = flow as unknown as Inner;
  inner.collectedCommissioningData = collected;
  return inner;
}

const THREAD_ONLY = {
  networkFeatures: [{ endpointId: 0, value: { threadNetworkInterface: true } }],
  networkStatus: [{ endpointId: 0, value: [{ connected: false }] }],
};
const validate = (inner: Inner) => inner.commissioningSteps.find(step => step.name === 'NetworkCommissioning.Validate');

describe('threadGateFlow', () => {
  it('stops a Thread-only BLE device with the remedy when no dataset was offered', async () => {
    const step = validate(flowFor('ble', {}, THREAD_ONLY));
    const error = await step!.stepLogic().catch((thrown: unknown) => thrown);
    expect(isThreadDatasetUnavailable(error)).toBe(true);
    expect(String((error as Error).message)).toContain('threadBorderRouterUrl');
  });

  it('lets matter.js validate as usual when a dataset was offered', async () => {
    const options = { threadNetwork: { networkName: 'n', operationalDataset: '0e08' } };
    await expect(validate(flowFor('ble', options, THREAD_ONLY))!.stepLogic()).resolves.toMatchObject({ code: 0 });
  });

  it('lets a device with Wi-Fi as well as Thread go on to Wi-Fi when only Wi-Fi was offered', async () => {
    const wifiAndThread = {
      networkFeatures: [
        { endpointId: 0, value: { wiFiNetworkInterface: true } },
        { endpointId: 1, value: { threadNetworkInterface: true } },
      ],
      networkStatus: [
        { endpointId: 0, value: [{ connected: false }] },
        { endpointId: 1, value: [{ connected: false }] },
      ],
    };
    const options = { wifiNetwork: { wifiSsid: 'ssid', wifiCredentials: 'passphrase' } };
    const outcome = await validate(flowFor('ble', options, wifiAndThread))!
      .stepLogic()
      .catch((thrown: unknown) => thrown);
    expect(isThreadDatasetUnavailable(outcome)).toBe(false);
  });

  it('adds nothing to an on-network commissioning, which has no network step to guard', () => {
    expect(validate(flowFor('udp', {}, THREAD_ONLY))).toBeUndefined();
  });

  it('recognises the refusal however deep matter.js wrapped it', () => {
    const inner = Object.assign(new Error('inner'), { reeveThreadDatasetUnavailable: true });
    expect(isThreadDatasetUnavailable(new Error('outer', { cause: inner }))).toBe(true);
    expect(isThreadDatasetUnavailable(new AggregateError([new Error('x'), inner]))).toBe(true);
    expect(isThreadDatasetUnavailable(new Error('other'))).toBe(false);
  });
});
