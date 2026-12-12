import { describe, expect, it, vi } from 'vitest';
import { IcdClient } from '@matter/main';
import { IcdManagementClient } from '@matter/main/behaviors/icd-management';
import { BasicInformationClient } from '@matter/main/behaviors/basic-information';

import { MatterController } from '../src/matter/MatterController.js';
import { fakeSustainedSubscription } from './support/fakeSustainedSubscription.js';

const SPEC_1_3_0 = 0x01030000;
const SPEC_1_4_0 = 0x01040000;
const OPERATING_MODE_SIT = 0;
const OPERATING_MODE_LIT = 1;

const NODE_ID = 0x1122334455667780n;

interface PeerOptions {
  readonly operatingMode?: number;
  readonly longIdleTimeSupport?: boolean;
  readonly checkInProtocolSupport?: boolean;
  readonly specificationVersion?: number;
  readonly registered?: boolean;
  readonly registerRejects?: boolean;
}

function harness(options: PeerOptions = {}) {
  const register = vi.fn(async () => {
    if (options.registerRejects === true) throw new Error('peer is not online');
  });
  const lines: { level: string; message: string; fields?: Record<string, unknown> }[] = [];

  const peer = {
    peerAddress: { nodeId: NODE_ID },
    behaviors: { has: () => true },
    maybeStateOf(type: unknown) {
      if (type === IcdManagementClient) return { operatingMode: options.operatingMode };
      if (type === BasicInformationClient) return { specificationVersion: options.specificationVersion };
      if (type === IcdClient) return { key: options.registered === true ? new Uint8Array(16) : undefined };
      return undefined;
    },
    maybeFeaturesOf(type: unknown) {
      if (type === IcdManagementClient) {
        return {
          longIdleTimeSupport: options.longIdleTimeSupport === true,
          checkInProtocolSupport: options.checkInProtocolSupport === true,
        };
      }
      return undefined;
    },
    act: async (_purpose: string, fn: (agent: { get: () => { register: typeof register } }) => Promise<void>) =>
      fn({ get: () => ({ register }) }),
    interaction: {
      subscribe: async () => fakeSustainedSubscription(11, 900),
    },
  };

  const controller = new MatterController({
    node: { peers: [peer] } as never,
    log: (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) }),
  });

  const subscribe = async () => {
    await controller.subscribeCluster(NODE_ID, 1, 0x003b, undefined, 0, 300, { onReport: () => undefined });
    await new Promise(resolve => setImmediate(resolve));
  };

  return { subscribe, register, lines };
}

const ELIGIBLE: PeerOptions = {
  operatingMode: OPERATING_MODE_LIT,
  longIdleTimeSupport: true,
  checkInProtocolSupport: true,
  specificationVersion: SPEC_1_3_0,
  registered: false,
};

describe('Check-In registration for a pre-1.4.0 LIT peer', () => {
  it('registers the device matter.js declines only over its specification version', async () => {
    const { subscribe, register, lines } = harness(ELIGIBLE);
    await subscribe();

    expect(register).toHaveBeenCalledTimes(1);
    expect(register).toHaveBeenCalledWith({ allowMultiAdmin: true });
    expect(lines.some(l => l.message.includes('registered for Check-Ins despite'))).toBe(true);
  });

  it('leaves a SIT peer alone', async () => {
    const { subscribe, register } = harness({ ...ELIGIBLE, operatingMode: OPERATING_MODE_SIT });
    await subscribe();
    expect(register).not.toHaveBeenCalled();
  });

  it('refuses a device that does not advertise Check-In Protocol support', async () => {
    const { subscribe, register } = harness({ ...ELIGIBLE, checkInProtocolSupport: false });
    await subscribe();
    expect(register).not.toHaveBeenCalled();
  });

  it('refuses a device that fails the OTHER half of the gate too', async () => {
    const { subscribe, register } = harness({ ...ELIGIBLE, longIdleTimeSupport: false });
    await subscribe();
    expect(register).not.toHaveBeenCalled();
  });

  it('refuses a device at 1.4.0 or above, which is matter.js’s own to register', async () => {
    const { subscribe, register } = harness({ ...ELIGIBLE, specificationVersion: SPEC_1_4_0 });
    await subscribe();
    expect(register).not.toHaveBeenCalled();
  });

  it('does not re-register a peer that is already registered', async () => {
    const { subscribe, register } = harness({ ...ELIGIBLE, registered: true });
    await subscribe();
    expect(register).not.toHaveBeenCalled();
  });

  it('attempts once per node however many clusters are subscribed', async () => {
    const { subscribe, register } = harness(ELIGIBLE);
    await subscribe();
    await subscribe();
    await subscribe();
    expect(register).toHaveBeenCalledTimes(1);
  });

  it('retries a peer whose ineligibility was only transient', async () => {
    const state = { ...ELIGIBLE, operatingMode: OPERATING_MODE_SIT };
    const { subscribe, register } = harness(state);

    await subscribe();
    expect(register).not.toHaveBeenCalled();

    state.operatingMode = OPERATING_MODE_LIT;
    await subscribe();
    expect(register).toHaveBeenCalledTimes(1);
  });

  it('never fails a good subscription when the registration fails', async () => {
    const { subscribe, register, lines } = harness({ ...ELIGIBLE, registerRejects: true });
    await expect(subscribe()).resolves.toBeUndefined();

    expect(register).toHaveBeenCalledTimes(1);
    const warned = lines.find(l => l.level === 'warn' && l.message.includes('Check-In registration'));
    expect(warned).toBeDefined();
    expect(warned?.fields).toMatchObject({ nodeId: String(NODE_ID), specificationVersion: '0x01030000' });
  });
});
