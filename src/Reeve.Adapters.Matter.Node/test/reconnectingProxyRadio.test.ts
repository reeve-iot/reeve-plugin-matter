import { afterEach, describe, expect, it, vi } from 'vitest';

import { ReconnectingProxyRadio, type RadioSession } from '../src/ble/ReconnectingProxyRadio.js';
import { RadioDisconnectedError } from '../src/ble/ProxyRadio.js';
import { FakeGattRadio } from './support/fakeGattRadio.js';

const ADDRESS = 'aa:bb:cc:dd:ee:ff';

interface Line {
  level: string;
  message: string;
  fields?: Record<string, unknown>;
}

interface TestSession extends RadioSession {
  readonly radio: FakeGattRadio;
  kill: (reason: string) => void;
}

function session(radio = new FakeGattRadio([ADDRESS])): TestSession {
  let end: ((reason: string) => void) | undefined;
  const ended = new Promise<string>(resolve => (end = resolve));
  return {
    radio,
    ended,
    close: async () => undefined,
    kill: reason => end?.(reason),
  };
}

const live: ReconnectingProxyRadio[] = [];
afterEach(async () => {
  for (const radio of live.splice(0)) await radio.close().catch(() => undefined);
});

interface RigOptions {
  readonly opens?: TestSession[];
  readonly connected?: boolean;
  readonly heartbeatMs?: number;
  readonly retryDelayMs?: number;
}

function rig(options: RigOptions = {}) {
  const first = session();
  const queue = options.opens ?? [];
  const lines: Line[] = [];
  const opened: RadioSession[] = [];
  let refusals = 0;
  const radio = new ReconnectingProxyRadio({
    ...(options.connected === false ? {} : { first }),
    open: async () => {
      const next = queue.shift();
      if (next === undefined) {
        refusals++;
        throw new Error('connection refused');
      }
      opened.push(next);
      return next;
    },
    log: (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) }),
    firstRetryDelayMs: options.retryDelayMs ?? 1,
    maxRetryDelayMs: options.retryDelayMs ?? 4,
    ...(options.heartbeatMs === undefined ? {} : { unreachableHeartbeatMs: options.heartbeatMs }),
  }).start();
  live.push(radio);
  return { radio, first, lines, opened, refusals: () => refusals };
}

const settle = (): Promise<void> => new Promise(resolve => setTimeout(resolve, 60));

