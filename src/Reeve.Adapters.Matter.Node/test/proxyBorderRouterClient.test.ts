import { createServer as createHttpServer, type IncomingMessage, type Server as HttpServer, type ServerResponse } from 'node:http';
import { createServer as createHttpsServer, type Server as HttpsServer } from 'node:https';
import { createServer as createNetServer, type AddressInfo, type Server as NetServer } from 'node:net';
import * as tls from 'node:tls';
import { afterEach, describe, expect, it } from 'vitest';

import { applyTrustedCaCertificates } from '@reeve-iot/workload-client';
import { createProxyBorderRouterClient } from '../src/thread/proxyBorderRouterClient.js';
import { createThreadSource, type ThreadLog } from '../src/thread/threadSource.js';
import { toThreadStatusPayload } from '../src/thread/threadHeartbeat.js';
import { VALID_DATASET } from './support/threadDatasets.js';
import { CA_PEM as CA, tlsFixture as pem } from './support/tlsFixtures.js';

const SECRET = 'Bearer s3cr3t-proxy-token';
const HEADER = 'X-Reeve-Auth';

type Handler = (request: IncomingMessage, response: ServerResponse) => void;
interface Seen { method: string; url: string; header: string | undefined; accept: string | undefined }

let server: HttpServer | HttpsServer | undefined;
let rawServer: NetServer | undefined;
const seen: Seen[] = [];

function record(handler: Handler): Handler {
  return (request, response) => {
    seen.push({ method: request.method ?? '', url: request.url ?? '', header: request.headers[HEADER.toLowerCase()] as string | undefined, accept: request.headers.accept });
    handler(request, response);
  };
}

async function serveHttp(handler: Handler): Promise<URL> {
  const http = createHttpServer(record(handler));
  server = http;
  await new Promise<void>(resolve => http.listen(0, '127.0.0.1', resolve));
  return new URL(`http://127.0.0.1:${(http.address() as AddressInfo).port}/`);
}

async function serveHttps(handler: Handler, identity = 'server'): Promise<URL> {
  const https = createHttpsServer({ cert: pem(`${identity}.pem`), key: pem(`${identity}.key`) }, record(handler));
  server = https;
  await new Promise<void>(resolve => https.listen(0, '127.0.0.1', resolve));
  return new URL(`https://localhost:${(https.address() as AddressInfo).port}/`);
}

async function serveRaw(): Promise<{ url: URL; requests: string[] }> {
  const requests: string[] = [];
  const raw = createNetServer(socket => {
    socket.on('data', chunk => {
      requests.push(chunk.toString('latin1'));
      socket.end('HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 4\r\nConnection: close\r\n\r\n"aa"');
    });
  });
  rawServer = raw;
  await new Promise<void>(resolve => raw.listen(0, '127.0.0.1', resolve));
  return { url: new URL(`http://127.0.0.1:${(raw.address() as AddressInfo).port}/`), requests };
}

const savedCaEnv = process.env.REEVE_TRUSTED_CA_CERTIFICATES;
const defaultCaCertificates = tls.getCACertificates('default');

async function stop(): Promise<void> {
  server?.closeAllConnections();
  await new Promise<void>(resolve => (server ? server.close(() => resolve()) : resolve()));
  server = undefined;
  await new Promise<void>(resolve => (rawServer ? rawServer.close(() => resolve()) : resolve()));
  rawServer = undefined;
}

afterEach(async () => {
  seen.length = 0;
  await stop();
  if (savedCaEnv === undefined) delete process.env.REEVE_TRUSTED_CA_CERTIFICATES;
  else process.env.REEVE_TRUSTED_CA_CERTIFICATES = savedCaEnv;
  tls.setDefaultCACertificates(defaultCaCertificates);
});

function trustFixtureCa(): void {
  process.env.REEVE_TRUSTED_CA_CERTIFICATES = CA;
  applyTrustedCaCertificates();
}

function recorder() {
  const lines: { level: string; message: string; fields?: Record<string, unknown> }[] = [];
  const log: ThreadLog = (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) });
  return { lines, log };
}

const answer = (status: number, body: string, headers: Record<string, string> = {}): Handler => (_request, response) => {
  response.writeHead(status, { 'content-type': 'text/plain', ...headers }).end(body);
};

const gate = (): Handler => (request, response) => {
  if (request.headers[HEADER.toLowerCase()] !== SECRET) return void response.writeHead(401).end('no');
  const body = request.url?.endsWith('/node/ba-id') ? '"A1B2"'
    : request.url?.endsWith('/node/dataset/active') ? VALID_DATASET
      : JSON.stringify({ state: 'Leader', networkName: 'Home', routerCount: 2 });
  response.writeHead(200, { 'content-type': 'text/plain' }).end(body);
};

