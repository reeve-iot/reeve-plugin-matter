import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import * as tls from 'node:tls';
import { fileURLToPath } from 'node:url';
import { afterEach, describe, expect, it } from 'vitest';

import { applyTrustedCaCertificates } from '@reeve-iot/workload-client';
import { connectBleProxy, serveBleProxy, type BleProxyService } from '../src/ble/webSocketProxy.js';
import { classifyTlsFailure } from '../src/thread/httpsBorderRouterClient.js';
import { FakeGattRadio } from './support/fakeGattRadio.js';
import { CA_PEM, tlsFixture } from './support/tlsFixtures.js';

const TOKEN = 'test-token-that-is-long-enough-to-be-accepted';

const running: BleProxyService[] = [];
const savedCaEnv = process.env.REEVE_TRUSTED_CA_CERTIFICATES;
const savedRejectEnv = process.env.NODE_TLS_REJECT_UNAUTHORIZED;
const defaultCaCertificates = tls.getCACertificates('default');

function restore(name: string, value: string | undefined): void {
  if (value === undefined) delete process.env[name];
  else process.env[name] = value;
}

afterEach(async () => {
  for (const service of running.splice(0)) await service.close().catch(() => undefined);
  restore('REEVE_TRUSTED_CA_CERTIFICATES', savedCaEnv);
  restore('NODE_TLS_REJECT_UNAUTHORIZED', savedRejectEnv);
  tls.setDefaultCACertificates(defaultCaCertificates);
});

async function tlsProxy(identity = 'server'): Promise<BleProxyService> {
  const service = await serveBleProxy({
    radio: new FakeGattRadio([]),
    token: TOKEN,
    log: () => undefined,
    host: '127.0.0.1',
    port: 0,
    tls: { certificate: tlsFixture(`${identity}.pem`), key: tlsFixture(`${identity}.key`) },
  });
  running.push(service);
  return service;
}

function trustFixtureCa(): void {
  process.env.REEVE_TRUSTED_CA_CERTIFICATES = CA_PEM;
  applyTrustedCaCertificates();
}

const dial = (service: BleProxyService) =>
  connectBleProxy({ endpoint: `wss://localhost:${service.port}`, token: TOKEN, log: () => undefined, handshakeTimeoutMs: 5_000 });

describe('the adapter dialling reeve-ble-proxy over wss://', () => {
  it('connects when the proxy certificate chains to a trusted CA', async () => {
    trustFixtureCa();
    const socket = await dial(await tlsProxy());
    socket.close();
  });

  it('refuses a certificate no trusted CA signed, and reports it as untrusted', async () => {
    const failure = await dial(await tlsProxy()).then(() => undefined, (error: unknown) => error);
    expect(failure).toBeInstanceOf(Error);
    expect(classifyTlsFailure(failure)).toBe('untrusted');
  });

  it('refuses a certificate for another host name, even from a trusted CA', async () => {
    trustFixtureCa();
    const failure = await dial(await tlsProxy('wrong-host')).then(() => undefined, (error: unknown) => error);
    expect(failure).toBeInstanceOf(Error);
  });

  it('keeps checking the certificate when NODE_TLS_REJECT_UNAUTHORIZED=0 is in the environment', async () => {
    process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';
    const failure = await dial(await tlsProxy()).then(() => undefined, (error: unknown) => error);
    expect(failure).toBeInstanceOf(Error);
    expect(classifyTlsFailure(failure)).toBe('untrusted');
  });
});

describe('certificate checks cannot be switched off quietly', () => {
  const SOURCE = fileURLToPath(new URL('../src', import.meta.url));

  function sources(directory: string): string[] {
    return readdirSync(directory, { withFileTypes: true }).flatMap(entry => {
      const path = join(directory, entry.name);
      if (entry.isDirectory()) return sources(path);
      return entry.name.endsWith('.ts') ? [path] : [];
    });
  }

  const FORBIDDEN = [
    /rejectUnauthorized\s*:\s*(false|0|!|undefined|null)/,
    /checkServerIdentity\s*[:=]/,
    /process\.env(\.NODE_TLS_REJECT_UNAUTHORIZED|\[\s*['"]NODE_TLS_REJECT_UNAUTHORIZED['"]\s*\])\s*=[^=]/,
    /setDefaultCACertificates\s*\(\s*\[\s*\]/,
  ];

  it.each(FORBIDDEN.map(pattern => [String(pattern), pattern] as const))(
    'no adapter or proxy source matches %s',
    (_name, pattern) => {
      const offenders = sources(SOURCE).filter(path => pattern.test(readFileSync(path, 'utf8')));
      expect(offenders).toEqual([]);
    },
  );
});
