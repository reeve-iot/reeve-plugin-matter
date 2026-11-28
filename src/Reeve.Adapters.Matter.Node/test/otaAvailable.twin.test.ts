import { describe, expect, it } from 'vitest';

import { encodeResponsePayload, type ResponseObject } from '../src/protocol/matterResponseJson.js';
import { buildAvailabilityPayload } from '../src/session/handlers/ota.js';
import { fromJson, pinCases } from './support/wireFixtures.js';

const asSent = (entry: unknown): unknown =>
  (fromJson(encodeResponsePayload({ updates: [entry as ResponseObject] })) as { updates: unknown[] }).updates[0];

describe('the matter.ota.available entry the C# record is tested against', () => {
  pinCases('ota-available', {
    full: () => buildAvailabilityPayload({
      nodeId: 0x1122334455667788n,
      currentSoftwareVersion: 1,
      currentSoftwareVersionString: '1.0.1.1',
      availableSoftwareVersion: 2,
      availableSoftwareVersionString: '1.0.2.0',
      releaseNotesUrl: 'https://example.invalid/release-notes',
      source: 'dcl-prod',
      imageSizeBytes: 640_000,
    }),
    minimal: () => buildAvailabilityPayload({ nodeId: 1n, currentSoftwareVersion: 1, availableSoftwareVersion: 2 }),
  }, asSent);

  it('keeps the node id a bigint, which is what reaches the wire intact', () => {
    expect(typeof buildAvailabilityPayload({ nodeId: 1n, currentSoftwareVersion: 1, availableSoftwareVersion: 2 }).nodeId).toBe('bigint');
  });
});
