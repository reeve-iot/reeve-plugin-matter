import { spawn } from 'node:child_process';
import { existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { serveBleProxy, type BleProxyService } from '../../src/ble/webSocketProxy.js';
import { FakeGattRadio } from '../support/fakeGattRadio.js';
import { tlsFixture } from '../support/tlsFixtures.js';

/**
 * An operator, or anything else that can set the adapter's environment, may start it with NODE_TLS_REJECT_UNAUTHORIZED=0.
 * That is set when the process starts, so the dialler runs in a child process started with it, the built adapter code
 * (`dist/`, built by `pretest:e2e`) dialling a proxy whose certificate no trusted CA signed.
 */

const PACKAGE_DIR = fileURLToPath(new URL('../../', import.meta.url));
const DIALLER = resolve(PACKAGE_DIR, 'dist/ble/webSocketProxy.js');
const WS = resolve(PACKAGE_DIR, 'node_modules/ws/wrapper.mjs');
const TOKEN = 'test-token-that-is-long-enough-to-be-accepted';
const ENVIRONMENT_WITHOUT_CHECKS = { NODE_TLS_REJECT_UNAUTHORIZED: '0' };

let dir: string;
let proxy: BleProxyService;

beforeAll(async () => {
  if (!existsSync(DIALLER)) throw new Error(`${DIALLER} is missing; run npm run build first`);
  dir = mkdtempSync(join(tmpdir(), 'reeve-ble-tls-'));
  writeFileSync(
    join(dir, 'adapter-dial.mjs'),
    [
      `import { connectBleProxy } from ${JSON.stringify(pathToFileURL(DIALLER).href)};`,
      'try {',
      '  const socket = await connectBleProxy({ endpoint: process.argv[2], token: process.argv[3], log: () => {}, handshakeTimeoutMs: 5000 });',
      "  console.log('connected');",
      '  socket.close();',
      '} catch (error) {',
      "  console.log(`refused ${error.code ?? error.message}`);",
      '}',
    ].join('\n'),
  );
  writeFileSync(
    join(dir, 'bare-dial.mjs'),
    [
      `import { WebSocket } from ${JSON.stringify(pathToFileURL(WS).href)};`,
      "const socket = new WebSocket(process.argv[2], { headers: { Authorization: `Bearer ${process.argv[3]}` } });",
      "socket.once('open', () => { console.log('connected'); socket.close(); });",
      "socket.once('error', error => console.log(`refused ${error.code ?? error.message}`));",
    ].join('\n'),
  );
  proxy = await serveBleProxy({
    radio: new FakeGattRadio([]),
    token: TOKEN,
    log: () => undefined,
    host: '127.0.0.1',
    port: 0,
    tls: { certificate: tlsFixture('server.pem'), key: tlsFixture('server.key') },
  });
});

afterAll(async () => {
  await proxy?.close();
  rmSync(dir, { recursive: true, force: true });
});

function dialFromChild(script: string): Promise<string> {
  return new Promise(done => {
    const child = spawn(process.execPath, [join(dir, script), `wss://localhost:${proxy.port}`, TOKEN], {
      env: { PATH: process.env['PATH'] ?? '', ...ENVIRONMENT_WITHOUT_CHECKS },
      stdio: ['ignore', 'pipe', 'ignore'],
    });
    let stdout = '';
    child.stdout.on('data', chunk => (stdout += String(chunk)));
    child.on('close', () => done(stdout.trim()));
  });
}

describe('the adapter dialling reeve-ble-proxy in a process started with NODE_TLS_REJECT_UNAUTHORIZED=0', () => {
  it('is an environment that does switch the checks off for a client that leaves them to Node', async () => {
    expect(await dialFromChild('bare-dial.mjs')).toBe('connected');
  });

  it('still refuses a certificate no trusted CA signed', async () => {
    expect(await dialFromChild('adapter-dial.mjs')).toMatch(/^refused (SELF_SIGNED_CERT_IN_CHAIN|UNABLE_TO_VERIFY_LEAF_SIGNATURE|UNABLE_TO_GET_ISSUER_CERT_LOCALLY)$/);
  });
});