const proxyClient = (url: URL, log: ThreadLog = recorder().log) =>
  createProxyBorderRouterClient(url, { headerName: HEADER, headerValue: SECRET, log });

describe('the proxy header the adapter refuses to send', () => {
  const build = (headerName: string, headerValue: string) => () =>
    createProxyBorderRouterClient(new URL('http://proxy.test/'), { headerName, headerValue, log: recorder().log });

  it.each(['Authorization', 'X-Api-Key', 'x-lowercase', 'Header123', 'A.b_c~d'])('accepts the name %s', name => {
    expect(build(name, 'v')).not.toThrow();
  });

  it.each([
    'Host', 'accept', 'Content-Length', 'Transfer-Encoding', 'CONNECTION', 'Upgrade', 'TE', 'Keep-Alive', 'Proxy-Connection',
  ])('refuses the header %s, which the client sets itself or which changes framing', name => {
    expect(build(name, 'v')).toThrow(/threadBorderRouterProxyHeaderName/);
  });

  it.each(['', 'two words', 'a:b', 'a/b', 'a\nb', 'naïve', '(x)'])('refuses %j as a name, not being an RFC 9110 token', name => {
    expect(build(name, 'v')).toThrow(/threadBorderRouterProxyHeaderName/);
  });

  it.each([
    ['empty', ''], ['a trailing newline', 'Bearer t\n'], ['a carriage return', 'a\rb'], ['a NUL', 'a\x00b'],
    ['another control character', 'a\x01b'], ['a vertical tab', 'a\x0bb'], ['a unit separator', 'a\x1fb'], ['DEL', 'a\x7fb'],
    ['a C1 control', 'a\x85b'], ['a Latin-1 letter', 'caf\u00e9'], ['a character above Latin-1', 'a€b'],
  ])('refuses a value with %s, naming the parameter and not quoting the value', (_label, value) => {
    let message = '';
    try { build(HEADER, value)(); } catch (err) { message = (err as Error).message; }
    expect(message).toMatch(/threadBorderRouterProxyHeaderValue/);
    if (value !== '') expect(message).not.toContain(value);
  });

  it('accepts a value with a tab or with leading and trailing spaces, and writes the spaces to the wire untrimmed', async () => {
    expect(build(HEADER, 'a\tb')).not.toThrow();
    const raw = await serveRaw();
    await createProxyBorderRouterClient(raw.url, { headerName: HEADER, headerValue: ' padded ', log: recorder().log }).borderAgentId();
    expect(raw.requests.join('')).toContain(`${HEADER}:  padded \r\n`);
  });
});

