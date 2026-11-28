import { describe, expect, it, vi } from 'vitest';
import { DiscoveryCapabilitiesSchema, QrPairingCodeCodec } from '@matter/types';

import type { MatterController } from '../src/matter/MatterController.js';
import { createCommissionHandler } from '../src/session/handlers/commissioning.js';

const MANUAL_CODE = '34970112332';
const FAULT = 'the radio is poweredOff: bring it up';

function qr(capabilities: { ble?: boolean; onIpNetwork?: boolean }): string {
  return QrPairingCodeCodec.encode([
    {
      version: 0,
      vendorId: 0xfff1,
      productId: 0x8000,
      flowType: 0,
      discriminator: 3841,
      passcode: 20202021,
      discoveryCapabilities: DiscoveryCapabilitiesSchema.encode(capabilities),
    },
  ] as never);
}

function harness(fault: string | undefined, installed = true) {
  const commission = vi.fn(() => new Promise<never>(() => undefined));
  const consulted = vi.fn(async () => fault);
  const handler = createCommissionHandler(
    () => ({ commission }) as unknown as MatterController,
    installed ? { bleOnlyFault: consulted } : {},
  );
  const send = (setupPayload: string) =>
    handler(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame',
        payloadJson: JSON.stringify({ correlationId: 'c', setupPayload }),
      },
      new AbortController().signal,
    );
  return { commission, consulted, send };
}

describe('commissioning a Bluetooth-only device while the radio has a fault', () => {
  it('answers ble_radio_not_powered, with the fault as the message, without starting a commissioning', async () => {
    const { commission, send } = harness(FAULT);

    const response = await send(qr({ ble: true }));

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('ble_radio_not_powered');
    expect(response.errorMessage).toContain(FAULT);
    expect(commission).not.toHaveBeenCalled();
  });

  it('tries a device that may be on the IP network, whatever the radio is doing', async () => {
    const { commission, consulted, send } = harness(FAULT);

    void send(qr({ ble: true, onIpNetwork: true }));
    void send(MANUAL_CODE);
    await new Promise(resolve => setImmediate(resolve));

    expect(commission).toHaveBeenCalledTimes(2);
    expect(consulted).not.toHaveBeenCalled();
  });

  it('commissions a Bluetooth-only device when the radio has no fault, or none is installed', async () => {
    for (const rig of [harness(undefined), harness(FAULT, false)]) {
      void rig.send(qr({ ble: true }));
      await new Promise(resolve => setImmediate(resolve));
      expect(rig.commission).toHaveBeenCalledTimes(1);
    }
  });
});
