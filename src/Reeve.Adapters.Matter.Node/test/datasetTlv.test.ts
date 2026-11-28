import { describe, expect, it } from 'vitest';

import { validateDataset } from '../src/thread/datasetTlv.js';
import { NETWORK_KEY_HEX, VALID_DATASET, VALID_NETWORK_NAME, datasetWithout } from './support/threadDatasets.js';

describe('validateDataset', () => {
  it('accepts a complete dataset and reads its network name and mesh id', () => {
    expect(validateDataset(VALID_DATASET)).toEqual({
      valid: true,
      hex: VALID_DATASET,
      extendedPanId: '1111111122222222',
      networkName: VALID_NETWORK_NAME,
    });
  });

  it.each([
    ['wrapped over lines with spaces', `${VALID_DATASET.slice(0, 40)}\n  ${VALID_DATASET.slice(40)}\n`],
    ['in upper case', VALID_DATASET.toUpperCase()],
    ['with a 0x prefix', `0x${VALID_DATASET}`],
    ['followed by the Done that ot-ctl prints', `${VALID_DATASET}\nDone\n`],
  ])('accepts a dataset pasted %s as the same dataset', (_how, pasted) => {
    expect(validateDataset(pasted)).toMatchObject({ valid: true, hex: VALID_DATASET });
  });

  it.each([
    ['networkKey', 'no network key'],
    ['extPanId', 'no extended PAN id'],
    ['channel', 'no channel'],
  ] as const)('refuses a dataset without its %s', (missing, problem) => {
    expect(validateDataset(datasetWithout(missing))).toEqual({ valid: false, problem });
  });

  it.each([
    ['   ', 'empty'],
    ['zz11', 'not hex'],
    [`${VALID_DATASET}0`, 'odd number of hex digits'],
    [VALID_DATASET.slice(0, -2), 'truncated TLV'],
    ['05ff00', 'extended TLV length is not supported'],
  ])('refuses %j as %s', (raw, problem) => {
    expect(validateDataset(raw)).toEqual({ valid: false, problem });
  });

  it('accepts a dataset of exactly 254 bytes and refuses one a byte longer', () => {
    const padding = (bytes: number) => `fe${(bytes - 2).toString(16).padStart(2, '0')}${'00'.repeat(bytes - 2)}`;
    const base = VALID_DATASET.length / 2;
    expect(validateDataset(VALID_DATASET + padding(254 - base))).toMatchObject({ valid: true });
    expect(validateDataset(VALID_DATASET + padding(254 - base) + '00')).toEqual({
      valid: false,
      problem: 'longer than 254 bytes',
    });
  });

  it('never repeats the network key in its verdict', () => {
    const verdict = validateDataset(datasetWithout('extPanId'));
    expect(JSON.stringify(verdict)).not.toContain(NETWORK_KEY_HEX);
  });
});
