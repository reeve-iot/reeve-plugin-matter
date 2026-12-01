import { describe, expect, it } from 'vitest';

import { adapterStartupDiagnostics } from '../src/main.js';

describe('adapter startup diagnostics', () => {
  it('reports the rounded V8 heap limit and the heap flag the entrypoint started Node with', () => {
    expect(adapterStartupDiagnostics(300 * 1048576 + 400000, ['--max-old-space-size=256'])).toEqual({
      heapSizeLimitMiB: 300,
      heapFlag: '--max-old-space-size=256',
    });
  });

  it('says so when Node was started without one', () => {
    expect(adapterStartupDiagnostics(300 * 1048576, ['--enable-source-maps'])).toEqual({
      heapSizeLimitMiB: 300,
      heapFlag: 'none',
    });
  });
});
