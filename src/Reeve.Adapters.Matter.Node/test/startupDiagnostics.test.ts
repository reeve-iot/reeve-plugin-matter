import { describe, expect, it } from 'vitest';

import { adapterStartupDiagnostics } from '../src/main.js';

describe('adapter startup diagnostics', () => {
  it('reports the rounded V8 heap limit and configured Node options', () => {
    expect(adapterStartupDiagnostics(300 * 1048576 + 400000, '--max-old-space-size=256')).toEqual({
      heapSizeLimitMiB: 300,
      nodeOptions: '--max-old-space-size=256',
    });
  });
});
