import { describe, expect, it } from 'vitest';

import { MAX_REMEMBERED_ADVERTISERS, rememberRecent, rememberRecentKey } from '../src/ble/recentAddresses.js';

describe('remembering BLE advertisers', () => {
  it('forgets the advertisers heard longest ago once the limit is passed', () => {
    const seen = new Map<string, number>();
    for (let i = 0; i < 5; i++) rememberRecent(seen, `aa:00:00:00:00:0${i}`, i, 3);

    expect([...seen.keys()]).toEqual(['aa:00:00:00:00:02', 'aa:00:00:00:00:03', 'aa:00:00:00:00:04']);
  });

  it('keeps an advertiser that is heard again, and updates what it said', () => {
    const seen = new Map<string, number>();
    rememberRecent(seen, 'a', 1, 2);
    rememberRecent(seen, 'b', 2, 2);
    rememberRecent(seen, 'a', 3, 2);
    rememberRecent(seen, 'c', 4, 2);

    expect([...seen.entries()]).toEqual([
      ['a', 3],
      ['c', 4],
    ]);
  });

  it('bounds a set the same way', () => {
    const announced = new Set<string>();
    rememberRecentKey(announced, 'a', 2);
    rememberRecentKey(announced, 'b', 2);
    rememberRecentKey(announced, 'a', 2);
    rememberRecentKey(announced, 'c', 2);

    expect([...announced]).toEqual(['a', 'c']);
  });

  it('stays bounded under a flood of made-up addresses', () => {
    const seen = new Map<string, number>();
    for (let i = 0; i < MAX_REMEMBERED_ADVERTISERS * 4; i++) rememberRecent(seen, `spoofed-${i}`, i);

    expect(seen.size).toBe(MAX_REMEMBERED_ADVERTISERS);
    expect(seen.has(`spoofed-${MAX_REMEMBERED_ADVERTISERS * 4 - 1}`)).toBe(true);
  });
});
