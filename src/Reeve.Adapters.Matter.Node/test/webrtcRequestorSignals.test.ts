import { describe, expect, it } from 'vitest';

import { INBOUND_SIGNAL_LIMIT, appendBounded } from '../src/matter/webrtcRequestor.js';

describe('the inbound-signal log', () => {
  it('keeps arrivals in the order they came', () => {
    const seen: number[] = [];
    appendBounded(seen, 1);
    appendBounded(seen, 2);
    expect(seen).toEqual([1, 2]);
  });

  it('drops the OLDEST once it is full, because a camera that retries must not exhaust the process', () => {
    const seen: number[] = [];
    for (let i = 0; i < INBOUND_SIGNAL_LIMIT + 3; i++) appendBounded(seen, i);

    expect(seen).toHaveLength(INBOUND_SIGNAL_LIMIT);
    expect(seen[0]).toBe(3);
    expect(seen.at(-1)).toBe(INBOUND_SIGNAL_LIMIT + 2);
  });

  it('is bounded at a size that still spans a whole negotiation', () => {
    expect(INBOUND_SIGNAL_LIMIT).toBeGreaterThanOrEqual(32);
  });
});
