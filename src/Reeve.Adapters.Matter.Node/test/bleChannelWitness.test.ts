import { describe, expect, it } from 'vitest';

import { BLE_CHANNEL_FACILITY, createBleChannelWitness } from '../src/matter/bleChannelWitness.js';

describe('the BLE channel witness', () => {
  it('reports no channel activity for an attempt that saw none', () => {
    const witness = createBleChannelWitness();
    const attempt = witness.beginAttempt();

    witness.observe('MatterDevice Starting commissioning');
    witness.observe('BleScanner Scanning for commissionable devices');

    expect(attempt.sawChannelActivity()).toBe(false);
  });

  it('reports channel activity once the BLE channel layer says anything at all', () => {
    const witness = createBleChannelWitness();
    const attempt = witness.beginAttempt();

    witness.observe(`2026-08-21 INFO ${BLE_CHANNEL_FACILITY} Peripheral aa:bb: Received Matter handshake response: 656c0006.`);

    expect(attempt.sawChannelActivity()).toBe(true);
  });

  it('does not carry a previous attempt\'s activity into the next one', () => {
    const witness = createBleChannelWitness();
    const first = witness.beginAttempt();
    witness.observe(`INFO ${BLE_CHANNEL_FACILITY} Peripheral aa:bb: Received Matter handshake response.`);
    expect(first.sawChannelActivity()).toBe(true);

    const second = witness.beginAttempt();
    expect(second.sawChannelActivity()).toBe(false);
  });
});
