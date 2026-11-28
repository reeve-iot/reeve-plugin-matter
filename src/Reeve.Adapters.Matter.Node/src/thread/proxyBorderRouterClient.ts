import { Agent } from 'node:https';

import type { BorderRouterClient, BorderRouterTransport } from './borderRouterClient.js';
import { DEFAULT_TIMEOUT_MS, getOverNode } from './borderRouterTransport.js';
import { classifyTlsFailure } from './httpsBorderRouterClient.js';
import { restClientOver, rootOf } from './restBorderRouterClient.js';
import type { ThreadLog } from './threadSource.js';

export const PROXY_TRANSPORT: BorderRouterTransport = 'proxy';

const REFUSED_HEADER_NAMES = new Set([
  'host', 'accept', 'content-length', 'transfer-encoding', 'connection', 'upgrade', 'te', 'keep-alive', 'proxy-connection',
]);
const TOKEN = /^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/;
const UNSENDABLE = /[^\t\x20-\x7e]/;

export function validateProxyHeader(name: string, value: string): void {
  if (!TOKEN.test(name)) throw new Error('threadBorderRouterProxyHeaderName is not a valid header name');
  if (REFUSED_HEADER_NAMES.has(name.toLowerCase())) {
    throw new Error('threadBorderRouterProxyHeaderName names a header the adapter sets itself or that changes message framing');
  }
  if (value === '') throw new Error('threadBorderRouterProxyHeaderValue is empty');
  if (UNSENDABLE.test(value)) {
    throw new Error('threadBorderRouterProxyHeaderValue holds a line break or another character a header cannot carry');
  }
}

export interface ProxyBorderRouterOptions {
  readonly headerName: string;
  readonly headerValue: string;
  readonly log: ThreadLog;
  readonly timeoutMs?: number;
}

export function createProxyBorderRouterClient(baseUrl: URL, options: ProxyBorderRouterOptions): BorderRouterClient {
  validateProxyHeader(options.headerName, options.headerValue);
  const timeoutMs = options.timeoutMs ?? DEFAULT_TIMEOUT_MS;
  const root = rootOf(baseUrl);
  const agent = baseUrl.protocol === 'https:' ? new Agent({ keepAlive: true, rejectUnauthorized: true }) : undefined;
  let lastTarget: string | undefined;
  const onRedirect = (location: string | undefined): void => {
    const target = redirectTarget(location, root);
    if (target === lastTarget) return;
    lastTarget = target;
    options.log('warn', 'the border router proxy answered with a redirect, which is not followed', { target });
  };

  return restClientOver(PROXY_TRANSPORT, async (path, accept) => {
    const answer = await getOverNode(new URL(path, root), {
      headers: { Accept: accept, [options.headerName]: options.headerValue },
      timeoutMs,
      classifyError: classifyTlsFailure,
      redirectFailure: 'unauthorized',
      onRedirect,
      ...(agent === undefined ? {} : { agent }),
    });
    if (answer.ok) lastTarget = undefined;
    return answer;
  });
}

function redirectTarget(location: string | undefined, base: string): string {
  if (location === undefined) return 'none';
  try {
    const target = new URL(location, base);
    return `${target.protocol}//${target.host}`;
  } catch {
    return 'unparseable';
  }
}
