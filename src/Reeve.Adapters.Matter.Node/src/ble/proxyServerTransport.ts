/**
 * How `reeve-ble-proxy` serves: TLS unless the operator says otherwise. Plain `ws://` sends the shared secret, the GATT
 * stream of every commissioning and the advertisements the proxy hears in clear, so it is never the result of a missing
 * certificate: it takes `REEVE_BLE_PROXY_TRANSPORT=plain`.
 */

export const PROXY_TRANSPORTS = ['tls', 'plain'] as const;

export type ProxyServerTransport =
  | { readonly kind: 'tls'; readonly certificatePath: string; readonly keyPath: string }
  | { readonly kind: 'plain' };

export class ProxyTransportError extends Error {}

function setting(env: NodeJS.ProcessEnv, name: string): string | undefined {
  const value = env[name]?.trim();
  return value === undefined || value === '' ? undefined : value;
}

export function readProxyServerTransport(env: NodeJS.ProcessEnv): ProxyServerTransport {
  const raw = setting(env, 'REEVE_BLE_PROXY_TRANSPORT') ?? 'tls';
  const transport = PROXY_TRANSPORTS.find(value => value === raw.toLowerCase());
  if (transport === undefined) {
    throw new ProxyTransportError(`REEVE_BLE_PROXY_TRANSPORT must be one of ${PROXY_TRANSPORTS.join(', ')}, got "${raw}"`);
  }
  const certificatePath = setting(env, 'REEVE_BLE_PROXY_TLS_CERT');
  const keyPath = setting(env, 'REEVE_BLE_PROXY_TLS_KEY');

  if (transport === 'plain') {
    if (certificatePath !== undefined || keyPath !== undefined) {
      throw new ProxyTransportError(
        'REEVE_BLE_PROXY_TRANSPORT is plain but REEVE_BLE_PROXY_TLS_CERT or REEVE_BLE_PROXY_TLS_KEY is set; unset them ' +
          'to serve plain ws://, or drop REEVE_BLE_PROXY_TRANSPORT to serve TLS',
      );
    }
    return { kind: 'plain' };
  }

  if (certificatePath === undefined && keyPath === undefined) {
    throw new ProxyTransportError(
      'the BLE proxy serves TLS by default and REEVE_BLE_PROXY_TLS_CERT and REEVE_BLE_PROXY_TLS_KEY are not set; give it a ' +
        'certificate and key, or set REEVE_BLE_PROXY_TRANSPORT=plain to serve plain ws:// on a network you trust',
    );
  }
  if (certificatePath === undefined || keyPath === undefined) {
    throw new ProxyTransportError('REEVE_BLE_PROXY_TLS_CERT and REEVE_BLE_PROXY_TLS_KEY must be set together');
  }
  return { kind: 'tls', certificatePath, keyPath };
}
