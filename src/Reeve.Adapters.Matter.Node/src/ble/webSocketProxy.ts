import { createServer as createTlsServer } from 'node:https';
import { createServer as createHttpServer, type IncomingMessage, type Server } from 'node:http';
import { WebSocket, WebSocketServer, type RawData } from 'ws';

import type { LogSink } from '../matter/environment.js';
import type { ProxySocket } from './BleProxyLink.js';
import { BleProxyServer, type ProxyServerSocket } from './BleProxyServer.js';
import type { ProxyRadio } from './ProxyRadio.js';
import { proxyTokenMatches, tokenFromAuthorization } from './proxyAuth.js';

export interface ConnectBleProxyOptions {
  readonly endpoint: string;
  readonly token: string;
  readonly log: LogSink;
  readonly handshakeTimeoutMs?: number;
  readonly heartbeatIntervalMs?: number;
}

const DEFAULT_HANDSHAKE_TIMEOUT_MS = 10_000;

const HEARTBEAT_INTERVAL_MS = 10_000;

/**
 * The largest WebSocket message either side accepts. Proxy messages carry one GATT read, write or notification (at
 * most 512 bytes, base64 in JSON) or one advertisement, so this leaves plenty of room while keeping a peer from making
 * the other side buffer and parse the `ws` default of 100 MiB.
 */
export const MAX_PROXY_MESSAGE_BYTES = 1024 * 1024;

/**
 * How long the proxy waits for a client's TLS handshake and request headers before dropping the socket. There is no cap
 * on the number of sockets: a global cap would let anyone on the LAN hold every slot and lock the adapter out without
 * ever presenting a token, so stalled sockets are dropped by time instead.
 */
const PROXY_HEADERS_TIMEOUT_MS = 10_000;


function keepAlive(socket: WebSocket, intervalMs: number, onSilent: () => void): void {
  let answered = true;
  const timer = setInterval(() => {
    if (!answered) {
      onSilent();
      socket.terminate();
      return;
    }
    answered = false;
    socket.ping();
  }, intervalMs);
  timer.unref();
  socket.on('pong', () => (answered = true));
  socket.once('close', () => clearInterval(timer));
}

export async function connectBleProxy(options: ConnectBleProxyOptions): Promise<ProxySocket> {
  const socket = new WebSocket(options.endpoint, {
    headers: { Authorization: `Bearer ${options.token}` },
    // Explicit, so that NODE_TLS_REJECT_UNAUTHORIZED=0 in the environment cannot turn certificate checks off: Node only
    // reads that variable when the option is left out. A private CA belongs in Tls__TrustedCaCertificates instead.
    rejectUnauthorized: true,
    handshakeTimeout: options.handshakeTimeoutMs ?? DEFAULT_HANDSHAKE_TIMEOUT_MS,
    maxPayload: MAX_PROXY_MESSAGE_BYTES,
  });

  await new Promise<void>((resolve, reject) => {
    const settle = (error?: Error): void => {
      socket.removeAllListeners('open');
      socket.removeAllListeners('error');
      socket.removeAllListeners('unexpected-response');
      if (error === undefined) resolve();
      else reject(error);
    };
    socket.once('open', () => settle());
    socket.once('error', error => settle(error));
    socket.once('unexpected-response', (_request, response) => {
      settle(
        new Error(
          response.statusCode === 401
            ? `the BLE proxy at ${options.endpoint} rejected this adapter's token`
            : `the BLE proxy at ${options.endpoint} answered the upgrade with HTTP ${response.statusCode}`,
        ),
      );
    });
  });

  keepAlive(socket, options.heartbeatIntervalMs ?? HEARTBEAT_INTERVAL_MS, () =>
    options.log('warn', 'the BLE proxy stopped answering — dropping the link so it can be dialled again', {
      endpoint: options.endpoint,
    }),
  );
  return webSocketAsProxySocket(socket, options.log);
}

function webSocketAsProxySocket(socket: WebSocket, log: LogSink): ProxySocket {
  return {
    send(text) {
      socket.send(text);
    },
    onMessage(listener) {
      socket.on('message', data => {
        if (typeof data === 'string' || Buffer.isBuffer(data)) {
          listener(data.toString('utf8'));
          return;
        }
        log('warn', 'BLE proxy sent a frame that is not text — ignoring it');
      });
    },
    onClose(listener) {
      socket.once('close', (code, reason) => {
        const detail = reason.length > 0 ? `: ${reason.toString()}` : '';
        listener(`the BLE proxy socket closed (${code}${detail})`);
      });
      socket.once('error', error => listener(`the BLE proxy socket failed: ${String(error)}`));
    },
    close() {
      socket.close();
    },
  };
}

