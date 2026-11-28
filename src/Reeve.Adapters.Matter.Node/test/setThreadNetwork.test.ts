import { describe, expect, it, vi } from 'vitest';

import { SET_THREAD_NETWORK_REQUEST_KEYS, createSetThreadNetworkHandler } from '../src/session/handlers/setThreadNetwork.js';
import { ThreadNetworkErrorCode } from '../src/thread/threadSource.js';
import { expectRequestKeysRead, fromJson, pinCases, wireFixture } from './support/wireFixtures.js';

const command = (payloadJson: string) => ({
  commandKind: 'matter.thread.set-network',
  correlationId: 'frame',
  payloadJson,
});

describe('matter.thread.set-network handler', () => {
  it('passes explicit null to the source as a forget request', async () => {
    const received: (string | null)[] = [];
    const onChanged = vi.fn();
    const handler = createSetThreadNetworkHandler({
      setNetwork: async dataset => { received.push(dataset); return { success: true }; },
    }, onChanged);
    const response = await handler(command('{"correlationId":"c","operationalDatasetTlv":null}'), new AbortController().signal);
    expect(received).toEqual([null]);
    expect(response.success).toBe(true);
    expect(onChanged).toHaveBeenCalledOnce();
  });

  it.each(['{"correlationId":"c"}', '{"correlationId":"c","operationalDatasetTlv":7}']) (
    'rejects malformed payload %s without calling the source', async payloadJson => {
      const setNetwork = async (_dataset: string | null) => ({ success: true as const });
      const spy = vi.fn(setNetwork);
      const onChanged = vi.fn();
      const response = await createSetThreadNetworkHandler({ setNetwork: spy }, onChanged)(command(payloadJson), new AbortController().signal);
      expect(spy).not.toHaveBeenCalled();
      expect(response.errorCode).toBe('invalid_payload');
      expect(onChanged).not.toHaveBeenCalled();
    },
  );

  it.each(['source-configured', 'invalid-dataset'] as const)('returns refusal %s in the envelope and payload', async errorCode => {
    const handler = createSetThreadNetworkHandler({ setNetwork: async () => ({ success: false, errorCode }) });
    const response = await handler(command('{"correlationId":"c","operationalDatasetTlv":"aa"}'), new AbortController().signal);
    expect(response.errorCode).toBe(errorCode);
    expect(JSON.parse(response.payloadJson!)).toMatchObject({ correlationId: 'c', success: false, errorCode });
  });
});

describe('the matter.thread.set-network frames the C# records are tested against', () => {
  const requests = wireFixture('command-requests');
  const asked = (name: string) => command(JSON.stringify(requests[name]));
  const signal = new AbortController().signal;

  it('is sent only keys the handler reads, and every key it reads', () => {
    expectRequestKeysRead([requests['setThreadNetwork'], requests['forgetThreadNetwork']], SET_THREAD_NETWORK_REQUEST_KEYS);
  });

  it('hands the source the dataset the C# request carries, and null for a forget', async () => {
    const received: (string | null)[] = [];
    const handler = createSetThreadNetworkHandler({ setNetwork: async dataset => { received.push(dataset); return { success: true }; } });

    await handler(asked('setThreadNetwork'), signal);
    await handler(asked('forgetThreadNetwork'), signal);

    expect(received).toEqual([(requests['setThreadNetwork'] as { operationalDatasetTlv: string }).operationalDatasetTlv, null]);
  });

  pinCases('set-thread-network-response', {
    accepted: async () => (await createSetThreadNetworkHandler({ setNetwork: async () => ({ success: true }) })(asked('forgetThreadNetwork'), signal)).payloadJson,
    refused: async () => (await createSetThreadNetworkHandler({
      setNetwork: async () => ({ success: false, errorCode: ThreadNetworkErrorCode.SourceConfigured }),
    })(asked('setThreadNetwork'), signal)).payloadJson,
  }, text => fromJson(text as string));
});
