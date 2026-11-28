import { describe, expect, it } from 'vitest';
import type { ServerNode } from '@matter/main';

import { MatterController } from '../src/matter/MatterController.js';
import { createBleChannelWitness } from '../src/matter/bleChannelWitness.js';
import { ThreadDatasetUnavailableError } from '../src/matter/threadGateFlow.js';
import { createCommissionHandler } from '../src/session/handlers/commissioning.js';

const PAIRING_CODE = '34970112332';
const signal = () => new AbortController().signal;

function harness(
  options: {
    witness?: ReturnType<typeof createBleChannelWitness>;
    duringAttempt?: () => void;
    radio?: 'proxy' | 'esphome';
    failure?: Error;
  } = {},
) {
  const logs: { level: string; message: string }[] = [];
  const node = {
    peers: {
      commission: async () => {
        options.duringAttempt?.();
        throw options.failure ?? new Error('No commissionable device was discovered');
      },
      *[Symbol.iterator]() {},
    },
  } as unknown as ServerNode;

  const log = (level: 'info' | 'warn' | 'error', message: string) => logs.push({ level, message });
  const controller = new MatterController({ node, log });

  const handler = createCommissionHandler(() => controller, {
    readThreadDataset: async () => ({ kind: 'not-configured' as const }),
    log,
    ...(options.witness === undefined ? {} : { bleChannelWitness: () => options.witness }),
    ...(options.radio === undefined ? {} : { bleRadioKind: () => options.radio }),
  });

  return {
    logs,
    commission: () =>
      handler(
        {
          commandKind: 'matter.commission',
          correlationId: 'frame-id',
          payloadJson: JSON.stringify({ correlationId: 'c-1', setupPayload: PAIRING_CODE }),
        },
        signal(),
      ),
  };
}

describe('a BLE commissioning failure names the end it can actually speak for', () => {
  it('adds the no-session note when the BLE channel layer said nothing all attempt', async () => {
    const witness = createBleChannelWitness();
    const { commission } = harness({ witness, radio: 'proxy' });

    const response = await commission();

    expect(response.success).toBe(false);
    expect(response.errorMessage).toContain('No commissionable device was discovered');
    expect(response.errorMessage).toMatch(/opened no BLE session/i);
    expect(response.errorMessage).toMatch(/reset/i);
  });

  it('does NOT add the note when the BLE channel layer was active', async () => {
    const witness = createBleChannelWitness();
    const { commission } = harness({
      witness,
      duringAttempt: () =>
        witness.observe('INFO BleChannel Peripheral aa:bb: Received Matter handshake response: 656c0006.'),
    });

    const response = await commission();

    expect(response.errorMessage).toContain('No commissionable device was discovered');
    expect(response.errorMessage).not.toMatch(/opened no BLE session/i);
  });

  it('answers a missing Thread dataset as that, not as a silent BLE channel', async () => {
    const witness = createBleChannelWitness();
    const { commission, logs } = harness({
      witness,
      radio: 'proxy',
      failure: new ThreadDatasetUnavailableError('gated'),
    });

    const response = await commission();

    expect(response.errorCode).toBe('thread_dataset_unavailable');
    expect(response.errorMessage).not.toMatch(/opened no BLE session/i);
    expect(logs.filter(l => l.level === 'warn')).toEqual([]);
  });

  it('adds nothing at all when no BLE radio is wired into the handler', async () => {
    const { commission } = harness();

    const response = await commission();

    expect(response.errorMessage).toBe('No commissionable device was discovered');
  });

  it('says it at warn as well, because the response is not in the adapter log', async () => {
    const witness = createBleChannelWitness();
    const { commission, logs } = harness({ witness });

    await commission();

    expect(logs.filter(l => l.level === 'warn').map(l => l.message)).toContainEqual(
      expect.stringMatching(/opened no BLE session/i),
    );
  });
});


describe('the recovery it offers has to fit the radio that is actually installed', () => {
  async function noteFor(radio: 'proxy' | 'esphome') {
    const witness = createBleChannelWitness();
    const { commission } = harness({ witness, radio });
    const response = await commission();
    return JSON.stringify(response);
  }

  it('does not send an ESPHome operator to a host-side radio reset that does not exist', async () => {
    const note = await noteFor('esphome');

    expect(note).not.toMatch(/on its host/i);
    expect(note).toMatch(/board/i);
  });

  it('keeps the host reset for a proxied dongle, because there genuinely is a host', async () => {
    const note = await noteFor('proxy');

    expect(note).toMatch(/on its host/i);
    expect(note).toMatch(/both halves/i);
  });

  it('says nothing about any radio when the adapter does not know which one it has', async () => {
    const witness = createBleChannelWitness();
    const { commission } = harness({ witness });
    const note = JSON.stringify(await commission());

    expect(note).toMatch(/opened no BLE session/);
    expect(note).not.toMatch(/on its host/i);
    expect(note).not.toMatch(/board/i);
  });
});

describe('the third case — the radio was accepted and the scan produced nothing', () => {
  it('names it, because the existing two do not cover the failure that prompted this', async () => {
    const note = JSON.stringify(await (async () => {
      const witness = createBleChannelWitness();
      return harness({ witness, radio: 'esphome' }).commission();
    })());

    expect(note).toMatch(/produced nothing at all/i);
    expect(note).toMatch(/three things/i);
    expect(note).toMatch(/MATTER_LOG_LEVEL/);
  });

  it('still refuses to assert that the radio is wedged', async () => {
    const witness = createBleChannelWitness();
    const note = JSON.stringify(await harness({ witness, radio: 'esphome' }).commission());

    expect(note).toMatch(/not evidence the device/i);
    expect(note).not.toMatch(/your radio is wedged|the radio is wedged/i);
  });
});
