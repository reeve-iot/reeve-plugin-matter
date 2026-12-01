import { spawn } from 'node:child_process';
import { existsSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { beforeAll, describe, expect, it } from 'vitest';

/**
 * Starts the built `reeve-ble-proxy` entrypoint (`dist/bleProxyMain.js`, built by `pretest:e2e`) the way an operator does, to
 * show which transport it serves. The transport is decided before the radio is touched, so no Bluetooth hardware is needed.
 */

const PACKAGE_DIR = fileURLToPath(new URL('../../', import.meta.url));
const ENTRY = resolve(PACKAGE_DIR, 'dist/bleProxyMain.js');
const FIXTURES = resolve(PACKAGE_DIR, 'test/fixtures/tls');
const TOKEN = 'e2e-proxy-token-0123456789abcdef0123';

interface Ran {
  readonly code: number | null;
  readonly lines: Record<string, unknown>[];
}

beforeAll(() => {
  if (!existsSync(ENTRY)) throw new Error(`${ENTRY} is missing; run npm run build first`);
});

/** Runs the proxy until it exits or until a log line matches `until`, then stops it. */
function startProxy(env: Record<string, string>, until?: (line: Record<string, unknown>) => boolean): Promise<Ran> {
  return new Promise(done => {
    const child = spawn(process.execPath, [ENTRY], {
      env: {
        PATH: process.env['PATH'] ?? '',
        REEVE_BLE_PROXY_TOKEN: TOKEN,
        REEVE_BLE_PROXY_HOST: '127.0.0.1',
        REEVE_BLE_PROXY_PORT: '0',
        ...env,
      },
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    const lines: Record<string, unknown>[] = [];
    let buffered = '';
    const timer = setTimeout(() => child.kill('SIGKILL'), 20_000);
    child.stdout.on('data', chunk => {
      buffered += String(chunk);
      const complete = buffered.split('\n');
      buffered = complete.pop() ?? '';
      for (const text of complete) {
        if (!text.startsWith('{')) continue;
        const line = JSON.parse(text) as Record<string, unknown>;
        lines.push(line);
        if (until?.(line)) child.kill('SIGKILL');
      }
    });
    child.on('close', code => {
      clearTimeout(timer);
      done({ code, lines });
    });
  });
}

const refusal = (ran: Ran) => ran.lines.find(line => line['message'] === 'the BLE proxy could not start');

describe('reeve-ble-proxy at startup', () => {
  it('refuses to start without a certificate instead of serving plain ws://', async () => {
    const ran = await startProxy({});
    expect(ran.code).toBe(1);
    expect(String(refusal(ran)?.['error'])).toMatch(/serves TLS by default.*REEVE_BLE_PROXY_TRANSPORT=plain/);
    expect(ran.lines.some(line => line['message'] === 'the BLE proxy is listening')).toBe(false);
  });

  it('refuses half a TLS configuration', async () => {
    const ran = await startProxy({ REEVE_BLE_PROXY_TLS_CERT: resolve(FIXTURES, 'server.pem') });
    expect(ran.code).toBe(1);
    expect(String(refusal(ran)?.['error'])).toMatch(/must be set together/);
  });

  it('refuses plain together with a certificate', async () => {
    const ran = await startProxy({
      REEVE_BLE_PROXY_TRANSPORT: 'plain',
      REEVE_BLE_PROXY_TLS_CERT: resolve(FIXTURES, 'server.pem'),
      REEVE_BLE_PROXY_TLS_KEY: resolve(FIXTURES, 'server.key'),
    });
    expect(ran.code).toBe(1);
    expect(String(refusal(ran)?.['error'])).toMatch(/REEVE_BLE_PROXY_TRANSPORT is plain but/);
  });

  it('warns that TLS is off when told to serve plain ws://', async () => {
    const isWarning = (line: Record<string, unknown>) => line['level'] === 'warn' && /TLS is off/.test(String(line['message']));
    const ran = await startProxy({ REEVE_BLE_PROXY_TRANSPORT: 'plain' }, isWarning);
    expect(ran.lines.filter(isWarning)).toHaveLength(1);
    expect(refusal(ran)?.['error'] ?? '').not.toMatch(/TLS|TRANSPORT/);
  });
});
