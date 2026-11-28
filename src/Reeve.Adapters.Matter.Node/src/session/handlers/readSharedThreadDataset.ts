import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import { optionalString, parsePayload, readString, requestFields } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { SharedDatasetResult } from '../../thread/sharedDatasetRead.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { invalidPayload } from './common.js';

export const READ_SHARED_DATASET_REQUEST_KEYS = ['correlationId', 'sharingCode', 'instanceName'] as const;

export function createReadSharedThreadDatasetHandler(
  read: (request: { readonly code: string; readonly instance: string | undefined; readonly signal: AbortSignal }) => Promise<SharedDatasetResult>,
): MatterCommandHandler {
  return async (command: AdapterCommand, signal: AbortSignal): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();
    let correlationId: string;
    let code: string;
    let instance: string | undefined;
    try {
      const payload = requestFields(parsePayload(command.payloadJson), READ_SHARED_DATASET_REQUEST_KEYS);
      correlationId = readString(payload, 'correlationId');
      code = readString(payload, 'sharingCode');
      instance = optionalString(payload, 'instanceName');
    } catch (error) {
      return invalidPayload(command, error, 'thread.read-shared-dataset', startedAt);
    }

    let result: SharedDatasetResult;
    try {
      result = await read({ code, instance, signal });
    } catch {
      result = { success: false, errorCode: 'sharing-code-timeout', offers: [] };
    }

    const offers = result.offers.map(instanceName => ({ instanceName }));
    const payload = result.success
      ? { correlationId, success: true, operationalDatasetTlv: result.dataset, offers }
      : { correlationId, success: false, errorCode: result.errorCode, offers };
    return {
      correlationId,
      success: result.success,
      ...(result.success ? {} : { errorCode: result.errorCode }),
      payloadJson: encodeResponsePayload(payload),
      durationMs: performance.now() - startedAt,
    };
  };
}
