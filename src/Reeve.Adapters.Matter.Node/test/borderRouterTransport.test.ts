import { createServer, type IncomingMessage, type Server, type ServerResponse } from 'node:http';
import type { AddressInfo } from 'node:net';
import { afterEach, describe, expect, it } from 'vitest';

import { getOverNode, MAX_BODY_BYTES } from '../src/thread/borderRouterTransport.js';

type Handler = (request: IncomingMessage, response: ServerResponse) => void;
let server: Server | undefined;

async function serve(handler: Handler): Promise<URL> {
  server = createServer(handler);
  await new Promise<void>(resolve => server!.listen(0, '127.0.0.1', resolve));
  return new URL(`http://127.0.0.1:${(server.address() as AddressInfo).port}/`);
}

afterEach(async () => {
  server?.closeAllConnections();
  await new Promise<void>(resolve => (server ? server.close(() => resolve()) : resolve()));
  server = undefined;
});

const get = (url: URL, timeoutMs = 60_000) => getOverNode(url, { headers: {}, timeoutMs });

function holdOpen(first: Buffer | string): { handler: Handler; closed: Promise<void> } {
  let close: () => void = () => undefined;
  const closed = new Promise<void>(resolve => (close = resolve));
  return {
    closed,
    handler: (_request, response) => {
      response.on('close', close);
      response.writeHead(200).write(first);
    },
  };
}

describe('the border router transport', () => {
  it('answers a redirect as an unexpected response, not as the page it points to, and drops the connection', async () => {
    let close: () => void = () => undefined;
    const closed = new Promise<void>(resolve => (close = resolve));
    const url = await serve((_request, response) => {
      response.on('close', close);
      response.writeHead(302, { location: '/elsewhere' }).write('moved');
    });
    expect(await get(url)).toEqual({ ok: false, failure: 'unexpected-response' });
    await closed;
  });

  it('stops reading and drops the connection once the body passes the cap', async () => {
    const held = holdOpen(Buffer.alloc(MAX_BODY_BYTES + 1, 0x61));
    const url = await serve(held.handler);
    expect(await get(url)).toEqual({ ok: false, failure: 'unexpected-response' });
    await held.closed;
  });

  it('accepts a body of exactly the cap and refuses one byte more', async () => {
    const url = await serve((request, response) => {
      response.writeHead(200).end(Buffer.alloc(MAX_BODY_BYTES + (request.url === '/over' ? 1 : 0), 0x61));
    });
    const exact = await get(url);
    expect(exact.ok && exact.value.body.length).toBe(MAX_BODY_BYTES);
    expect(await get(new URL('over', url))).toEqual({ ok: false, failure: 'unexpected-response' });
  });

  it('gives up on a body that stalls part way, and drops the connection', async () => {
    const held = holdOpen('{"state":');
    const url = await serve(held.handler);
    expect(await get(url, 200)).toEqual({ ok: false, failure: 'unreachable' });
    await held.closed;
  });
});
