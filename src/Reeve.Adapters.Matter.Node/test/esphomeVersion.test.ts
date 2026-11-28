import { describe, expect, it } from 'vitest';

import { MINIMUM_ESPHOME_VERSION, parseEsphomeVersion, esphomeVersionIsBelow } from '../src/esphome/version.js';

describe('reading the ESPHome version out of a Hello response', () => {
  it('takes the version out of the server info string a board actually sends', () => {
    expect(parseEsphomeVersion('esp32-ble-proxy (esphome v2024.7.3)')).toEqual([2024, 7, 3]);
  });

  it('accepts a version with no patch component, because boards send those too', () => {
    expect(parseEsphomeVersion('somewhere (esphome v2026.6)')).toEqual([2026, 6, 0]);
  });

  it('accepts a string that is nothing but a version, which some builds report', () => {
    expect(parseEsphomeVersion('2026.8.0')).toEqual([2026, 8, 0]);
    expect(parseEsphomeVersion('v2026.8.0')).toEqual([2026, 8, 0]);
  });

  it('returns undefined rather than a guess when there is no version in the string', () => {
    expect(parseEsphomeVersion('a board that says nothing useful')).toBeUndefined();
    expect(parseEsphomeVersion('')).toBeUndefined();
    expect(parseEsphomeVersion('uptime 12.4 hours on some board')).toBeUndefined();
  });

  it('compares year-major releases numerically, not as text', () => {
    expect(esphomeVersionIsBelow([2024, 7, 3], [2026, 6, 0])).toBe(true);
    expect(esphomeVersionIsBelow([2026, 6, 0], [2026, 6, 0])).toBe(false);
    expect(esphomeVersionIsBelow([2026, 10, 0], [2026, 6, 0])).toBe(false);
    expect(esphomeVersionIsBelow([2026, 5, 9], [2026, 6, 0])).toBe(true);
  });

  it('holds the floor as a real version, so the check cannot be disabled by an empty constant', () => {
    expect(MINIMUM_ESPHOME_VERSION).toHaveLength(3);
    expect(MINIMUM_ESPHOME_VERSION[0]).toBeGreaterThan(2000);
  });

  it('rates a board on ESPHome 2024.7.3 as below the floor', () => {
    const measured = parseEsphomeVersion('esp32-ble-proxy (esphome v2024.7.3)');
    expect(measured).toBeDefined();
    expect(esphomeVersionIsBelow(measured!, MINIMUM_ESPHOME_VERSION)).toBe(true);
  });
});
