import { describe, expect, it } from 'vitest';

import {
  DISCRIMINATOR_SPACE,
  E2E_DISCRIMINATOR_BASE_ENV,
  E2E_DISCRIMINATOR_SLOTS,
  suiteDiscriminator,
} from './e2e/discriminators.js';

const envWith = (base: string): NodeJS.ProcessEnv => ({ [E2E_DISCRIMINATOR_BASE_ENV]: base });

describe('e2e commissioning discriminators', () => {
  it('gives every registered suite its own slot', () => {
    const slots = Object.values(E2E_DISCRIMINATOR_SLOTS);
    expect(slots.length).toBeGreaterThan(1);
    expect(new Set(slots).size, 'two suites share a slot, so they will share a discriminator').toBe(
      slots.length,
    );
  });

  it('keeps distinct suites distinct under any base, including across the wrap', () => {
    const slots = Object.values(E2E_DISCRIMINATOR_SLOTS);
    for (const base of ['0', '4090', String(DISCRIMINATOR_SPACE - 1), '12345']) {
      const issued = slots.map(slot => suiteDiscriminator(slot, envWith(base)));
      expect(new Set(issued).size, `collision at base ${base}`).toBe(slots.length);
    }
  });

  it('stays inside the 12-bit field the Matter spec allows', () => {
    for (const base of ['0', '4095', '4096', '999999']) {
      for (const slot of Object.values(E2E_DISCRIMINATOR_SLOTS)) {
        const issued = suiteDiscriminator(slot, envWith(base));
        expect(issued).toBeGreaterThanOrEqual(0);
        expect(issued).toBeLessThan(DISCRIMINATOR_SPACE);
      }
    }
  });

  it('separates two runs that drew different bases — the property fixed constants could not have', () => {
    const slot = E2E_DISCRIMINATOR_SLOTS.clusterRead;
    expect(suiteDiscriminator(slot, envWith('100'))).not.toBe(suiteDiscriminator(slot, envWith('101')));
  });

  it('refuses a missing or unusable base rather than silently falling back to a shared one', () => {
    for (const env of [{}, envWith(''), envWith('nope'), envWith('-1'), envWith('1.5')]) {
      expect(() => suiteDiscriminator(0, env)).toThrow(E2E_DISCRIMINATOR_BASE_ENV);
    }
  });
});