describe('the proxy border router client over http', () => {
  it('reads the node, the dataset and the border agent id when the proxy lets the header through', async () => {
    const client = proxyClient(await serveHttp(gate()));
    expect(client.transport).toBe('proxy');
    expect(await client.nodeState()).toEqual({ ok: true, value: { role: 'leader', networkName: 'Home', routerCount: 2 } });
    expect(await client.activeDataset()).toEqual({ ok: true, value: VALID_DATASET });
    expect(await client.borderAgentId()).toEqual({ ok: true, value: 'a1b2' });
  });

  it('sends the header on every GET, under the path prefix, and nothing but GET', async () => {
    const base = await serveHttp(gate());
    const client = proxyClient(new URL('otbr?x=1#f', base));
    await client.nodeState();
    await client.activeDataset();
    await client.borderAgentId();
    expect(seen.map(entry => [entry.method, entry.url, entry.header])).toEqual([
      ['GET', '/otbr/node', SECRET],
      ['GET', '/otbr/node/dataset/active', SECRET],
      ['GET', '/otbr/node/ba-id', SECRET],
    ]);
    expect(seen.every(entry => entry.accept !== undefined)).toBe(true);
  });

  it.each([401, 403])('maps %i to unauthorized', async status => {
    const client = proxyClient(await serveHttp(answer(status, 'no')));
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
    expect(await client.activeDataset()).toEqual({ ok: false, failure: 'unauthorized' });
  });

  it.each([301, 302, 303, 307, 308])('maps a %i to unauthorized, logs only the target scheme and host, and does not follow it', async status => {
    const { lines, log } = recorder();
    const url = await serveHttp((request, response) => {
      response.writeHead(request.url === '/signin' ? 200 : status, { location: 'https://idp.example.net/signin?next=%2Fnode&state=abc123' }).end(VALID_DATASET);
    });
    expect(await proxyClient(url, log).activeDataset()).toEqual({ ok: false, failure: 'unauthorized' });
    expect(seen.map(entry => entry.url)).toEqual(['/node/dataset/active']);
    const logged = JSON.stringify(lines);
    expect(lines).toEqual([expect.objectContaining({ level: 'warn', fields: { target: 'https://idp.example.net' } })]);
    expect(logged).not.toContain('signin');
    expect(logged).not.toContain('abc123');
    expect(logged).not.toContain(SECRET);
  });

  it('logs a redirect that has no usable Location without failing', async () => {
    const { lines, log } = recorder();
    const url = await serveHttp(answer(302, ''));
    expect(await proxyClient(url, log).nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
    expect(lines).toEqual([expect.objectContaining({ fields: { target: 'none' } })]);
  });

  it('logs a redirect once while its target stays the same, and again when the target changes', async () => {
    const { lines, log } = recorder();
    let location = 'https://idp.example.net/signin?rd=1';
    const client = proxyClient(await serveHttp((_request, response) => response.writeHead(302, { location }).end()), log);
    for (let poll = 0; poll < 3; poll++) await client.nodeState();
    expect(lines).toHaveLength(1);
    location = 'https://other.example.net/signin';
    await client.nodeState();
    await client.nodeState();
    expect(lines.map(line => line.fields)).toEqual([{ target: 'https://idp.example.net' }, { target: 'https://other.example.net' }]);
  });

  it('logs the same redirect target again after the proxy has answered normally in between', async () => {
    const { lines, log } = recorder();
    let redirect = true;
    const client = proxyClient(await serveHttp((_request, response) => {
      if (redirect) response.writeHead(302, { location: 'https://idp.example.net/signin' }).end();
      else response.writeHead(200).end(VALID_DATASET);
    }), log);
    await client.activeDataset();
    redirect = false;
    expect(await client.activeDataset()).toEqual({ ok: true, value: VALID_DATASET });
    redirect = true;
    await client.activeDataset();
    expect(lines.map(line => line.fields)).toEqual([{ target: 'https://idp.example.net' }, { target: 'https://idp.example.net' }]);
  });

  it('calls a 200 that is a sign-in page, not the router, unexpected', async () => {
    const client = proxyClient(await serveHttp(answer(200, '<html>sign in</html>')));
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unexpected-response' });
    expect(await client.activeDataset()).toEqual({ ok: false, failure: 'unexpected-response' });
  });

  it('calls a refused connection unreachable', async () => {
    const url = await serveHttp(answer(200, ''));
    await stop();
    expect(await proxyClient(url).nodeState()).toEqual({ ok: false, failure: 'unreachable' });
  });
});

describe('the proxy border router client over https', () => {
  it('sends the header and reads when the certificate chains to a CA on the host list', async () => {
    trustFixtureCa();
    const client = proxyClient(await serveHttps(gate()));
    expect(await client.activeDataset()).toEqual({ ok: true, value: VALID_DATASET });
    expect(seen.map(entry => entry.header)).toEqual([SECRET]);
  });

  it('calls a certificate no trusted CA signed untrusted, and sends nothing', async () => {
    const client = proxyClient(await serveHttps(gate()));
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'untrusted' });
    expect(seen).toEqual([]);
  });

  it('calls a certificate for another host name untrusted even though its CA is trusted', async () => {
    trustFixtureCa();
    const client = proxyClient(await serveHttps(gate(), 'wrong-host'));
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'untrusted' });
    expect(seen).toEqual([]);
  });

  it('maps a 403 and a redirect over https as it does over http', async () => {
    trustFixtureCa();
    const denied = proxyClient(await serveHttps(answer(403, 'no')));
    expect(await denied.nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
    await stop();
    const redirected = proxyClient(await serveHttps(answer(302, '', { location: '/signin' })));
    expect(await redirected.nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
  });
});

