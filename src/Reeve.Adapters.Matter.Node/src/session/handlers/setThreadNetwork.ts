import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import { parsePayload, readString, requestFields } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { ThreadSource } from '../../thread/threadSource.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { invalidPayload } from './common.js';

export const SET_THREAD_NETWORK_REQUEST_KEYS = ['correlationId', 'operationalDatasetTlv'] as const;

export function createSetThreadNetworkHandler(
  source: Pick<ThreadSource, 'setNetwork'>,
  onChanged?: () => void,
): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();
    let correlationId: string;
    let dataset: string | null;
    try {
      const payload = requestFields(parsePayload(command.payloadJson), SET_THREAD_NETWORK_REQUEST_KEYS);
      correlationId = readString(payload, 'correlationId');
      const value = payload.operationalDatasetTlv;
      if (value !== null && typeof value !== 'string') throw new TypeError('operationalDatasetTlv must be a string or null');
      dataset = value;
    } catch (error) {
      return invalidPayload(command, error, 'thread.set-network', startedAt);
    }
    const result = await source.setNetwork(dataset);
    if (result.success) onChanged?.();
    const payload = {
      correlationId,
      success: result.success,
      ...(result.success ? {} : { errorCode: result.errorCode }),
    };
    return {
      correlationId,
      success: result.success,
      ...(result.success ? {} : { errorCode: result.errorCode }),
      payloadJson: encodeResponsePayload(payload),
      durationMs: performance.now() - startedAt,
    };
  };
}
