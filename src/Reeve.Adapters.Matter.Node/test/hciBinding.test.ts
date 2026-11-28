import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterEach, describe, expect, it } from 'vitest';

import { bindingVerdict, hostAdapters } from '../src/ble/hciBinding.js';

const scratches: string[] = [];

afterEach(() => {
  for (const path of scratches.splice(0)) rmSync(path, { recursive: true, force: true });
});

function sysfs(entries: readonly string[]): string {
  const root = mkdtempSync(join(tmpdir(), 'reeve-hci-'));
  scratches.push(root);
  for (const entry of entries) mkdirSync(join(root, entry));
  return root;
}

describe('hostAdapters', () => {
  it('reports the adapters present, lowest index first', () => {
    expect(hostAdapters(sysfs(['hci1', 'hci0']))).toEqual([0, 1]);
  });

  it('sorts numerically rather than as text', () => {
    expect(hostAdapters(sysfs(['hci9', 'hci10']))).toEqual([9, 10]);
  });

  it('ignores anything that is not an adapter', () => {
    const root = sysfs(['hci0']);
    writeFileSync(join(root, 'hciconfig'), '');
    mkdirSync(join(root, 'hci'));
    expect(hostAdapters(root)).toEqual([0]);
  });

  it('reports none rather than throwing when there is no Bluetooth at all', () => {
    expect(hostAdapters(join(tmpdir(), 'reeve-hci-does-not-exist'))).toEqual([]);
  });
});

describe('bindingVerdict', () => {
  it('restarts when our adapter is gone and another has appeared', () => {
    expect(bindingVerdict(0, [1])).toBe('restart');
  });

  it('stays put when our adapter is still listed', () => {
    expect(bindingVerdict(0, [0])).toBe('keep');
  });

  it('stays put when our adapter is still listed alongside a new one', () => {
    expect(bindingVerdict(0, [0, 1])).toBe('keep');
  });

  it('stays put when the dongle was unplugged entirely', () => {
    expect(bindingVerdict(0, [])).toBe('keep');
  });

  it('stays put when no index was ever resolved', () => {
    expect(bindingVerdict(undefined, [1])).toBe('keep');
  });
});
