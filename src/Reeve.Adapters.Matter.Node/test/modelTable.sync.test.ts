import { readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

import { describe, expect, it } from 'vitest';

import { buildModelTable, serializeModelTable } from './support/modelTable.js';

const COMMITTED = fileURLToPath(new URL('../../Reeve.Plugins.Matter/Resources/matter-model.json', import.meta.url));

describe('matter-model.json', () => {
  it('matches a fresh build from the adapter\'s @matter/model', () => {
    const fresh = serializeModelTable(buildModelTable());
    if (process.env['UPDATE_MODEL_TABLE'] === '1') {
      writeFileSync(COMMITTED, fresh);
    }
    expect(readFileSync(COMMITTED, 'utf8')).toBe(fresh);
  });

  it('builds the same bytes twice', () => {
    expect(serializeModelTable(buildModelTable())).toBe(serializeModelTable(buildModelTable()));
  });
});