export interface ServeBleProxyOptions {
  readonly radio: ProxyRadio;
  readonly token: string;
  readonly log: LogSink;
  readonly host?: string;
  readonly port: number;
  readonly tls?: { readonly certificate: string; readonly key: string };
  readonly heartbeatIntervalMs?: number;
}

export interface BleProxyService {
  readonly port: number;
  close(): Promise<void>;
}

export async function serveBleProxy(options: ServeBleProxyOptions): Promise<BleProxyService> {
  const http: Server =
    options.tls === undefined
      ? createHttpServer()
      : (createTlsServer({
          cert: options.tls.certificate,
          key: options.tls.key,
          handshakeTimeout: PROXY_HEADERS_TIMEOUT_MS,
        }) as unknown as Server);

  http.headersTimeout = PROXY_HEADERS_TIMEOUT_MS;
  http.requestTimeout = PROXY_HEADERS_TIMEOUT_MS;
  // Only WebSocket upgrades are served. Without a request listener a plain HTTP request would be left open forever
  // once its headers arrived, so a client could hold sockets without ever presenting a token.
  http.on('request', (_request, response) => {
    response.writeHead(426, { Connection: 'close', Upgrade: 'websocket' });
    response.end();
  });

  const sockets = new WebSocketServer({ noServer: true, maxPayload: MAX_PROXY_MESSAGE_BYTES });
  let session: { server: BleProxyServer; socket: WebSocket } | undefined;

  http.on('upgrade', (request: IncomingMessage, socket, head) => {
    if (!proxyTokenMatches(tokenFromAuthorization(request.headers.authorization), options.token)) {
      options.log('warn', 'a BLE proxy client presented a token this proxy does not accept', {
        from: request.socket.remoteAddress ?? 'unknown',
      });
      socket.write('HTTP/1.1 401 Unauthorized\r\nConnection: close\r\n\r\n');
      socket.destroy();
      return;
    }
    if (session !== undefined) {
      options.log('warn', 'a second BLE proxy client was refused — there is only one radio', {
        from: request.socket.remoteAddress ?? 'unknown',
      });
      socket.write('HTTP/1.1 409 Conflict\r\nConnection: close\r\n\r\n');
      socket.destroy();
      return;
    }

    sockets.handleUpgrade(request, socket, head, ws => {
      const wsSocket: ProxyServerSocket = {
        send: text => ws.send(text),
        close: () => ws.close(),
      };
      const server = new BleProxyServer({ radio: options.radio, socket: wsSocket, log: options.log });
      session = { server, socket: ws };
      options.log('info', 'a BLE proxy client took the radio', {
        from: request.socket.remoteAddress ?? 'unknown',
      });

      ws.on('message', data => {
        void server.receive(rawText(data));
      });
      ws.once('close', () => {
        session = undefined;
        void server.close();
        options.log('info', 'the BLE proxy client went away and its peripherals were released');
      });
      ws.once('error', error => options.log('warn', 'a BLE proxy client socket failed', { error: String(error) }));
      keepAlive(ws, options.heartbeatIntervalMs ?? HEARTBEAT_INTERVAL_MS, () =>
        options.log('warn', 'a BLE proxy client stopped answering — releasing the radio it was holding', {
          from: request.socket.remoteAddress ?? 'unknown',
        }),
      );
    });
  });

  await new Promise<void>((resolve, reject) => {
    http.once('error', reject);
    http.listen(options.port, options.host ?? '0.0.0.0', () => {
      http.removeListener('error', reject);
      resolve();
    });
  });

  const address = http.address();
  return {
    port: typeof address === 'object' && address !== null ? address.port : options.port,
    close: async () => {
      await session?.server.close();
      session?.socket.terminate();
      sockets.close();
      await new Promise<void>(resolve => http.close(() => resolve()));
    },
  };
}

function rawText(data: RawData): string {
  if (Buffer.isBuffer(data)) return data.toString('utf8');
  if (Array.isArray(data)) return Buffer.concat(data).toString('utf8');
  return Buffer.from(data).toString('utf8');
}
