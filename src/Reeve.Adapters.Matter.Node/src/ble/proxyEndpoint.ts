import { isIPv4 } from 'node:net';

export function isPlainRemoteEndpoint(endpoint: URL): boolean {
  return endpoint.protocol === 'ws:' && !isLoopbackHostname(endpoint.hostname);
}

function isLoopbackHostname(hostname: string): boolean {
  return hostname === 'localhost' || hostname === '[::1]' || (isIPv4(hostname) && hostname.startsWith('127.'));
}
