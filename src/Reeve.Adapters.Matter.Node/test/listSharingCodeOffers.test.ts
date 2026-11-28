import { describe, expect, it, vi } from 'vitest';

import { MatterCommandKind } from '../src/protocol/matterSessionFrames.js';
import { LIST_SHARING_CODE_OFFERS_REQUEST_KEYS, createListSharingCodeOffersHandler } from '../src/session/handlers/listSharingCodeOffers.js';
import { expectRequestKeysRead, fromJson, pinCases, wireFixture } from './support/wireFixtures.js';

const command = (payloadJson: string) => ({ commandKind: MatterCommandKind.ListSharingCodeOffers, correlationId: 'frame', payloadJson });
const signal = new AbortController().signal;

describe('matter.thread.list-sharing-code-offers handler', () => {
  it('answers the listed hubs in the payload and takes no code', async () => {
    const list = vi.fn(async () => [{ instanceName: 'Hall', networkName: 'Nest', extendedPanId: '0102030405060708' }, { instanceName: 'Kitchen' }]);
    const response = await createListSharingCodeOffersHandler(list)(command('{"correlationId":"c"}'), signal);
    expect(list).toHaveBeenCalledOnce();
    expect(response.success).toBe(true);
    expect(JSON.parse(response.payloadJson!)).toEqual({
      correlationId: 'c',
      success: true,
      offers: [{ instanceName: 'Hall', networkName: 'Nest', extendedPanId: '0102030405060708' }, { instanceName: 'Kitchen' }],
    });
  });

  it.each(['{}', 'not json', '{"correlationId":4}'])('rejects the malformed payload %s without listing', async payloadJson => {
    const list = vi.fn();
    const response = await createListSharingCodeOffersHandler(list)(command(payloadJson), signal);
    expect(list).not.toHaveBeenCalled();
    expect(response.errorCode).toBe('invalid_payload');
  });
});

describe('the matter.thread.list-sharing-code-offers frames the C# records are tested against', () => {
  const request = wireFixture('command-requests')['listSharingCodeOffers'];
  const asked = command(JSON.stringify(request));

  it('is sent only keys the handler reads, and every key it reads', () => {
    expectRequestKeysRead([request], LIST_SHARING_CODE_OFFERS_REQUEST_KEYS);
  });

  it('lists for the request the C# record writes', async () => {
    const list = vi.fn(async () => []);
    const response = await createListSharingCodeOffersHandler(list)(asked, signal);
    expect(list).toHaveBeenCalledOnce();
    expect(response.success).toBe(true);
  });

  pinCases('list-sharing-code-offers-response', {
    offers: async () => (await createListSharingCodeOffersHandler(async () => [
      { instanceName: 'Hall', networkName: 'Nest', extendedPanId: '0102030405060708' },
      { instanceName: 'Kitchen' },
    ])(asked, signal)).payloadJson,
  }, text => fromJson(text as string));
});
