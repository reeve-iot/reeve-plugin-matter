import { describe, expect, it } from 'vitest';

import { OTA_CANCEL_OUTCOMES } from '../src/matter/softwareUpdate.js';
import { HandlerErrorCode } from '../src/session/handlers/common.js';
import { CommissionControlCode } from '../src/session/handlers/commissioning.js';
import { OtaErrorCode } from '../src/session/handlers/ota.js';
import { CommandRefusal } from '../src/session/LongCommandDispatcher.js';
import { wireFixture } from './support/wireFixtures.js';

const codes = wireFixture('adapter-error-codes') as Record<string, Record<string, string>>;

describe('the error codes the plugin matches on', () => {
  it('are the ones the adapter emits for commissioning and decommissioning', () => {
    expect(codes['commission']).toEqual({
      threadDatasetUnavailable: CommissionControlCode.ThreadDatasetUnavailable,
      bleRadioNotPowered: CommissionControlCode.BleRadioNotPowered,
      canceled: CommissionControlCode.Canceled,
    });
    expect(codes['decommission']).toEqual({
      removePending: CommissionControlCode.RemovePending,
      unknownNode: HandlerErrorCode.UnknownNode,
    });
  });

  it('are the ones the adapter emits when it refuses a long command', () => {
    expect(codes['refusal']).toEqual({ busy: CommandRefusal.Busy, sessionLost: CommandRefusal.SessionLost });
  });

  it('are the ones the adapter emits for software updates', () => {
    expect(codes['ota']).toEqual({
      dclUnreachable: OtaErrorCode.DclUnreachable,
      storageFull: OtaErrorCode.StorageFull,
      alreadyInProgress: OtaErrorCode.AlreadyInProgress,
      notApplicable: OtaErrorCode.NotApplicable,
      timeout: OtaErrorCode.Timeout,
    });
    expect(Object.values(codes['otaCancel']!).sort()).toEqual([...OTA_CANCEL_OUTCOMES].sort());
  });
});
