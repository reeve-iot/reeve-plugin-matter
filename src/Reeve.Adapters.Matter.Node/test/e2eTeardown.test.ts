import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { TEARDOWN_BUDGET_MS, closeAll, type Closeable } from './e2e/teardown.js';

let stderr: ReturnType<typeof vi.spyOn>;

beforeEach(() => {
  stderr = vi.spyOn(process.stderr, 'write').mockReturnValue(true);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

function recorder() {
  const ran: string[] = [];
  return {
    ran,
    fast: (what: string): Closeable => ({
      what,
      close: async () => {
        ran.push(what);
      },
    }),
    hangs: (what: string): Closeable => ({
      what,
      close: () => {
        ran.push(what);
        return new Promise<never>(() => undefined);
      },
    }),
    slow: (what: string, ms: number): Closeable => ({
      what,
      close: async () => {
        ran.push(what);
        await new Promise<void>(resolve => setTimeout(resolve, ms));
        ran.push(`${what}:done`);
      },
    }),
  };
}

async function runToCompletion(entries: Closeable[]): Promise<number> {
  const started = Date.now();
  let elapsed: number | undefined;
  const done = closeAll(entries).then(() => {
    elapsed = Date.now() - started;
  });
  await vi.advanceTimersByTimeAsync(TEARDOWN_BUDGET_MS * 2);
  await done;
  if (elapsed === undefined) throw new Error('closeAll never resolved');
  return elapsed;
}

describe('a close that hangs', () => {
  it('does not stop the closes after it from being ATTEMPTED', async () => {
    vi.useFakeTimers();
    const r = recorder();

    await runToCompletion([r.fast('the DUT node'), r.hangs('the controller node'), r.fast('the registry')]);

    expect(r.ran).toEqual(['the registry', 'the controller node', 'the DUT node']);
    expect(stderr, 'the give-up line must be CAPTURED, never written to the CI log').toHaveBeenCalled();
  });

  it('leaves the DUT actually CLOSED rather than abandoned and still advertising', async () => {
    vi.useFakeTimers();
    const r = recorder();

    await runToCompletion([r.fast('the DUT node'), r.hangs('the controller node'), r.fast('the registry')]);

    const said = stderr.mock.calls.map((c: unknown[]) => String(c[0])).join('');
    expect(said).toContain('the controller node');
    expect(said).not.toContain('the DUT node');
  });

  it('keeps a turn for the LAST close even when SEVERAL before it hang', async () => {
    vi.useFakeTimers();
    const r = recorder();

    await runToCompletion([r.fast('the DUT node'), r.hangs('the controller node'), r.hangs('the registry')]);

    expect(r.ran).toContain('the DUT node');
    expect(stderr, 'the give-up line must be CAPTURED, never written to the CI log').toHaveBeenCalled();
  });

  it('still lets a SLOW close have far more than an even share', async () => {
    vi.useFakeTimers();
    const r = recorder();

    await runToCompletion([r.fast('the DUT node'), r.slow('the controller node', 55_000), r.fast('the registry')]);

    expect(stderr).not.toHaveBeenCalled();
    expect(r.ran).toContain('the controller node:done');
  });
});

describe('what the budget still bounds', () => {
  it('returns well inside the hook budget even when every close hangs', async () => {
    vi.useFakeTimers();
    const r = recorder();

    const elapsed = await runToCompletion([
      r.hangs('the DUT node'),
      r.hangs('the controller node'),
      r.hangs('the registry'),
    ]);

    expect(elapsed).toBeLessThanOrEqual(TEARDOWN_BUDGET_MS);
    expect(stderr, 'the give-up line must be CAPTURED, never written to the CI log').toHaveBeenCalled();
  });

  it('empties the array it was given, so the next test reuses it clean', async () => {
    vi.useFakeTimers();
    const r = recorder();
    const entries = [r.fast('the DUT node'), r.hangs('the controller node')];

    await runToCompletion(entries);

    expect(entries).toHaveLength(0);
    expect(stderr, 'the give-up line must be CAPTURED, never written to the CI log').toHaveBeenCalled();
  });
});
