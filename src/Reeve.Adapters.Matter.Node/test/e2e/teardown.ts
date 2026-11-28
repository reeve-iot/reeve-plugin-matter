export interface Closeable {
  readonly what: string;
  readonly close: () => Promise<unknown>;
}

export const TEARDOWN_BUDGET_MS = 75_000;

export const PER_CLOSE_RESERVE_MS = 5_000;

export async function closeAll(entries: Closeable[]): Promise<void> {
  const stuck: string[] = [];
  const deadline = Date.now() + TEARDOWN_BUDGET_MS;
  const pending = entries.splice(0).reverse();
  for (const [index, entry] of pending.entries()) {
    const behind = pending.length - index - 1;
    const remaining = deadline - Date.now();
    if (remaining <= 0) {
      stuck.push(entry.what);
      continue;
    }
    const budget = Math.max(remaining - behind * PER_CLOSE_RESERVE_MS, PER_CLOSE_RESERVE_MS);
    const gaveUp = Symbol('gave up');
    let timer: NodeJS.Timeout | undefined;
    const outcome = await Promise.race([
      entry.close().catch(() => undefined),
      new Promise<symbol>(resolve => {
        timer = setTimeout(() => resolve(gaveUp), budget);
      }),
    ]);
    if (timer !== undefined) clearTimeout(timer);
    if (outcome === gaveUp) stuck.push(entry.what);
  }
  if (stuck.length > 0) {
    process.stderr.write(
      `[e2e teardown] gave up closing inside the ${TEARDOWN_BUDGET_MS} ms budget: ${stuck.join(', ')}\n`,
    );
  }
}
