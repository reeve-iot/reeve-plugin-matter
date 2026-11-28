import { DeviceNotDiscoveredError, DiscoveryAggregateError, NoDiscoveryTransportError } from '@matter/main';
import { CommissioningError, MaximumCommissionedFabricsReachedError, PasscodeMismatchError } from '@matter/main/protocol';
import { describe, expect, it } from 'vitest';

import type { MatterController } from '../src/matter/MatterController.js';
import { createCommissionByAddressHandler, createCommissionHandler } from '../src/session/handlers/commissioning.js';
import { wireFixture } from './support/wireFixtures.js';

const codes = wireFixture('commission-error-codes') as Record<string, string>;

const thrown: Readonly<Record<string, () => Error>> = {
  wrongPasscode: () => new DiscoveryAggregateError([new PasscodeMismatchError('the passcode is wrong for this device')], 'discovery failed'),
  deviceNotFound: () => new DeviceNotDiscoveredError('No commissionable device was discovered'),
  noDiscoveryTransport: () => new NoDiscoveryTransportError('no scanner is installed for the requested transports'),
  fabricsFull: () => new MaximumCommissionedFabricsReachedError('This device reached the maximum number of fabrics'),
};

function failingController(error: () => Error): MatterController {
  return {
    commission: async () => { throw error(); },
    commissionByAddress: async () => { throw error(); },
  } as unknown as MatterController;
}

const commission = {
  commandKind: 'matter.commission',
  correlationId: 'frame',
  payloadJson: JSON.stringify({ correlationId: 'c', setupPayload: '34970112332' }),
};
const byAddress = {
  commandKind: 'matter.commission.by-address',
  correlationId: 'frame',
  payloadJson: JSON.stringify({ correlationId: 'c', ipAddress: '192.0.2.9', port: 5540, passcode: 20202021 }),
};

describe('the commissioning failures the plugin tells apart', () => {
  it('has a matter.js error for exactly the cases the fixture names', () => {
    expect(Object.keys(thrown).sort()).toEqual(Object.keys(codes).sort());
  });

  for (const [name, error] of Object.entries(thrown)) {
    it(`answers ${name} with its fixture code, in the envelope and the payload alike`, async () => {
      const response = await createCommissionHandler(() => failingController(error))(commission, new AbortController().signal);

      expect(response.errorCode).toBe(codes[name]);
      expect(JSON.parse(response.payloadJson!).errorCode).toBe(codes[name]);
    });
  }

  it('answers a wrong passcode by address with the same code', async () => {
    const controller = failingController(() => new PasscodeMismatchError('the passcode is wrong for this device'));

    const response = await createCommissionByAddressHandler(() => controller)(byAddress, new AbortController().signal);

    expect(response.errorCode).toBe(codes['wrongPasscode']);
  });

  it('does not call a device that failed a step after PASE not found', async () => {
    const step = () => new CommissioningError('the operational reconnect failed', { cause: new DeviceNotDiscoveredError('Node not found') });

    const response = await createCommissionHandler(() => failingController(step))(commission, new AbortController().signal);

    expect(response.errorCode).toBe('commission_failed');
  });

  it('answers an attempt the plugin stopped as canceled, whatever the discovery reported', async () => {
    const stop = new AbortController();
    const controller = {
      commission: async () => { stop.abort(); throw thrown['wrongPasscode']!(); },
    } as unknown as MatterController;

    const response = await createCommissionHandler(() => controller)(commission, stop.signal);

    expect(response.errorCode).toBe('canceled');
  });
});
