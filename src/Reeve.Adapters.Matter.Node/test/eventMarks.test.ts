import { afterEach, describe, expect, it, vi } from 'vitest';
import { createEventMarkStore } from '../src/matter/eventMarks.js';

function storageHarness() {
  const values = new Map<string, string>();
  const set = vi.fn(async (key: string, value: string) => { values.set(key, value); });
  const storage = {
    createContext: () => ({
      get: async (key: string, fallback: string) => values.get(key) ?? fallback,
      set,
    }),
  };
  return { storage: storage as never, values, set };
}

describe('forwarded event marks', () => {
  afterEach(() => vi.useRealTimers());

  it('coalesces writes across the 45-second window and flushes the latest mark on close', async () => {
    vi.useFakeTimers();
    const first = storageHarness();
    const marks = await createEventMarkStore(first.storage, () => undefined);
    marks.set(7n, 10n);
    await vi.advanceTimersByTimeAsync(10_000);
    marks.set(7n, 11n);
    await vi.advanceTimersByTimeAsync(20_000);
    marks.set(8n, 4n);
    await vi.advanceTimersByTimeAsync(14_999);
    expect(first.set).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    expect(first.set).toHaveBeenCalledTimes(1);

    marks.set(7n, 12n);
    await marks.close?.();
    expect(first.set).toHaveBeenCalledTimes(2);

    const restarted = await createEventMarkStore({
      createContext: () => ({ get: async (key: string, fallback: string) => first.values.get(key) ?? fallback }),
    } as never, () => undefined);
    expect(restarted.get(7n)).toBe(12n);
    expect(restarted.get(8n)).toBe(4n);
    await restarted.close?.();
  });
});
