import type { IncomingMessage, ServerResponse } from 'node:http';
import { createServer, type Server } from 'node:https';
import type { AddressInfo } from 'node:net';
import * as tls from 'node:tls';
import { afterEach, describe, expect, it } from 'vitest';

import { applyTrustedCaCertificates } from '@reeve-iot/workload-client';
import { classifyTlsFailure, createHttpsBorderRouterClient } from '../src/thread/httpsBorderRouterClient.js';
import { VALID_DATASET } from './support/threadDatasets.js';
import { CA_PEM as CA, tlsFixture as pem } from './support/tlsFixtures.js';

type Handler = (request: IncomingMessage, response: ServerResponse) => void;
let server: Server | undefined;
const seen: { method: string; url: string; authorization: string | undefined; accept: string | undefined }[] = [];

async function serve(handler: Handler, identity = 'server', host = 'localhost'): Promise<URL> {
  server = createServer({ cert: pem(`${identity}.pem`), key: pem(`${identity}.key`) }, (request, response) => {
    seen.push({
      method: request.method ?? '',
      url: request.url ?? '',
      authorization: request.headers.authorization,
      accept: request.headers.accept,
    });
    handler(request, response);
  });
  await new Promise<void>(resolve => server!.listen(0, '127.0.0.1', resolve));
  return new URL(`https://${host}:${(server.address() as AddressInfo).port}/`);
}

const savedCaEnv = process.env.REEVE_TRUSTED_CA_CERTIFICATES;
const defaultCaCertificates = tls.getCACertificates('default');

afterEach(async () => {
  seen.length = 0;
  server?.closeAllConnections();
  await new Promise<void>(resolve => (server ? server.close(() => resolve()) : resolve()));
  server = undefined;
  if (savedCaEnv === undefined) {
    delete process.env.REEVE_TRUSTED_CA_CERTIFICATES;
  } else {
    process.env.REEVE_TRUSTED_CA_CERTIFICATES = savedCaEnv;
  }
  tls.setDefaultCACertificates(defaultCaCertificates);
});

const text = (status: number, body: string): Handler => (_request, response) => {
  response.writeHead(status, { 'content-type': 'text/plain' }).end(body);
};

function trustFixtureCa(): void {
  process.env.REEVE_TRUSTED_CA_CERTIFICATES = CA;
  applyTrustedCaCertificates();
}


