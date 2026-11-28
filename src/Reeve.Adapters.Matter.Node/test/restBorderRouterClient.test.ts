import { createServer, type IncomingMessage, type Server, type ServerResponse } from 'node:http';
import type { AddressInfo } from 'node:net';
import { afterEach, describe, expect, it } from 'vitest';

import { createRestBorderRouterClient } from '../src/thread/restBorderRouterClient.js';
import { VALID_DATASET } from './support/threadDatasets.js';

async function probeIpv6Loopback(): Promise<boolean> {
  const probe = createServer();
  try {
    await new Promise<void>((resolve, reject) => {
      probe.once('error', reject);
      probe.listen(0, '::1', resolve);
    });
    return true;
  } catch {
    return false;
  } finally {
    probe.close();
  }
}
const hasIpv6Loopback = await probeIpv6Loopback();

type Handler = (request: IncomingMessage, response: ServerResponse) => void;
let server: Server | undefined;
const seen: { method: string; url: string; accept: string | undefined }[] = [];

async function serve(handler: Handler, host = '127.0.0.1'): Promise<URL> {
  server = createServer((request, response) => {
    seen.push({ method: request.method ?? '', url: request.url ?? '', accept: request.headers.accept });
    handler(request, response);
  });
  await new Promise<void>(resolve => server!.listen(0, host, resolve));
  const { port } = server.address() as AddressInfo;
  return new URL(host.includes(':') ? `http://[${host}]:${port}/` : `http://${host}:${port}/`);
}

afterEach(async () => {
  seen.length = 0;
  server?.closeAllConnections();
  await new Promise<void>(resolve => (server ? server.close(() => resolve()) : resolve()));
  server = undefined;
});

const json = (status: number, body: unknown): Handler => (_request, response) => {
  response.writeHead(status, { 'content-type': 'application/json' }).end(JSON.stringify(body));
};

