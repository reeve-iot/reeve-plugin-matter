import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import { parsePayload, readString } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { ThreadDatasetAnswer, ThreadSource } from '../../thread/threadSource.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { invalidPayload, safeMessage } from './common.js';

const TBR_READ_FAILED = 'tbr_read_failed';
const THREAD_DISABLED = 'thread_disabled';

export function createThreadDatasetHandler(source: Pick<ThreadSource, 'readDataset'>): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    try {
      correlationId = readString(parsePayload(command.payloadJson), 'correlationId');
    } catch (error) {
      return invalidPayload(command, error, 'thread.get-dataset', startedAt);
    }

    let answer: ThreadDatasetAnswer;
    try {
      answer = await source.readDataset();
    } catch (error) {
      answer = { kind: 'unavailable', reason: safeMessage(error, 'the Thread source failed') };
    }

    if (answer.kind === 'dataset') {
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          operationalDatasetTlv: answer.operationalDatasetTlv,
          ...(answer.borderAgentId === undefined ? {} : { borderAgentId: answer.borderAgentId }),
        }),
        durationMs: performance.now() - startedAt,
      };
    }

    const [errorCode, errorMessage] =
      answer.kind === 'not-configured'
        ? [THREAD_DISABLED, 'Thread is not configured on this adapter: choose a threadSource and fill in threadBorderRouterUrl or threadDataset']
        : [TBR_READ_FAILED, answer.reason];
    return {
      correlationId,
      success: false,
      errorCode,
      errorMessage,
      payloadJson: encodeResponsePayload({ correlationId, success: false, errorCode, errorMessage }),
      durationMs: performance.now() - startedAt,
    };
  };
}
