import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { VendorClusterStatus } from '../../matter/vendorModel.js';
import { parsePayload } from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import {
  buildVendorSchemaLoadResponse,
  parseVendorSchemaLoad,
  type VendorSchemaLoadRequest,
} from '../../protocol/vendorSchemaJson.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { invalidPayload } from './common.js';

type LogFn = (level: 'info' | 'warn' | 'error', message: string, fields?: Record<string, unknown>) => void;

let vendorModel: Promise<typeof import('../../matter/vendorModel.js')> | undefined;

export function createVendorSchemaLoadHandler(log: LogFn = () => {}): MatterCommandHandler {
  return (command: AdapterCommand): Promise<AdapterCommandResponse> => handle(command, log);
}

async function handle(command: AdapterCommand, log: LogFn): Promise<AdapterCommandResponse> {
  const startedAt = performance.now();
  let request: VendorSchemaLoadRequest;
  try {
    request = parseVendorSchemaLoad(parsePayload(command.payloadJson));
  } catch (error) {
    return invalidPayload(command, error, 'vendor-schema.load', startedAt);
  }

  vendorModel ??= import('../../matter/vendorModel.js');
  const { loadVendorClusters } = await vendorModel;
  const { statuses: clusters, rebuilt } = loadVendorClusters(request.schemaHash, request.clusters);
  if (rebuilt) {
    logLoad(request.schemaHash, clusters, log);
  }
  return {
    correlationId: request.correlationId,
    success: true,
    payloadJson: encodeResponsePayload(
      buildVendorSchemaLoadResponse(request.correlationId, request.schemaHash, clusters),
    ),
    durationMs: performance.now() - startedAt,
  };
}

function logLoad(schemaHash: string, clusters: readonly VendorClusterStatus[], log: LogFn): void {
  let errored = 0;
  for (const cluster of clusters) {
    if (cluster.status === 'error') {
      errored++;
      log('warn', 'vendor cluster left out of the encoding model', {
        clusterId: cluster.id,
        message: cluster.message,
        schemaHash,
      });
    }
  }
  log('info', 'vendor schema loaded', { schemaHash, loaded: clusters.length - errored, errored });
}
