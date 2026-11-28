import { describe, expect, it } from 'vitest';

import type { MatterController } from '../src/matter/MatterController.js';
import { createCommissionByAddressHandler, createCommissionHandler } from '../src/session/handlers/commissioning.js';
import { wireFixture } from './support/wireFixtures.js';

const budget = wireFixture('commission-timeouts') as { adapterDefaultSeconds: number; adapterMaxSeconds: number };
const signal = new AbortController().signal;

function recordingController(): { controller: MatterController; deadlines: number[] } {
  const deadlines: number[] = [];
  const controller = {
    commission: async (_payload: string, timeoutSeconds: number) => { deadlines.push(timeoutSeconds); throw new Error('stop'); },
    commissionByAddress: async (_ip: string, _port: number, _passcode: number, _discriminator: unknown, timeoutSeconds: number) => {
      deadlines.push(timeoutSeconds);
      throw new Error('stop');
    },
  } as unknown as MatterController;
  return { controller, deadlines };
}

const commission = (payload: Record<string, unknown>) => ({
  commandKind: 'matter.commission',
  correlationId: 'frame',
  payloadJson: JSON.stringify({ correlationId: 'c', setupPayload: '34970112332', ...payload }),
});
const byAddress = (payload: Record<string, unknown>) => ({
  commandKind: 'matter.commission.by-address',
  correlationId: 'frame',
  payloadJson: JSON.stringify({ correlationId: 'c', ipAddress: '192.0.2.9', port: 5540, passcode: 20202021, ...payload }),
});

describe('the discovery deadline the plugin must outlast', () => {
  it('is the fixture default for a commission that names none, by payload and by address alike', async () => {
    const { controller, deadlines } = recordingController();

    await createCommissionHandler(() => controller)(commission({}), signal);
    await createCommissionByAddressHandler(() => controller)(byAddress({}), signal);

    expect(deadlines).toEqual([budget.adapterDefaultSeconds, budget.adapterDefaultSeconds]);
  });

  it('accepts a requested deadline up to the fixture cap and refuses one second more', async () => {
    const { controller, deadlines } = recordingController();
    const handler = createCommissionHandler(() => controller);

    await handler(commission({ timeoutSeconds: budget.adapterMaxSeconds }), signal);
    const beyond = await handler(commission({ timeoutSeconds: budget.adapterMaxSeconds + 1 }), signal);

    expect(deadlines).toEqual([budget.adapterMaxSeconds]);
    expect(beyond.errorCode).toBe('invalid_payload');
  });
});