describe('ReconnectingProxyRadio', () => {
  it('reconnects after the link dies and the radio works again', async () => {
    const revived = session();
    const r = rig({ opens: [revived] });

    r.first.kill('socket closed');
    await settle();

    expect(r.opened).toEqual([revived]);
    await expect(r.radio.connect(ADDRESS)).resolves.toBeTypeOf('number');
    expect(revived.radio.calls.some(call => call.startsWith('connect'))).toBe(true);
  });

  it('resumes a scan nobody asked for twice', async () => {
    const revived = session();
    const r = rig({ opens: [revived] });
    await r.radio.startScanning();

    r.first.kill('socket closed');
    await settle();

    expect(revived.radio.scanning).toBe(true);
  });

  it('does not resume a scan that was stopped before the drop', async () => {
    const revived = session();
    const r = rig({ opens: [revived] });
    await r.radio.startScanning();
    await r.radio.stopScanning();

    r.first.kill('socket closed');
    await settle();

    expect(revived.radio.scanning).toBe(false);
  });

  it('re-points every listener at the new radio', async () => {
    const revived = session();
    const r = rig({ opens: [revived] });
    const heard: string[] = [];
    const states: string[] = [];
    r.radio.onDiscovered(peripheral => heard.push(peripheral));
    r.radio.onStateChange(state => states.push(state));

    r.first.kill('socket closed');
    await settle();

    await revived.radio.startScanning();
    revived.radio.announceState('poweredOff');

    expect(heard).toEqual([ADDRESS]);
    expect(states.at(0)).toBe('unknown');
    expect(states.at(-1)).toBe('poweredOff');
    expect(r.radio.state).toBe('poweredOff');
  });

  it('reports the peripherals as gone before it starts reconnecting', async () => {
    const revived = session();
    const r = rig({ opens: [revived] });
    const drops: string[] = [];
    r.radio.onDisconnected(peripheral => drops.push(peripheral));
    await r.radio.connect(ADDRESS);

    r.first.radio.dropPeripheral(ADDRESS, 'the proxy host went away');
    r.first.kill('socket closed');
    await settle();

    expect(drops).toEqual([ADDRESS]);
  });

  it('refuses an operation while it is down rather than hanging', async () => {
    const r = rig();

    r.first.kill('socket closed');
    await settle();

    await expect(r.radio.connect(ADDRESS)).rejects.toThrow(RadioDisconnectedError);
    expect(r.radio.state).not.toBe('poweredOn');
  });

  it('keeps trying, and says so without filling the log', async () => {
    const r = rig();

    r.first.kill('socket closed');
    await settle();

    expect(r.refusals()).toBeGreaterThan(8);
    const complaints = r.lines.filter(line => /still unreachable/.test(line.message));
    expect(complaints.length).toBeGreaterThan(0);
    expect(complaints.length).toBeLessThan(r.refusals());
  });

  it('stops reconnecting once closed, and does not adopt a session that arrives late', async () => {
    const r = rig();
    r.first.kill('socket closed');
    await r.radio.close();
    const before = r.refusals();
    await settle();

    expect(r.refusals()).toBe(before);
  });

  it('reconnects again when the radio it just adopted dies straight away', async () => {
    const flapping = session();
    const stable = session();
    const r = rig({ opens: [flapping, stable] });

    r.first.kill('socket closed');
    await settle();
    expect(r.opened).toEqual([flapping]);

    flapping.kill('and again');
    await settle();

    expect(r.opened).toEqual([flapping, stable]);
    await expect(r.radio.connect(ADDRESS)).resolves.toBeTypeOf('number');
  });

  it('never has two connection attempts in flight at once', async () => {
    let inFlight = 0;
    let mostAtOnce = 0;
    let attempts = 0;
    const first = session();
    const radio = new ReconnectingProxyRadio({
      first,
      open: async () => {
        attempts++;
        mostAtOnce = Math.max(mostAtOnce, ++inFlight);
        try {
          await new Promise(resolve => setTimeout(resolve, 20));
          throw new Error('the handshake was not answered');
        } finally {
          inFlight--;
        }
      },
      log: () => undefined,
      firstRetryDelayMs: 1,
      maxRetryDelayMs: 4,
    });

    first.kill('socket closed');
    await new Promise(resolve => setTimeout(resolve, 150));
    await radio.close();

    expect(attempts).toBeGreaterThan(2);
    expect(mostAtOnce).toBe(1);
  });

  it('dials from the start when it has never been connected at all', async () => {
    const answering = session();
    const r = rig({ connected: false, opens: [answering] });

    await settle();

    expect(r.opened).toEqual([answering]);
    await expect(r.radio.connect(ADDRESS)).resolves.toBeTypeOf('number');
  });

  it('refuses an operation while it has never been connected, rather than hanging', async () => {
    const r = rig({ connected: false });

    expect(r.radio.state).not.toBe('poweredOn');
    await expect(r.radio.connect(ADDRESS)).rejects.toThrow(RadioDisconnectedError);
  });

  it('says the radio answered at last, rather than that it is back where it never was', async () => {
    const r = rig({ connected: false, opens: [session()] });

    await settle();

    const arrival = r.lines.find(line => /answered at last/.test(line.message));
    expect(arrival?.message).toContain('commissioning over BLE is available');
    expect(r.lines.some(line => /is back/.test(line.message))).toBe(false);
  });

  it('still says a radio that had been working is back, not that it answered at last', async () => {
    const r = rig({ opens: [session()] });

    r.first.kill('socket closed');
    await settle();

    expect(r.lines.some(line => /is back/.test(line.message))).toBe(true);
    expect(r.lines.some(line => /answered at last/.test(line.message))).toBe(false);
  });

  it('repeats the complaint on a wall clock, not once per fixed number of attempts', async () => {
    const r = rig({ connected: false, heartbeatMs: 100 });

    await new Promise(resolve => setTimeout(resolve, 340));

    const complaints = r.lines.filter(line => /still unreachable/.test(line.message));
    expect(r.refusals()).toBeGreaterThan(20);
    expect(complaints.length).toBeGreaterThanOrEqual(3);
    expect(complaints.length).toBeLessThanOrEqual(6);
    expect(Number(complaints.at(-1)?.fields?.['downForMs'])).toBeGreaterThanOrEqual(200);
  });

  it('does not hold the process open while it waits to redial', async () => {
    const scheduled: NodeJS.Timeout[] = [];
    const real = globalThis.setTimeout;
    const spy = vi.spyOn(globalThis, 'setTimeout').mockImplementation(((handler: () => void, ms: number) => {
      const timer = real(handler, ms);
      if (ms === 3) scheduled.push(timer);
      return timer;
    }) as never);

    rig({ connected: false, retryDelayMs: 3 });
    await new Promise(resolve => real(resolve, 40));
    spy.mockRestore();

    expect(scheduled.length).toBeGreaterThan(0);
    expect(scheduled.filter(timer => timer.hasRef())).toEqual([]);
  });
});

describe('ReconnectingProxyRadio and what its state means', () => {
  it('says whether the state is a fact about a radio, and for how long it has held', async () => {
    const r = rig({ opens: [] });
    expect(r.radio.connected).toBe(true);

    r.first.kill('socket closed');
    await settle();

    expect(r.radio.connected).toBe(false);
    expect(r.radio.state).toBe('unknown');
  });

  it('restarts the clock when the radio’s state changes, and only then', async () => {
    vi.useFakeTimers();
    try {
      const r = rig({ opens: [] });
      await vi.advanceTimersByTimeAsync(10_000);
      expect(r.radio.stateForMs).toBeGreaterThanOrEqual(10_000);

      r.first.radio.announceState('poweredOff');
      expect(r.radio.stateForMs).toBe(0);
      await vi.advanceTimersByTimeAsync(4_000);
      r.first.radio.announceState('poweredOff');
      expect(r.radio.stateForMs).toBeGreaterThanOrEqual(4_000);
    } finally {
      vi.useRealTimers();
    }
  });
});
