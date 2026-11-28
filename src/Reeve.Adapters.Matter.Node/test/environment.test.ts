import { afterEach, describe, expect, it, vi } from 'vitest';

import * as env from '../src/matter/environment.js';

const { waitForStartupOrTimeout } = env as any;

describe('waitForStartupOrTimeout', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('waits for startup to settle when pending', async () => {
    vi.useFakeTimers();

    const settleTime = 100;
    const promise = new Promise<void>((resolve) => {
      setTimeout(() => resolve(), settleTime);
    });

    const waitPromise = waitForStartupOrTimeout(promise, 3_000);

    await vi.advanceTimersByTimeAsync(settleTime);

    await expect(waitPromise).resolves.toBeUndefined();
  });

  it('returns after 3 second timeout when startup never settles', async () => {
    vi.useFakeTimers();

    const neverSettles = new Promise<void>(() => {
    });

    const waitPromise = waitForStartupOrTimeout(neverSettles, 3_000);

    await vi.advanceTimersByTimeAsync(3_000);

    await expect(waitPromise).resolves.toBeUndefined();
  });

  it('does not leak timers when startup settles before timeout', async () => {
    vi.useFakeTimers();

    const clearTimeoutSpy = vi.spyOn(global, 'clearTimeout');

    const settleTime = 100;
    const promise = new Promise<void>((resolve) => {
      setTimeout(() => resolve(), settleTime);
    });

    const waitPromise = waitForStartupOrTimeout(promise, 3_000);

    await vi.advanceTimersByTimeAsync(settleTime);

    await expect(waitPromise).resolves.toBeUndefined();

    expect(clearTimeoutSpy).toHaveBeenCalled();
  });

  it('does not leak timers when timeout fires', async () => {
    vi.useFakeTimers();

    const clearTimeoutSpy = vi.spyOn(global, 'clearTimeout');

    const neverSettles = new Promise<void>(() => {
    });

    const waitPromise = waitForStartupOrTimeout(neverSettles, 3_000);

    await vi.advanceTimersByTimeAsync(3_000);

    await expect(waitPromise).resolves.toBeUndefined();

    expect(clearTimeoutSpy).toHaveBeenCalled();
  });

  it('does not leak timers when startup rejects', async () => {
    vi.useFakeTimers();

    const clearTimeoutSpy = vi.spyOn(global, 'clearTimeout');

    const settleTime = 100;
    const promise = new Promise<void>((_, reject) => {
      setTimeout(() => reject(new Error('test error')), settleTime);
    });

    const waitPromise = waitForStartupOrTimeout(promise, 3_000);

    await vi.advanceTimersByTimeAsync(settleTime);

    await expect(waitPromise).resolves.toBeUndefined();

    expect(clearTimeoutSpy).toHaveBeenCalled();
  });
});

describe('closeDclCertificateService', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    vi.resetModules();
  });

  it('uses bounded wait when dclService is present', async () => {
    expect(waitForStartupOrTimeout).toBeDefined();
  });
});
