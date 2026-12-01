import { describe, expect, it } from 'vitest';

import { ProxyTransportError, readProxyServerTransport } from '../src/ble/proxyServerTransport.js';

const CERT = { REEVE_BLE_PROXY_TLS_CERT: '/tls/cert.pem', REEVE_BLE_PROXY_TLS_KEY: '/tls/key.pem' };

describe('how reeve-ble-proxy serves', () => {
  it('serves TLS by default, from the certificate and key it is given', () => {
    expect(readProxyServerTransport(CERT)).toEqual({ kind: 'tls', certificatePath: '/tls/cert.pem', keyPath: '/tls/key.pem' });
  });

  it.each(['tls', 'TLS', ' tls '])('serves TLS when the transport is %j', transport => {
    expect(readProxyServerTransport({ ...CERT, REEVE_BLE_PROXY_TRANSPORT: transport }).kind).toBe('tls');
  });

  it.each([{}, { REEVE_BLE_PROXY_TRANSPORT: 'tls' }, { REEVE_BLE_PROXY_TLS_CERT: '', REEVE_BLE_PROXY_TLS_KEY: ' ' }])(
    'refuses to start without a certificate rather than falling back to plain ws:// (%j)',
    env => {
      expect(() => readProxyServerTransport(env)).toThrowError(ProxyTransportError);
      expect(() => readProxyServerTransport(env)).toThrowError(/REEVE_BLE_PROXY_TLS_CERT.*REEVE_BLE_PROXY_TRANSPORT=plain/);
    },
  );

  it.each([{ REEVE_BLE_PROXY_TLS_CERT: '/tls/cert.pem' }, { REEVE_BLE_PROXY_TLS_KEY: '/tls/key.pem' }])(
    'refuses half a TLS configuration (%j)',
    env => {
      expect(() => readProxyServerTransport(env)).toThrowError(/must be set together/);
    },
  );

  it.each(['plain', 'Plain'])('serves plain ws:// only when the transport says %j', transport => {
    expect(readProxyServerTransport({ REEVE_BLE_PROXY_TRANSPORT: transport })).toEqual({ kind: 'plain' });
  });

  it.each([{ REEVE_BLE_PROXY_TLS_CERT: '/tls/cert.pem' }, CERT])(
    'refuses plain together with a certificate, which would be two decisions at once (%j)',
    certificate => {
      expect(() => readProxyServerTransport({ REEVE_BLE_PROXY_TRANSPORT: 'plain', ...certificate })).toThrowError(
        /REEVE_BLE_PROXY_TRANSPORT is plain but/,
      );
    },
  );

  it.each(['false', 'off', 'ws', 'none', 'insecure'])('refuses a transport of %j rather than guessing', transport => {
    expect(() => readProxyServerTransport({ ...CERT, REEVE_BLE_PROXY_TRANSPORT: transport })).toThrowError(
      /REEVE_BLE_PROXY_TRANSPORT must be one of tls, plain/,
    );
  });
});
