import { afterEach, describe, expect, it, vi } from 'vitest';

import {
  bleOnlyFault,
  describePermissionFailure,
  radioFaultHint,
  readMilliseconds,
  type RadioSnapshot,
  type RadioTransport,
} from '../src/ble/radioFault.js';
import { watchRadioStartup } from '../src/ble/radioWatch.js';
import type { ProxyRadioState } from '../src/ble/proxyProtocol.js';

function watch(initial: ProxyRadioState) {
  const lines: { level: string; message: string; fields?: Record<string, unknown> | undefined }[] = [];
  let state = initial;
  const handle = watchRadioStartup({
    log: (level, message, fields) => lines.push({ level, message, fields }),
    state: () => state,
    timeoutMs: 10_000,
    adapter: 'hci1',
  });
  return {
    lines,
    handle,
    become(next: ProxyRadioState) {
      state = next;
      handle.observe(next);
    },
  };
}

describe('the proxy’s startup watch on its radio', () => {
  afterEach(() => vi.useRealTimers());

  it('reports an error naming the likely causes when the radio never leaves unknown', async () => {
    vi.useFakeTimers();
    const w = watch('unknown');

    await vi.advanceTimersByTimeAsync(9_999);
    expect(w.lines).toEqual([]);
    await vi.advanceTimersByTimeAsync(1);

    expect(w.lines).toHaveLength(1);
    expect(w.lines[0]!.level).toBe('error');
    expect(w.lines[0]!.fields?.['adapter']).toBe('hci1');
    expect(String(w.lines[0]!.fields?.['cause'])).toMatch(/CAP_NET_RAW/);
  });

  it('says nothing when the radio comes up in time', async () => {
    vi.useFakeTimers();
    const w = watch('unknown');

    await vi.advanceTimersByTimeAsync(20);
    w.become('poweredOn');
    await vi.advanceTimersByTimeAsync(60_000);

    expect(w.lines).toEqual([]);
  });

  it('names EPERM the moment noble reports the socket was refused, without waiting out the clock', () => {
    vi.useFakeTimers();
    const w = watch('unknown');

    w.become('unauthorized');

    expect(w.lines).toHaveLength(1);
    expect(String(w.lines[0]!.fields?.['cause'])).toMatch(/EPERM/);
  });
});

describe('a permission failure from the HCI socket', () => {
  it('is named exactly, with the syscall that raised it', () => {
    const error = Object.assign(new Error('boom'), { code: 'EACCES', syscall: 'bind' });

    expect(describePermissionFailure(error)).toMatch(/EACCES from bind/);
  });

  it('is not claimed for any other error', () => {
    expect(describePermissionFailure(new Error('ENOENT'))).toBeUndefined();
    expect(describePermissionFailure(Object.assign(new Error('x'), { code: 'ENOENT' }))).toBeUndefined();
    expect(describePermissionFailure(undefined)).toBeUndefined();
  });
});

describe('a timeout taken from the environment', () => {
  it('uses the default when unset and refuses anything that is not a positive whole number', () => {
    expect(readMilliseconds(undefined, 'X', 7)).toBe(7);
    expect(readMilliseconds('2500', 'X', 7)).toBe(2500);
    for (const bad of ['0', '-5', '1.5', 'soon']) {
      expect(() => readMilliseconds(bad, 'X', 7)).toThrow(/X must be a positive whole number/);
    }
  });
});

const snapshot = (
  transport: RadioTransport,
  state: ProxyRadioState,
  over: Partial<RadioSnapshot> = {},
): RadioSnapshot => ({ transport, state, connected: true, stateForMs: 60_000, ...over });

describe('which radio faults refuse a Bluetooth-only commission', () => {
  const verdictFor = (s: RadioSnapshot | undefined) => bleOnlyFault(() => s, { sleep: async () => undefined });

  it('refuses a proxy host whose radio is reporting a definitive fault', async () => {
    for (const state of ['unauthorized', 'unsupported', 'poweredOff'] as const) {
      expect(await verdictFor(snapshot('hci', state))).toContain(state);
    }
  });

  it('never refuses an ESPHome board, whatever state it last reported', async () => {
    for (const state of ['unknown', 'poweredOff', 'unsupported', 'unauthorized', 'resetting', 'poweredOn'] as const) {
      expect(await verdictFor(snapshot('esphome', state, { stateForMs: 0 }))).toBeUndefined();
    }
  });

  it('does not refuse on what it cannot know: no radio, an unreachable proxy, a radio starting or resetting', async () => {
    expect(await verdictFor(undefined)).toBeUndefined();
    expect(await verdictFor(snapshot('hci', 'unknown', { connected: false }))).toBeUndefined();
    expect(await verdictFor(snapshot('hci', 'unknown', { stateForMs: 500 }))).toBeUndefined();
    expect(await verdictFor(snapshot('hci', 'resetting'))).toBeUndefined();
    expect(await verdictFor(snapshot('hci', 'poweredOn'))).toBeUndefined();
  });

  it('refuses a connected proxy whose radio has not answered for far longer than a proxy takes to start', async () => {
    expect(await verdictFor(snapshot('hci', 'unknown', { stateForMs: 60_000 }))).toBeDefined();
  });

  it('gives a radio that has just gone off time to come back before refusing', async () => {
    let current: RadioSnapshot = snapshot('hci', 'poweredOff', { stateForMs: 0 });
    let slept = 0;
    const outcome = await bleOnlyFault(() => current, {
      sleep: async ms => {
        slept += ms;
        current = snapshot('hci', 'poweredOn', { stateForMs: 0 });
      },
    });

    expect(slept).toBeGreaterThan(0);
    expect(outcome).toBeUndefined();
  });

  it('refuses a radio that stays off past the grace', async () => {
    let elapsed = 0;
    const outcome = await bleOnlyFault(() => snapshot('hci', 'poweredOff', { stateForMs: elapsed }), {
      sleep: async ms => void (elapsed += ms),
    });

    expect(outcome).toContain('poweredOff');
  });

  it('names the causes of the transport the operator has, not another’s', () => {
    expect(radioFaultHint('unknown', 'hci')).toMatch(/CAP_NET_RAW/);
    expect(radioFaultHint('unknown', 'esphome')).not.toMatch(/CAP_NET_RAW/);
  });
});
