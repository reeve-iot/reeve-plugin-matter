import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import { parsePayload, readString, requestFields } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { ListedSharingOffer } from '../../thread/sharedDatasetRead.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { invalidPayload } from './common.js';

export const LIST_SHARING_CODE_OFFERS_REQUEST_KEYS = ['correlationId'] as const;

export function createListSharingCodeOffersHandler(list: () => Promise<readonly ListedSharingOffer[]>): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();
    let correlationId: string;
    try {
      correlationId = readString(requestFields(parsePayload(command.payloadJson), LIST_SHARING_CODE_OFFERS_REQUEST_KEYS), 'correlationId');
    } catch (error) {
      return invalidPayload(command, error, 'thread.list-sharing-code-offers', startedAt);
    }
    const offers = await list();
    return {
      correlationId,
      success: true,
      payloadJson: encodeResponsePayload({ correlationId, success: true, offers: offers.map(offer => ({ ...offer })) }),
      durationMs: performance.now() - startedAt,
    };
  };
}