describe('the https border router client', () => {
  it('reads over TLS when the host CA list is applied to Node defaults', async () => {
    const url = await serve(text(200, VALID_DATASET));
    expect(await createHttpsBorderRouterClient(url).activeDataset()).toEqual({ ok: false, failure: 'untrusted' });
    process.env.REEVE_TRUSTED_CA_CERTIFICATES = CA;
    applyTrustedCaCertificates();
    const client = createHttpsBorderRouterClient(url, {});
    expect(client.transport).toBe('https');
    expect(await client.activeDataset()).toEqual({ ok: true, value: VALID_DATASET });
  });

  it('parses the node and the border agent id exactly as the http client does', async () => {
    trustFixtureCa();
    const url = await serve((request, response) => {
      const body = request.url === '/node/ba-id' ? '"A1B2"' : JSON.stringify({ state: 'Leader', networkName: 'Home', routerCount: 2 });
      response.writeHead(200, { 'content-type': 'application/json' }).end(body);
    });
    const client = createHttpsBorderRouterClient(url, {});
    expect(await client.nodeState()).toEqual({ ok: true, value: { role: 'leader', networkName: 'Home', routerCount: 2 } });
    expect(await client.borderAgentId()).toEqual({ ok: true, value: 'a1b2' });
  });

  it('only ever issues GET, whatever it is asked for', async () => {
    trustFixtureCa();
    const url = await serve(text(200, '"aa"'));
    const client = createHttpsBorderRouterClient(url, {});
    await client.activeDataset();
    await client.nodeState();
    await client.borderAgentId();
    expect(new Set(seen.map(entry => entry.method))).toEqual(new Set(['GET']));
  });

  it('keeps a path prefix, for a proxy that serves the router under one', async () => {
    trustFixtureCa();
    const base = await serve(text(200, '"aa"'));
    await createHttpsBorderRouterClient(new URL('otbr?x=1#f', base), {}).borderAgentId();
    expect(seen[0]!.url).toBe('/otbr/node/ba-id');
  });

  it('classifies an untrusted certificate as untrusted', async () => {
    const url = await serve(text(200, VALID_DATASET), 'wrong-host', 'localhost');
    process.env.REEVE_TRUSTED_CA_CERTIFICATES = CA;
    applyTrustedCaCertificates();
    expect(await createHttpsBorderRouterClient(url).activeDataset()).toEqual({ ok: false, failure: 'untrusted' });
    expect(seen).toEqual([]);
  });

  it('does not follow a redirect', async () => {
    trustFixtureCa();
    const url = await serve((request, response) => {
      response.writeHead(request.url === '/elsewhere' ? 200 : 302, { location: '/elsewhere' }).end(VALID_DATASET);
    });
    const client = createHttpsBorderRouterClient(url, {});
    expect(await client.activeDataset()).toEqual({ ok: false, failure: 'unexpected-response' });
    expect(seen.map(entry => entry.url)).toEqual(['/node/dataset/active']);
  });

  it('calls a body that is not what the endpoint serves unexpected, and one too large to be it too', async () => {
    trustFixtureCa();
    const small = await serve(text(200, '<html>'));
    expect(await createHttpsBorderRouterClient(small, {}).activeDataset()).toEqual({
      ok: false, failure: 'unexpected-response',
    });
    await afterEachNow();
    const big = await serve(text(200, 'a'.repeat(2_000_000)));
    expect(await createHttpsBorderRouterClient(big, {}).activeDataset()).toEqual({
      ok: false, failure: 'unexpected-response',
    });
  });

  it('gives up on a proxy that accepts the connection and never answers, and drops the connection', async () => {
    trustFixtureCa();
    let drop: () => void = () => undefined;
    const dropped = new Promise<void>(resolve => (drop = resolve));
    const url = await serve((_request, response) => void response.on('close', drop));
    const result = await createHttpsBorderRouterClient(url, { timeoutMs: 300 }).nodeState();
    expect(result).toEqual({ ok: false, failure: 'unreachable' });
    await dropped;
  });

  it('calls a refused connection unreachable, not untrusted', async () => {
    const url = await serve(text(200, ''));
    await new Promise<void>(resolve => server!.close(() => resolve()));
    server = undefined;
    expect(await createHttpsBorderRouterClient(url, {}).nodeState()).toEqual({ ok: false, failure: 'unreachable' });
  });

  it('calls a plain-http listener on the port unreachable: nothing there speaks TLS', async () => {
    const { createServer: plain } = await import('node:http');
    const listener = plain((_q, r) => r.end('hi'));
    await new Promise<void>(resolve => listener.listen(0, '127.0.0.1', resolve));
    const port = (listener.address() as AddressInfo).port;
    try {
      const client = createHttpsBorderRouterClient(new URL(`https://localhost:${port}/`), {});
      expect(await client.nodeState()).toEqual({ ok: false, failure: 'unreachable' });
    } finally {
      listener.closeAllConnections();
      listener.close();
    }
  });
});

async function afterEachNow(): Promise<void> {
  server?.closeAllConnections();
  await new Promise<void>(resolve => (server ? server.close(() => resolve()) : resolve()));
  server = undefined;
}

describe('what counts as a certificate problem', () => {
  const coded = (code: string): Error => Object.assign(new Error('boom'), { code });

  it.each([
    'DEPTH_ZERO_SELF_SIGNED_CERT',
    'SELF_SIGNED_CERT_IN_CHAIN',
    'UNABLE_TO_VERIFY_LEAF_SIGNATURE',
    'UNABLE_TO_GET_ISSUER_CERT_LOCALLY',
    'CERT_HAS_EXPIRED',
    'CERT_NOT_YET_VALID',
    'CERT_REVOKED',
    'ERR_TLS_CERT_ALTNAME_INVALID',
    'HOSTNAME_MISMATCH',
    'CA_KEY_TOO_SMALL',
    'EE_KEY_TOO_SMALL',
    'CA_MD_TOO_WEAK',
    'UNABLE_TO_DECRYPT_CERT_SIGNATURE',
    'ERR_TLS_CERT_ALTNAME_FORMAT',
  ])('maps %s to untrusted', code => {
    expect(classifyTlsFailure(coded(code))).toBe('untrusted');
  });

  it.each(['ECONNREFUSED', 'ECONNRESET', 'ETIMEDOUT', 'ENOTFOUND', 'EHOSTUNREACH', 'ABORT_ERR', 'ERR_SSL_WRONG_VERSION_NUMBER'])(
    'maps %s to unreachable',
    code => expect(classifyTlsFailure(coded(code))).toBe('unreachable'),
  );

  it('maps something that is not an error with a code to unreachable', () => {
    expect(classifyTlsFailure(new Error('boom'))).toBe('unreachable');
    expect(classifyTlsFailure('boom')).toBe('unreachable');
    expect(classifyTlsFailure(undefined)).toBe('unreachable');
  });
});
