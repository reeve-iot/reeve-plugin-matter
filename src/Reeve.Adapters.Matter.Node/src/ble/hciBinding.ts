import { readdirSync } from 'node:fs';

const SYSFS_BLUETOOTH = '/sys/class/bluetooth';

export function hostAdapters(directory: string = SYSFS_BLUETOOTH): readonly number[] {
  try {
    return readdirSync(directory)
      .map(entry => /^hci(\d+)$/.exec(entry)?.[1])
      .filter((index): index is string => index !== undefined)
      .map(Number)
      .sort((left, right) => left - right);
  } catch {
    return [];
  }
}

export type BindingVerdict =
  | 'keep'
  | 'restart';

export function bindingVerdict(bound: number | undefined, present: readonly number[]): BindingVerdict {
  if (bound === undefined) return 'keep';
  if (present.includes(bound)) return 'keep';
  if (present.length === 0) return 'keep';
  return 'restart';
}
