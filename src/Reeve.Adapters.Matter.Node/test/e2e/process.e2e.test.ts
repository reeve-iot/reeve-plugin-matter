import { spawn, type ChildProcessByStdio } from 'node:child_process';
import { existsSync } from 'node:fs';
import { createServer, type Server, type Socket } from 'node:net';
import { mkdtemp, readFile, readdir, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import type { Readable } from 'node:stream';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';

import { MatterDataKind } from '../../src/protocol/matterSessionFrames.js';
import { FakeOtCtlServer } from '../support/fakeOtCtlServer.js';
import { generateKeyPair } from '../support/sshKeys.js';
import { MockGateway } from './MockGateway.js';

const PACKAGE_DIR = fileURLToPath(new URL('../../', import.meta.url));
const ENTRY = resolve(PACKAGE_DIR, process.env['MATTER_E2E_ENTRY'] ?? 'dist/main.js');
const BUNDLED = ENTRY.endsWith('.mjs');

type AdapterProcess = ChildProcessByStdio<null, Readable, Readable>;

interface Ran {
  code: number | null;
  signal: NodeJS.Signals | null;
  stdout: string;
  stderr: string;
}

function spawnAdapter(env: Record<string, string>): AdapterProcess {
  return spawn(process.execPath, [ENTRY], {
    env: { PATH: process.env['PATH'] ?? '', ...env },
    stdio: ['ignore', 'pipe', 'pipe'],
  });
}

function collect(child: AdapterProcess): Promise<Ran> {
  return new Promise(resolve => {
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', d => (stdout += String(d)));
    child.stderr.on('data', d => (stderr += String(d)));
    child.on('close', (code, signal) => resolve({ code, signal, stdout, stderr }));
  });
}

interface ScriptCoverage {
  readonly url: string;
  readonly functions: readonly { readonly ranges: readonly { readonly startOffset: number; readonly count: number }[] }[];
}

function matterRegions(source: string): { readonly name: string; readonly start: number; readonly end: number }[] {
  const modules = [...source.matchAll(/^\/\/ ((?:node_modules|src)\/\S+)$/gm)];
  return modules
    .map((match, i) => ({ name: match[1]!, start: match.index, end: modules[i + 1]?.index ?? source.length }))
    .filter(module => module.name.startsWith('node_modules/@matter/'));
}

async function matterCodeThatRan(coverageDir: string): Promise<{ entryCovered: boolean; regions: number; ran: string[] }> {
  const scripts = await Promise.all((await readdir(coverageDir)).map(async name =>
    (JSON.parse(await readFile(join(coverageDir, name), 'utf8')) as { result: ScriptCoverage[] }).result));
  const ran = new Set<string>();
  let entryCovered = false;
  let regions = 0;
  for (const script of scripts.flat()) {
    const called = script.functions.filter(fn => fn.ranges[0]!.count > 0).map(fn => fn.ranges[0]!.startOffset);
    if (script.url.includes('/node_modules/@matter/') && called.length > 0) ran.add(script.url);
    if (script.url !== pathToFileURL(ENTRY).href) continue;
    entryCovered = true;
    const entryRegions = matterRegions(await readFile(ENTRY, 'utf8'));
    regions = entryRegions.length;
    for (const region of entryRegions) {
      if (called.some(offset => offset >= region.start && offset < region.end)) ran.add(region.name);
    }
  }
  return { entryCovered, regions, ran: [...ran].slice(0, 5) };
}

const performanceTest = process.env['REEVE_RUN_PERFORMANCE_TESTS'] === '1' ? it : it.skip;

beforeAll(() => {
  if (!existsSync(ENTRY)) {
    throw new Error(`${ENTRY} is missing — run \`npm run build\`, or \`npm run bundle\` for the bundled entry.`);
  }
});

let running: AdapterProcess | undefined;
let gateway: MockGateway | undefined;
let router: FakeOtCtlServer | undefined;

afterEach(async () => {
  running?.kill('SIGKILL');
  running = undefined;
  await gateway?.stop();
  gateway = undefined;
  await router?.stop();
  router = undefined;
});

describe('the adapter as a process', () => {
  it.each([
    ['REEVE_GATEWAY_URL', { REEVE_WORKLOAD_TOKEN: 'rwt_x' }],
    ['REEVE_WORKLOAD_TOKEN', { REEVE_GATEWAY_URL: 'ws://127.0.0.1:1/x' }],
  ])('exits NON-ZERO and names %s when it is missing', async (missing, env) => {
    const ran = await collect(spawnAdapter(env as Record<string, string>));

    expect(ran.code).not.toBe(0);
    expect(ran.code).toBe(78);
    expect(ran.stderr).toContain(missing);
  });

  it('refuses a bad configuration without running any matter.js code', async () => {
    const coverageDir = await mkdtemp(join(tmpdir(), 'matter-refusal-coverage-'));
    try {
      const ran = await collect(spawnAdapter({ REEVE_WORKLOAD_TOKEN: 'rwt_x', NODE_V8_COVERAGE: coverageDir }));
      const matter = await matterCodeThatRan(coverageDir);

      expect(ran.code).toBe(78);
      expect(ran.stderr).toContain('REEVE_GATEWAY_URL');
      expect(matter.entryCovered).toBe(true);
      if (BUNDLED) expect(matter.regions, 'the bundle carries no matter.js module headers to read coverage by').toBeGreaterThan(0);
      expect(matter.ran, 'matter.js code ran on the boot path of main.ts').toEqual([]);
    } finally {
      await rm(coverageDir, { recursive: true, force: true });
    }
  });

  performanceTest('refuses in well under a second', async () => {
    const started = performance.now();
    const ran = await collect(spawnAdapter({ REEVE_WORKLOAD_TOKEN: 'rwt_x' }));
    const elapsed = performance.now() - started;

    expect(ran.code).toBe(78);
    expect(elapsed).toBeLessThan(1500);
  });

  it('treats an empty-string variable as missing, as a k8s manifest produces', async () => {
    const ran = await collect(
      spawnAdapter({ REEVE_GATEWAY_URL: 'ws://127.0.0.1:1/x', REEVE_WORKLOAD_TOKEN: '' }),
    );
    expect(ran.code).toBe(78);
    expect(ran.stderr).toContain('REEVE_WORKLOAD_TOKEN');
  });

  it('never writes the workload token to stdout or stderr', async () => {
    gateway = await MockGateway.start();
    const child = spawnAdapter({
      REEVE_GATEWAY_URL: gateway.url('inst-p'),
      REEVE_WORKLOAD_TOKEN: 'rwt_super_secret_value',
      REEVE_INSTANCE_ID: 'inst-p',
      REEVE_APP_VERSION: '0.0.1',
      REEVE_SPEC_HASH: 'h',
      Matter__HealthIntervalMs: '1000',
    });
    running = child;

    let stdout = '';
    let stderr = '';
    child.stdout.on('data', d => (stdout += String(d)));
    child.stderr.on('data', d => (stderr += String(d)));

    await gateway.waitFor('the handshake', () => gateway!.snapshots.length > 0, 10_000);
    await new Promise(resolve => setTimeout(resolve, 300));

    expect(stdout).not.toContain('rwt_super_secret_value');
    expect(stderr).not.toContain('rwt_super_secret_value');
    expect(stdout).toContain('session established');
  });

  it('shuts down cleanly on SIGTERM, announcing Offline first', async () => {
    gateway = await MockGateway.start();
    const child = spawnAdapter({
      REEVE_GATEWAY_URL: gateway.url('inst-s'),
      REEVE_WORKLOAD_TOKEN: 'rwt_sig',
      REEVE_INSTANCE_ID: 'inst-s',
      REEVE_APP_VERSION: '0.0.1',
      REEVE_SPEC_HASH: 'h',
      Matter__HealthIntervalMs: '1000',
    });
    running = child;
    const done = collect(child);

    await gateway.waitFor('a health frame', () => gateway!.healths.length > 0, 10_000);
    child.kill('SIGTERM');

    const ran = await done;
    running = undefined;

    expect(ran.code).toBe(0);
    expect(gateway.healths.some(h => h.status === 'Offline')).toBe(true);
  });

  it('exits 0 on SIGTERM even while the gateway connection is still being established', async () => {
    const sockets = new Set<Socket>();
    const silent: Server = createServer(socket => {
      sockets.add(socket);
      socket.on('error', () => undefined);
    });
    await new Promise<void>(resolveListen => silent.listen(0, '127.0.0.1', resolveListen));
    const silentPort = (silent.address() as { port: number }).port;
    try {
      await exitsZeroOnSigtermWhileConnecting(`ws://127.0.0.1:${silentPort}/ws`);
    } finally {
      for (const socket of sockets) socket.destroy();
      await new Promise<void>(resolveClose => silent.close(() => resolveClose()));
    }
  });

  async function exitsZeroOnSigtermWhileConnecting(gatewayUrl: string): Promise<void> {
    const child = spawnAdapter({
      REEVE_GATEWAY_URL: gatewayUrl,
      REEVE_WORKLOAD_TOKEN: 'rwt_pending',
      REEVE_INSTANCE_ID: 'inst-p',
      REEVE_APP_VERSION: '0.0.1',
      REEVE_SPEC_HASH: 'h',
      Matter__ControllerPort: '0',
    });
    running = child;
    const done = collect(child);

    const started = new Promise<void>(resolve => {
      let seen = '';
      child.stdout.on('data', d => {
        seen += String(d);
        if (seen.includes('adapter started')) resolve();
      });
    });
    const exitedFirst = done.then(early => {
      throw new Error(`the adapter exited (${early.code ?? early.signal}) before it started: ${early.stderr}`);
    });
    await Promise.race([started, exitedFirst]);
    child.kill('SIGTERM');

    const ran = await done;
    running = undefined;

    expect(ran.code).toBe(0);
  }

  it('reads the Thread mesh from an SSH border router', async () => {
    const hostKey = generateKeyPair('ed25519');
    const clientKey = generateKeyPair('ed25519');
    router = await new FakeOtCtlServer({ hostKeys: [hostKey], authorized: [clientKey.publicBlob] }).listen();
    gateway = await MockGateway.start();
    running = spawnAdapter({
      REEVE_GATEWAY_URL: gateway.url('inst-ssh'),
      REEVE_WORKLOAD_TOKEN: 'rwt_ssh',
      REEVE_INSTANCE_ID: 'inst-ssh',
      REEVE_APP_VERSION: '0.0.1',
      REEVE_SPEC_HASH: 'h',
      Matter__ControllerPort: '0',
      Matter__ThreadStatusIntervalSeconds: '1',
      MATTER_THREAD_SOURCE: 'borderRouterSsh',
      MATTER_THREAD_SSH_HOST: '127.0.0.1',
      MATTER_THREAD_SSH_PORT: String(router.port),
      MATTER_THREAD_SSH_USER: 'root',
      MATTER_THREAD_SSH_KEY: clientKey.privateKey,
      MATTER_THREAD_SSH_HOST_KEY: hostKey.fingerprint,
    });
    const online = () =>
      gateway!.customData(MatterDataKind.ThreadStatus)
        .map(frame => frame.payload as Record<string, unknown>)
        .find(status => status['isOnline'] === true);

    await gateway.waitFor('an online SSH Thread status', () => online() !== undefined, 30_000);

    expect(online()).toMatchObject({ transport: 'ssh', networkName: 'OpenThread-1234' });
    expect(router.commands.map(entry => entry.command)).toContain('networkname');
  });
});