describe('the ot-br-posix REST client', () => {
  it('reads the active dataset as hex, asking for text/plain', async () => {
    const url = await serve((_q, r) => r.writeHead(200, { 'content-type': 'text/plain' }).end(VALID_DATASET));
    expect(await createRestBorderRouterClient(url).activeDataset()).toEqual({ ok: true, value: VALID_DATASET });
    expect(seen[0]).toMatchObject({ method: 'GET', url: '/node/dataset/active', accept: 'text/plain' });
  });

  it('reports no active dataset on 204', async () => {
    const url = await serve((_q, r) => r.writeHead(204).end());
    expect(await createRestBorderRouterClient(url).activeDataset()).toEqual({ ok: true, value: undefined });
  });

  it.each([
    ['camelCase (current ot-br-posix)', { state: 'leader', networkName: 'Home', routerCount: 3, baId: 'AABB', extPanId: 'DEAD00BEEF00CAFE' }],
    ['PascalCase (older ot-br-posix)', { State: 'leader', NetworkName: 'Home', NumOfRouter: 3, BaId: 'AABB', ExtPanId: 'DEAD00BEEF00CAFE' }],
  ])('reads /node in %s', async (_spelling, body) => {
    const url = await serve(json(200, body));
    expect(await createRestBorderRouterClient(url).nodeState()).toEqual({
      ok: true,
      value: { role: 'leader', networkName: 'Home', routerCount: 3, borderAgentId: 'aabb', extendedPanId: 'dead00beef00cafe' },
    });
  });

  it('reads the border agent id', async () => {
    const url = await serve(json(200, 'A1B2C3D4E5F60718293A4B5C6D7E8F90'));
    expect(await createRestBorderRouterClient(url).borderAgentId()).toEqual({
      ok: true,
      value: 'a1b2c3d4e5f60718293a4b5c6d7e8f90',
    });
  });

  it('takes no extended PAN id from /node that is not 16 hex digits, and asks no other path', async () => {
    const url = await serve(json(200, { state: 'leader', extPanId: 'dead' }));
    const answer = await createRestBorderRouterClient(url).nodeState();
    expect(answer).toMatchObject({ ok: true, value: { role: 'leader' } });
    expect(answer.ok && answer.value).not.toHaveProperty('extendedPanId');
    expect(seen.map(entry => entry.url)).toEqual(['/node']);
  });

  it.each([
    [401, 'unauthorized'],
    [403, 'unauthorized'],
    [404, 'unexpected-response'],
    [500, 'unexpected-response'],
  ] as const)('maps HTTP %i to %s', async (status, failure) => {
    const url = await serve((_q, r) => r.writeHead(status).end());
    expect(await createRestBorderRouterClient(url).nodeState()).toEqual({ ok: false, failure });
  });

  it('calls a /node body it cannot read unexpected', async () => {
    const url = await serve((_q, r) => r.writeHead(200).end('<html>'));
    expect(await createRestBorderRouterClient(url).nodeState()).toEqual({ ok: false, failure: 'unexpected-response' });
  });

  it('gives up on a router that accepts the connection and never answers, and drops the connection', async () => {
    let drop: () => void = () => undefined;
    const dropped = new Promise<void>(resolve => (drop = resolve));
    const url = await serve((_request, response) => void response.on('close', drop));
    const result = await createRestBorderRouterClient(url, { timeoutMs: 200 }).nodeState();
    expect(result).toEqual({ ok: false, failure: 'unreachable' });
    await dropped;
  });

  it('calls a refused connection unreachable', async () => {
    const url = await serve(json(200, {}));
    await new Promise<void>(resolve => server!.close(() => resolve()));
    server = undefined;
    expect(await createRestBorderRouterClient(url).nodeState()).toEqual({ ok: false, failure: 'unreachable' });
  });

  it('keeps a path prefix given without a trailing slash', async () => {
    const base = await serve(json(200, { state: 'router' }));
    await createRestBorderRouterClient(new URL('otbr', base)).nodeState();
    expect(seen[0]!.url).toBe('/otbr/node');
  });

  it('keeps the path prefix of a base URL that carries a query or a fragment, and sends neither', async () => {
    const base = await serve(json(200, { state: 'router' }));
    await createRestBorderRouterClient(new URL('otbr?token=x#frag', base)).nodeState();
    expect(seen[0]!.url).toBe('/otbr/node');
  });

  it.skipIf(!hasIpv6Loopback)('reaches a router at an IPv6 literal', async () => {
    const url = await serve(json(200, { state: 'child' }), '::1');
    expect(await createRestBorderRouterClient(url).nodeState()).toMatchObject({ ok: true, value: { role: 'child' } });
  });

  it('only ever issues GET', async () => {
    const url = await serve((_q, r) => r.writeHead(200).end('"aa"'));
    const client = createRestBorderRouterClient(url);
    await client.activeDataset();
    await client.nodeState();
    await client.borderAgentId();
    expect(seen.map(entry => entry.method)).toEqual(['GET', 'GET', 'GET']);
  });

  it('does not follow a redirect, so a router cannot send the read to a host nobody configured', async () => {
    const url = await serve((request, response) => {
      response.writeHead(request.url === '/elsewhere' ? 200 : 302, { location: '/elsewhere' }).end(VALID_DATASET);
    });
    expect(await createRestBorderRouterClient(url).activeDataset()).toEqual({ ok: false, failure: 'unexpected-response' });
    expect(seen.map(entry => entry.url)).toEqual(['/node/dataset/active']);
  });

  it('refuses a body too large to be the router\'s', async () => {
    const url = await serve((_q, r) => void r.writeHead(200, { 'content-type': 'text/plain' }).end('a'.repeat(2_000_000)));
    expect(await createRestBorderRouterClient(url).activeDataset()).toEqual({ ok: false, failure: 'unexpected-response' });
  });

  it('reads a body that starts with a byte-order mark as the body without it', async () => {
    const url = await serve((_q, r) => void r.writeHead(200).end(`\uFEFF${JSON.stringify({ state: 'leader' })}`));
    expect(await createRestBorderRouterClient(url).nodeState()).toMatchObject({ ok: true, value: { role: 'leader' } });
  });
});
