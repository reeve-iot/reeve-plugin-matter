import { request as httpRequest, type ClientRequest, type RequestOptions } from 'node:http';
import { request as httpsRequest } from 'node:https';

import type { BorderRouterFailure, BorderRouterResult } from './borderRouterClient.js';

type Failed = { readonly ok: false; readonly failure: BorderRouterFailure };
export type Answer = { readonly status: number; readonly body: string };

export type RestGet = (path: string, accept: string) => Promise<BorderRouterResult<Answer>>;

export const DEFAULT_TIMEOUT_MS = 5_000;
export const MAX_BODY_BYTES = 256 * 1024;

export const fail = (failure: BorderRouterFailure): Failed => ({ ok: false, failure });

export interface GetOptions {
  readonly headers: Record<string, string>;
  readonly timeoutMs: number;
  readonly agent?: RequestOptions['agent'];
  readonly classifyError?: (error: unknown) => BorderRouterFailure;
  readonly redirectFailure?: BorderRouterFailure;
  readonly onRedirect?: (location: string | undefined) => void;
}

export function getOverNode(url: URL, options: GetOptions): Promise<BorderRouterResult<Answer>> {
  return new Promise(resolve => {
    const send = url.protocol === 'https:' ? httpsRequest : httpRequest;
    let request: ClientRequest;
    try {
      request = send(url, {
        method: 'GET',
        headers: options.headers,
        signal: AbortSignal.timeout(options.timeoutMs),
        ...(options.agent === undefined ? {} : { agent: options.agent }),
      }, response => {
        const status = response.statusCode ?? 0;
        if (status >= 300 && status < 400) {
          options.onRedirect?.(response.headers.location);
          resolve(fail(options.redirectFailure ?? 'unexpected-response'));
          request.destroy();
          return;
        }
        const chunks: Buffer[] = [];
        let size = 0;
        response.on('data', (chunk: Buffer) => {
          size += chunk.length;
          if (size > MAX_BODY_BYTES) {
            resolve(fail('unexpected-response'));
            request.destroy();
          } else {
            chunks.push(chunk);
          }
        });
        response.on('error', () => resolve(fail('unreachable')));
        response.once('end', () => {
          resolve(status === 401 || status === 403
            ? fail('unauthorized')
            : { ok: true, value: { status, body: new TextDecoder().decode(Buffer.concat(chunks)) } });
        });
      });
    } catch {
      resolve(fail('unreachable'));
      return;
    }
    request.on('error', error => resolve(fail(options.classifyError?.(error) ?? 'unreachable')));
    request.end();
  });
}
