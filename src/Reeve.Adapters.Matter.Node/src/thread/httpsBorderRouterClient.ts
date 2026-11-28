import { Agent } from 'node:https';

import type { BorderRouterClient, BorderRouterFailure, BorderRouterTransport } from './borderRouterClient.js';
import { DEFAULT_TIMEOUT_MS, getOverNode } from './borderRouterTransport.js';
import { restClientOver, rootOf } from './restBorderRouterClient.js';

export const HTTPS_TRANSPORT: BorderRouterTransport = 'https';

const CERTIFICATE_PROBLEMS = new Set([
  'DEPTH_ZERO_SELF_SIGNED_CERT',
  'SELF_SIGNED_CERT_IN_CHAIN',
  'UNABLE_TO_VERIFY_LEAF_SIGNATURE',
  'UNABLE_TO_GET_ISSUER_CERT',
  'UNABLE_TO_GET_ISSUER_CERT_LOCALLY',
  'CERT_HAS_EXPIRED',
  'CERT_NOT_YET_VALID',
  'CERT_UNTRUSTED',
  'CERT_REJECTED',
  'CERT_REVOKED',
  'CERT_SIGNATURE_FAILURE',
  'CERT_CHAIN_TOO_LONG',
  'CA_KEY_TOO_SMALL',
  'CA_MD_TOO_WEAK',
  'EE_KEY_TOO_SMALL',
  'UNABLE_TO_DECRYPT_CERT_SIGNATURE',
  'UNABLE_TO_DECODE_ISSUER_PUBLIC_KEY',
  'ERR_TLS_CERT_ALTNAME_FORMAT',
  'INVALID_CA',
  'INVALID_PURPOSE',
  'HOSTNAME_MISMATCH',
  'ERR_TLS_CERT_ALTNAME_INVALID',
]);

export function classifyTlsFailure(error: unknown): BorderRouterFailure {
  const code = typeof error === 'object' && error !== null ? (error as { code?: unknown }).code : undefined;
  return typeof code === 'string' && CERTIFICATE_PROBLEMS.has(code) ? 'untrusted' : 'unreachable';
}

export interface HttpsBorderRouterOptions {
  readonly timeoutMs?: number;
}

export function createHttpsBorderRouterClient(baseUrl: URL, options: HttpsBorderRouterOptions = {}): BorderRouterClient {
  const timeoutMs = options.timeoutMs ?? DEFAULT_TIMEOUT_MS;
  const root = rootOf(baseUrl);
  const agent = new Agent({ keepAlive: true, rejectUnauthorized: true });

  return restClientOver(HTTPS_TRANSPORT, (path, accept) => {
    const headers: Record<string, string> = { Accept: accept };
    return getOverNode(new URL(path, root), { headers, timeoutMs, agent, classifyError: classifyTlsFailure });
  });
}
