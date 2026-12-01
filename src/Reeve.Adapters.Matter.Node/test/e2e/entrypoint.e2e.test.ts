import { spawn } from 'node:child_process';
import { copyFileSync, existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

/**
 * Runs the image's entrypoint.sh as the image does, with the real heap-flag launcher (`dist/nodeFlagsMain.js`, built by
 * `pretest:e2e`) and a stand-in for the adapter that reports how Node was started. A planted module records whether
 * anything from NODE_OPTIONS or the old nodeOptions parameter ran.
 */

const PACKAGE_DIR = fileURLToPath(new URL('../../', import.meta.url));
const LAUNCHER = resolve(PACKAGE_DIR, 'dist/nodeFlagsMain.js');

interface Started {
  readonly execArgv: string[];
  readonly nodeOptions: string | null;
  readonly heapLimitMiB: number;
  readonly planted: boolean;
}

interface Ran {
  readonly code: number | null;
  readonly stdout: string;
  readonly stderr: string;
  readonly started?: Started;
}

let dir: string;
let marker: string;
let planted: string;

beforeAll(() => {
  if (!existsSync(LAUNCHER)) throw new Error(`${LAUNCHER} is missing; run npm run build first`);
  dir = mkdtempSync(join(tmpdir(), 'reeve-entrypoint-'));
  marker = join(dir, 'planted-module-ran');
  planted = join(dir, 'planted.cjs');
  copyFileSync(resolve(PACKAGE_DIR, 'entrypoint.sh'), join(dir, 'entrypoint.sh'));
  writeFileSync(join(dir, 'node-flags.mjs'), `import ${JSON.stringify(pathToFileURL(LAUNCHER).href)};\n`);
  writeFileSync(planted, `require('node:fs').writeFileSync(${JSON.stringify(marker)}, 'ran');\n`);
  writeFileSync(
    join(dir, 'main.mjs'),
    [
      "import { existsSync } from 'node:fs';",
      "import { getHeapStatistics } from 'node:v8';",
      'console.log(JSON.stringify({',
      '  execArgv: process.execArgv,',
      '  nodeOptions: process.env.NODE_OPTIONS ?? null,',
      '  heapLimitMiB: Math.round(getHeapStatistics().heap_size_limit / 1048576),',
      `  planted: existsSync(${JSON.stringify(marker)}),`,
      '}));',
    ].join('\n'),
  );
});

afterAll(() => rmSync(dir, { recursive: true, force: true }));

function start(env: Record<string, string>): Promise<Ran> {
  rmSync(marker, { force: true });
  return new Promise(done => {
    const child = spawn('sh', [join(dir, 'entrypoint.sh')], {
      env: { PATH: process.env['PATH'] ?? '', ...env },
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', chunk => (stdout += String(chunk)));
    child.stderr.on('data', chunk => (stderr += String(chunk)));
    child.on('close', code => {
      const line = stdout.split('\n').find(text => text.startsWith('{"execArgv"'));
      done({ code, stdout, stderr, ...(line === undefined ? {} : { started: JSON.parse(line) as Started }) });
    });
  });
}

describe('the adapter image entrypoint', () => {
  it('starts the adapter with the heap following the container limit by default, and nothing else', async () => {
    const ran = await start({});
    expect(ran.code).toBe(0);
    expect(ran.started?.execArgv).toEqual(['--max-old-space-size-percentage=33']);
    expect(ran.stderr).toBe('');
  });

  it('starts the adapter with the old space maxOldSpaceMb asks for', async () => {
    const ran = await start({ MATTER_MAX_OLD_SPACE_MB: '256' });
    expect(ran.code).toBe(0);
    expect(ran.started?.execArgv).toEqual(['--max-old-space-size=256']);

    // V8 adds its young generation, whose size differs between Node versions, so compare two old-space sizes.
    const larger = await start({ MATTER_MAX_OLD_SPACE_MB: '512' });
    expect(larger.started?.execArgv).toEqual(['--max-old-space-size=512']);
    const grownBy = larger.started!.heapLimitMiB - ran.started!.heapLimitMiB;
    expect(grownBy).toBeGreaterThanOrEqual(240);
    expect(grownBy).toBeLessThanOrEqual(272);
  });

  it.each(['64', '9000', 'lots', '256 --require=/tmp/x.cjs'])(
    'refuses to start with maxOldSpaceMb %j, exiting 78 before the adapter runs',
    async value => {
      const ran = await start({ MATTER_MAX_OLD_SPACE_MB: value });
      expect(ran.code).toBe(78);
      expect(ran.started).toBeUndefined();
      expect(ran.stderr).toMatch(/refusing to start.*maxOldSpaceMb/);
    },
  );

  it('clears NODE_OPTIONS, so a module it names never loads', async () => {
    const ran = await start({ NODE_OPTIONS: `--require=${planted}`, MATTER_MAX_OLD_SPACE_MB: '256' });
    expect(ran.code).toBe(0);
    expect(ran.started?.planted).toBe(false);
    expect(ran.started?.nodeOptions).toBeNull();
    expect(ran.started?.execArgv).toEqual(['--max-old-space-size=256']);
  });

  it.each([
    `--require=${'PLANTED'}`,
    `--import=${'PLANTED_URL'}`,
    `--max-old-space-size=256 --require=${'PLANTED'}`,
    '--inspect=0.0.0.0:9229',
    '--max-old-space-size=256 $(touch MARKER)',
    '--max-old-space-size=256`touch MARKER`',
    '--max-old-space-size=256; touch MARKER',
  ])('never passes the old nodeOptions %j to Node or a shell, and warns', async template => {
    const value = template
      .replaceAll('PLANTED_URL', pathToFileURL(planted).href)
      .replaceAll('PLANTED', planted)
      .replaceAll('MARKER', marker);
    const ran = await start({ MATTER_LEGACY_NODE_OPTIONS: value });
    expect(ran.code).toBe(0);
    expect(ran.started?.planted).toBe(false);
    expect(existsSync(marker)).toBe(false);
    expect(ran.started?.execArgv).toEqual(['--max-old-space-size-percentage=33']);
    expect(ran.stderr).toMatch(/"level":"warn".*nodeOptions is no longer passed to Node\.js/);
    expect(ran.stderr).not.toContain(planted);
    expect(ran.stderr).not.toContain(marker);
  });

  it('carries a stored --max-old-space-size=N over from the old nodeOptions', async () => {
    const ran = await start({ MATTER_LEGACY_NODE_OPTIONS: '--max-old-space-size=384' });
    expect(ran.code).toBe(0);
    expect(ran.started?.execArgv).toEqual(['--max-old-space-size=384']);
    expect(ran.stderr).toMatch(/carrying the --max-old-space-size of nodeOptions over/);
  });
});