describe('the proxy Thread source', () => {
  const setting = (proxyUrl: string, proxyHeaderValue = SECRET, proxyHeaderName = HEADER) =>
    ({ kind: 'borderRouterProxy', proxyUrl, proxyHeaderName, proxyHeaderValue }) as const;

  it('is online through the proxy, and reads the dataset with the border agent id', async () => {
    const url = await serveHttp(gate());
    const source = createThreadSource(setting(url.href), recorder());
    expect(source.kind).toBe('border-router');
    expect(await source.status()).toMatchObject({ source: 'border-router', transport: 'proxy', isOnline: true, role: 'leader' });
    expect(await source.readDataset()).toEqual({ kind: 'dataset', operationalDatasetTlv: VALID_DATASET, borderAgentId: 'a1b2' });
  });

  it('builds its client through the createClient seam, handing it the header', async () => {
    let handed: { url: string; header: unknown } | undefined;
    const stub = { transport: 'proxy', nodeState: async () => ({ ok: true, value: { role: 'leader' } }), activeDataset: async () => ({ ok: true, value: VALID_DATASET }), borderAgentId: async () => ({ ok: true, value: 'a1b2' }) };
    const source = createThreadSource(setting('http://proxy.test:8081/'), {
      log: recorder().log,
      createClient: (url, proxy) => ((handed = { url: url.href, header: proxy }), stub as never),
    });
    expect(await source.readDataset()).toEqual({ kind: 'dataset', operationalDatasetTlv: VALID_DATASET, borderAgentId: 'a1b2' });
    expect(handed).toEqual({ url: 'http://proxy.test:8081/', header: { headerName: HEADER, headerValue: SECRET } });
  });

  it.each([
    ['a 401', answer(401, 'no')],
    ['a 403', answer(403, 'no')],
    ['a redirect to sign in', answer(302, '', { location: 'https://idp.example.net/signin' })],
  ])('words %s as the proxy not accepting the header', async (_label, handler) => {
    const source = createThreadSource(setting((await serveHttp(handler)).href), recorder());
    const expected = 'border router proxy did not accept the header (refused, or redirected to sign in)';
    expect(await source.status()).toEqual({ source: 'border-router', transport: 'proxy', isOnline: false, error: expected });
    expect(await source.readDataset()).toEqual({ kind: 'unavailable', reason: expected });
  });

  it('reports an untrusted proxy certificate with its reason, so the plugin can raise it in Repair', async () => {
    const source = createThreadSource(setting((await serveHttps(gate())).href), recorder());
    expect(await source.status()).toEqual({
      source: 'border-router', transport: 'proxy', isOnline: false,
      error: 'border router certificate not trusted', errorReason: 'untrusted',
    });
  });

  it.each([
    ['an empty address', '', SECRET, HEADER, 'border router proxy URL is not set'],
    ['an address without a scheme', 'proxy.example.net:8081', SECRET, HEADER, 'border router proxy URL is not valid'],
    ['an address that is not http or https', 'ftp://proxy.test', SECRET, HEADER, 'unsupported border router URL scheme: ftp'],
    ['a refused header name', 'http://proxy.test', SECRET, 'Host', 'threadBorderRouterProxyHeaderName names a header the adapter sets itself or that changes message framing'],
    ['an empty header value', 'http://proxy.test', '', HEADER, 'threadBorderRouterProxyHeaderValue is empty'],
    ['a header value with a trailing newline', 'http://proxy.test', `${SECRET}\n`, HEADER, 'threadBorderRouterProxyHeaderValue holds a line break or another character a header cannot carry'],
  ])('is a broken source, not a crash, for %s', async (_label, url, value, name, error) => {
    const source = createThreadSource(setting(url, value, name), recorder());
    expect(await source.status()).toEqual({ source: 'border-router', isOnline: false, error });
    expect(await source.readDataset()).toEqual({ kind: 'unavailable', reason: error });
  });

  it('never lets the header value into a log, the heartbeat, a dataset answer or an error', async () => {
    const { lines, log } = recorder();
    const everything: unknown[] = [];
    const targets: Handler[] = [
      gate(),
      answer(401, SECRET),
      answer(302, '', { location: `https://idp.example.net/signin?token=${encodeURIComponent(SECRET)}` }),
      answer(200, SECRET),
    ];
    for (const handler of targets) {
      const url = await serveHttp(handler);
      const source = createThreadSource(setting(url.href), { log });
      const heartbeat = await source.status();
      everything.push(heartbeat, toThreadStatusPayload(heartbeat, '2026-01-01T00:00:00.000Z'), await source.readDataset());
      await stop();
    }
    const down = createThreadSource(setting('http://127.0.0.1:1/'), { log });
    everything.push(await down.status());
    for (const bad of ['', `${SECRET}\n`]) {
      const broken = createThreadSource(setting('http://proxy.test', bad), { log });
      everything.push(await broken.status(), await broken.readDataset());
    }
    const untrusted = createThreadSource(setting((await serveHttps(gate())).href), { log });
    everything.push(await untrusted.status());

    const serialized = JSON.stringify([everything, lines]).replaceAll(JSON.stringify(SECRET).slice(1, -1), '<<LEAK>>');
    expect(serialized).not.toContain('<<LEAK>>');
    expect(serialized).not.toContain('s3cr3t');
  });
});
