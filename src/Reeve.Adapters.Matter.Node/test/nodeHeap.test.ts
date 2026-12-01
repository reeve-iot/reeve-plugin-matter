import { describe, expect, it } from 'vitest';

import {
  AUTOMATIC_HEAP_FLAG,
  decideHeapFlag,
  HeapConfigError,
  heapFlagFor,
  LEGACY_NODE_OPTIONS_ENV,
  MAX_OLD_SPACE_ENV,
  MAX_OLD_SPACE_MB,
  MIN_OLD_SPACE_MB,
} from '../src/nodeHeap.js';

const ALLOWED_FLAG = /^(--max-old-space-size=\d+|--max-old-space-size-percentage=33)$/;

describe('the heap size the entrypoint starts Node with', () => {
  describe('maxOldSpaceMb', () => {
    it.each([undefined, '', '  ', '0', '000'])('follows the container memory limit when it is %j', value => {
      const env = value === undefined ? {} : { [MAX_OLD_SPACE_ENV]: value };
      expect(decideHeapFlag(env)).toEqual({ flag: AUTOMATIC_HEAP_FLAG, source: 'automatic', warnings: [] });
    });

    it.each([MIN_OLD_SPACE_MB, 256, 1536, MAX_OLD_SPACE_MB])('builds --max-old-space-size from %i MiB', megabytes => {
      expect(decideHeapFlag({ [MAX_OLD_SPACE_ENV]: ` ${megabytes} ` })).toEqual({
        flag: `--max-old-space-size=${megabytes}`,
        source: 'maxOldSpaceMb',
        warnings: [],
      });
    });

    it.each([
      String(MIN_OLD_SPACE_MB - 1),
      String(MAX_OLD_SPACE_MB + 1),
      '1',
      '-256',
      '256.5',
      '0x100',
      '1e3',
      '256MB',
      '256 --require=/tmp/x.js',
      '--max-old-space-size=256',
      '9999999999',
    ])('refuses %j instead of starting with it', value => {
      expect(() => decideHeapFlag({ [MAX_OLD_SPACE_ENV]: value })).toThrowError(HeapConfigError);
      expect(() => decideHeapFlag({ [MAX_OLD_SPACE_ENV]: value })).toThrowError(
        new RegExp(`maxOldSpaceMb.*${MIN_OLD_SPACE_MB}.*${MAX_OLD_SPACE_MB}`),
      );
    });

    it('cannot be asked for a flag outside the limits', () => {
      expect(() => heapFlagFor(MIN_OLD_SPACE_MB - 1)).toThrowError(HeapConfigError);
      expect(() => heapFlagFor(MAX_OLD_SPACE_MB + 1)).toThrowError(HeapConfigError);
      expect(() => heapFlagFor(256.5)).toThrowError(HeapConfigError);
    });
  });

  describe('the 1.x nodeOptions, carried over only as a heap size', () => {
    it.each(['', '--max-old-space-size-percentage=33', '  --max-old-space-size-percentage=33  '])(
      'treats %j, the old default, as the automatic setting without a warning',
      value => {
        expect(decideHeapFlag({ [LEGACY_NODE_OPTIONS_ENV]: value })).toEqual({
          flag: AUTOMATIC_HEAP_FLAG,
          source: 'automatic',
          warnings: [],
        });
      },
    );

    it('carries --max-old-space-size=N over while maxOldSpaceMb is 0, and says to move it', () => {
      const decision = decideHeapFlag({ [MAX_OLD_SPACE_ENV]: '0', [LEGACY_NODE_OPTIONS_ENV]: ' --max-old-space-size=512 ' });
      expect(decision.flag).toBe('--max-old-space-size=512');
      expect(decision.source).toBe('nodeOptions');
      expect(decision.warnings).toHaveLength(1);
      expect(decision.warnings[0]!.message).toMatch(/set maxOldSpaceMb.*clear nodeOptions/);
    });

    it('lets maxOldSpaceMb win over a carried-over value, and warns', () => {
      const decision = decideHeapFlag({ [MAX_OLD_SPACE_ENV]: '384', [LEGACY_NODE_OPTIONS_ENV]: '--max-old-space-size=512' });
      expect(decision.flag).toBe('--max-old-space-size=384');
      expect(decision.source).toBe('maxOldSpaceMb');
      expect(decision.warnings.map(warning => warning.message)).toEqual([
        expect.stringMatching(/nodeOptions is ignored because maxOldSpaceMb is set/),
      ]);
    });

    it.each(['--max-old-space-size=64', '--max-old-space-size=100000'])(
      'ignores %s, outside the limits, with a warning instead of refusing to start',
      value => {
        const decision = decideHeapFlag({ [LEGACY_NODE_OPTIONS_ENV]: value });
        expect(decision.flag).toBe(AUTOMATIC_HEAP_FLAG);
        expect(decision.warnings).toHaveLength(1);
      },
    );

    const HOSTILE = [
      '--require=/tmp/evil.cjs',
      '--require /tmp/evil.cjs',
      '-r /tmp/evil.cjs',
      '--import=data:text/javascript,process.exit(9)',
      '--inspect=0.0.0.0:9229',
      '--inspect-brk',
      '--eval=require("child_process").execSync("id")',
      '--max-old-space-size=256 --require=/tmp/evil.cjs',
      '--require=/tmp/evil.cjs --max-old-space-size=256',
      '--max-old-space-size=256\n--require=/tmp/evil.cjs',
      '--max-old-space-size=256;--require=/tmp/evil.cjs',
      '--max-old-space-size=256 $(touch /tmp/pwned)',
      '--max-old-space-size=256`id`',
      '--max_old_space_size=256',
      '--max-old-space-size-percentage=90',
      '--heapsnapshot-near-heap-limit=1 --diagnostic-dir=/tmp',
      '--disable-proto=delete',
    ];

    it.each(HOSTILE)('never turns %j into anything but the automatic flag, and warns', value => {
      const decision = decideHeapFlag({ [LEGACY_NODE_OPTIONS_ENV]: value });
      expect(decision.flag).toBe(AUTOMATIC_HEAP_FLAG);
      expect(decision.source).toBe('automatic');
      expect(decision.warnings).toHaveLength(1);
      expect(decision.warnings[0]!.message).toMatch(/no longer passed to Node\.js/);
    });

    it.each(HOSTILE)('keeps the values of %j out of the warning, naming only the options', value => {
      const logged = JSON.stringify(decideHeapFlag({ [LEGACY_NODE_OPTIONS_ENV]: value }).warnings);
      for (const secretish of ['/tmp/evil.cjs', 'child_process', '0.0.0.0', 'process.exit', 'touch', 'diagnostic-dir=/tmp']) {
        expect(logged).not.toContain(secretish);
      }
    });

    it.each(HOSTILE)('builds an allowed flag from %j even with maxOldSpaceMb set', value => {
      expect(decideHeapFlag({ [MAX_OLD_SPACE_ENV]: '256', [LEGACY_NODE_OPTIONS_ENV]: value }).flag).toBe(
        '--max-old-space-size=256',
      );
    });
  });

  it('only ever answers with one of the two flags the entrypoint allows', () => {
    const values = ['', '0', '128', '8192', '--max-old-space-size=300', '--require=x', '--max-old-space-size=1'];
    for (const heap of ['', '0', '200']) {
      for (const legacy of values) {
        const flag = decideHeapFlag({ [MAX_OLD_SPACE_ENV]: heap, [LEGACY_NODE_OPTIONS_ENV]: legacy }).flag;
        expect(flag).toMatch(ALLOWED_FLAG);
      }
    }
  });

  it('does not read NODE_OPTIONS at all', () => {
    expect(decideHeapFlag({ NODE_OPTIONS: '--max-old-space-size=4096 --require=/tmp/evil.cjs' }).flag).toBe(
      AUTOMATIC_HEAP_FLAG,
    );
  });
});
