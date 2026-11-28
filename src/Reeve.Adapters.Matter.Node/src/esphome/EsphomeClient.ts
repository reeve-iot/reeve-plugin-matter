import { connect as tcpConnect, type Socket } from 'node:net';

import type { LogSink } from '../matter/environment.js';
import { reportEsphomeVersion } from './version.js';
import {
  NoiseTransport,
  PlaintextTransport,
  type ApiFrame,
  type ApiPeer,
  type ApiTransport,
} from './frames.js';
import {
  BluetoothProxyFeature,
  MessageType,
  decodeConnectResponse,
  decodeDeviceInfoResponse,
  decodeHelloResponse,
  describeBluetoothProxyFeatures,
  encodeConnectRequest,
  encodeEmpty,
  encodeHelloRequest,
  type DeviceInfoResponse,
  type HelloResponse,
} from './messages.js';

const CLIENT_INFO = 'Reeve Matter adapter';

const API_VERSION = { major: 1, minor: 10 } as const;

const CONNECT_TIMEOUT_MS = 15_000;
const HELLO_TIMEOUT_MS = 10_000;
const AUTHENTICATION_TIMEOUT_MS = 5_000;
const AUTHENTICATION_REMOVED_API_VERSION = { major: 1, minor: 14 } as const;
const DEVICE_INFO_TIMEOUT_MS = 5_000;
const KEEPALIVE_INTERVAL_MS = 30_000;
const KEEPALIVE_TIMEOUT_MS = 90_000;

export class EsphomeError extends Error {}

export interface EsphomeClientOptions {
  readonly host: string;
  readonly port: number;
  readonly encryptionKey?: Uint8Array | undefined;
  readonly log: LogSink;
  readonly openSocket?: (host: string, port: number) => Promise<EsphomeSocket>;
  readonly deviceInfoTimeoutMs?: number;
  readonly authenticationTimeoutMs?: number;
  readonly handshakeTimeoutMs?: number;
  readonly password?: string | undefined;
}

export interface EsphomeSocket {
  write(bytes: Uint8Array): void;
  onData(listener: (chunk: Uint8Array) => void): void;
  onClose(listener: (reason: string) => void): void;
  end(): void;
}

interface Waiter {
  readonly match: (frame: ApiFrame) => unknown;
  readonly resolve: (value: unknown) => void;
  readonly reject: (error: Error) => void;
  readonly timer: NodeJS.Timeout;
}

export class EsphomeClient {
  readonly #socket: EsphomeSocket;
  readonly #transport: ApiTransport;
  readonly #log: LogSink;
  readonly #waiters = new Set<Waiter>();
  readonly #listeners = new Set<(frame: ApiFrame) => void>();
  readonly #closeListeners = new Set<(reason: string) => void>();
  #keepalive: NodeJS.Timeout | undefined;
  #lastHeard = 0;
  #closedReason: string | undefined;
  #peer: ApiPeer = { name: '', macAddress: '' };

  private constructor(socket: EsphomeSocket, transport: ApiTransport, log: LogSink) {
    this.#socket = socket;
    this.#transport = transport;
    this.#log = log;
  }

  static async open(options: EsphomeClientOptions): Promise<EsphomeClient> {
    const socket = await (options.openSocket ?? openTcpSocket)(options.host, options.port);
    let client: EsphomeClient | undefined;
    try {
      const transport =
        options.encryptionKey === undefined
          ? new PlaintextTransport({ write: bytes => socket.write(bytes) })
          : new NoiseTransport({ psk: options.encryptionKey, write: bytes => socket.write(bytes) });

      client = new EsphomeClient(socket, transport, options.log);
      const ready = new Promise<ApiPeer>((resolve, reject) => {
        transport.onReady(peer => resolve(peer));
        socket.onClose(reason => reject(new EsphomeError(`the ESPHome device closed the connection: ${reason}`)));
      });

      socket.onData(chunk => client!.#receive(chunk));
      socket.onClose(reason => client!.#ended(reason));
      transport.start();

      const handshakeTimeoutMs = options.handshakeTimeoutMs ?? HELLO_TIMEOUT_MS;
      client.#peer = await withTimeout(ready, handshakeTimeoutMs, 'the ESPHome API handshake');
      const hello = await client.#hello(handshakeTimeoutMs);
      await client.#authenticate(hello, options.password ?? '', options.authenticationTimeoutMs ?? AUTHENTICATION_TIMEOUT_MS);
      options.log('info', 'connected to an ESPHome device', {
        host: options.host,
        device: hello.name || client.#peer.name,
        esphome: hello.serverInfo,
        apiVersion: `${hello.apiVersionMajor}.${hello.apiVersionMinor}`,
        encryption: options.encryptionKey === undefined ? 'NONE — this link is unauthenticated' : 'noise',
      });
      reportEsphomeVersion(hello.serverInfo, options.log);
      client.#startKeepalive();
      await client.#reportCapabilities(options.deviceInfoTimeoutMs ?? DEVICE_INFO_TIMEOUT_MS);
      return client;
    } catch (error) {
      if (client === undefined) socket.end();
      else await client.close().catch(() => undefined);
      throw error;
    }
  }

  get closed(): boolean {
    return this.#closedReason !== undefined;
  }

  get deviceName(): string {
    return this.#peer.name;
  }

  send(type: number, payload: Uint8Array): void {
    if (this.#closedReason !== undefined) {
      throw new EsphomeError(`the ESPHome connection is closed: ${this.#closedReason}`);
    }
    this.#transport.send(type, payload);
  }

  onFrame(listener: (frame: ApiFrame) => void): () => void {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  onClosed(listener: (reason: string) => void): void {
    if (this.#closedReason !== undefined) {
      listener(this.#closedReason);
      return;
    }
    this.#closeListeners.add(listener);
  }

  expect<T>(match: (frame: ApiFrame) => T | undefined, options: { timeoutMs: number; what: string }): Promise<T> {
    if (this.#closedReason !== undefined) {
      return Promise.reject(new EsphomeError(`the ESPHome connection is closed: ${this.#closedReason}`));
    }
    return new Promise<T>((resolve, reject) => {
      const timer = setTimeout(() => {
        this.#waiters.delete(waiter);
        reject(new EsphomeError(`${options.what} was not answered within ${options.timeoutMs} ms`));
      }, options.timeoutMs);
      const waiter: Waiter = {
        match: match as (frame: ApiFrame) => unknown,
        resolve: resolve as (value: unknown) => void,
        reject,
        timer,
      };
      this.#waiters.add(waiter);
    });
  }

  async close(): Promise<void> {
    if (this.#closedReason === undefined) {
      try {
        this.send(MessageType.DisconnectRequest, encodeEmpty());
      } catch {
      }
    }
    this.#ended('closed by this adapter');
    this.#socket.end();
  }

  async #reportCapabilities(timeoutMs: number): Promise<void> {
    let info: DeviceInfoResponse;
    try {
      const answered = this.expect(
        frame => (frame.type === MessageType.DeviceInfoResponse ? decodeDeviceInfoResponse(frame.payload) : undefined),
        { timeoutMs, what: "the ESPHome device's own description" },
      );
      this.send(MessageType.DeviceInfoRequest, encodeEmpty());
      info = await answered;
    } catch (error) {
      this.#log('warn', 'an ESPHome device did not report its capabilities — carrying on without them', {
        device: this.#peer.name,
        error: String(error),
      });
      return;
    }

    const features = describeBluetoothProxyFeatures(info.bluetoothProxyFeatureFlags);
    this.#log('info', 'the ESPHome device reported its bluetooth proxy', {
      device: info.name || this.#peer.name,
      esphome: info.esphomeVersion,
      bluetoothProxyFeatureFlags: info.bluetoothProxyFeatureFlags,
      features: features.length === 0 ? 'none' : features.join(', '),
    });

    if ((info.bluetoothProxyFeatureFlags & BluetoothProxyFeature.ActiveConnections) === 0) {
      this.#log(
        'warn',
        'this ESPHome board cannot make active BLE connections, so no device can be commissioned through it',
        {
          device: info.name || this.#peer.name,
          remedy: 'set `active: true` under `bluetooth_proxy:` in the board firmware and reflash',
          features: features.length === 0 ? 'none' : features.join(', '),
        },
      );
    }
  }

  async #hello(timeoutMs: number): Promise<HelloResponse> {
    const answered = this.expect(
      frame => (frame.type === MessageType.HelloResponse ? decodeHelloResponse(frame.payload) : undefined),
      { timeoutMs, what: 'the ESPHome hello' },
    );
    this.send(MessageType.HelloRequest, encodeHelloRequest(CLIENT_INFO, API_VERSION.major, API_VERSION.minor));
    return await answered;
  }

  async #authenticate(hello: HelloResponse, password: string, timeoutMs: number): Promise<void> {
    if (authenticationWasRemoved(hello)) return;

    const answered = this.expect(
      frame => (frame.type === MessageType.ConnectResponse ? decodeConnectResponse(frame.payload) : undefined),
      { timeoutMs, what: 'the ESPHome API authentication' },
    );
    this.send(MessageType.ConnectRequest, encodeConnectRequest(password));
    let response: { readonly invalidPassword: boolean };
    try {
      response = await answered;
    } catch (error) {
      if (this.closed) throw error;
      this.#log('warn', 'an ESPHome device did not answer the deprecated authentication — carrying on without it', {
        device: this.#peer.name,
        apiVersion: `${hello.apiVersionMajor}.${hello.apiVersionMinor}`,
        error: String(error),
      });
      return;
    }
    if (response.invalidPassword) {
      throw new EsphomeError('the ESPHome device rejected the api password');
    }
  }

  #receive(chunk: Uint8Array): void {
    this.#lastHeard = Date.now();
    let frames: readonly ApiFrame[];
    try {
      frames = this.#transport.receive(chunk);
    } catch (error) {
      this.#log('warn', 'the ESPHome connection could not be read and is being closed', { error: String(error) });
      this.#ended(String(error));
      this.#socket.end();
      return;
    }
    for (const frame of frames) {
      try {
        this.#dispatch(frame);
      } catch (error) {
        this.#log('warn', 'an ESPHome frame could not be handled and the connection is being closed', {
          type: frame.type,
          error: String(error),
        });
        this.#ended(String(error));
        this.#socket.end();
        return;
      }
    }
  }

  #dispatch(frame: ApiFrame): void {
    if (frame.type === MessageType.PingRequest) {
      this.send(MessageType.PingResponse, encodeEmpty());
      return;
    }
    if (frame.type === MessageType.DisconnectRequest) {
      this.send(MessageType.DisconnectResponse, encodeEmpty());
      this.#ended('the ESPHome device asked to disconnect');
      this.#socket.end();
      return;
    }

    for (const waiter of [...this.#waiters]) {
      let value: unknown;
      try {
        value = waiter.match(frame);
      } catch (error) {
        this.#log('warn', 'an ESPHome frame matcher threw — the frame was dropped for it alone', {
          type: frame.type,
          error: String(error),
        });
        continue;
      }
      if (value === undefined) continue;
      this.#waiters.delete(waiter);
      clearTimeout(waiter.timer);
      waiter.resolve(value);
      break;
    }
    for (const listener of [...this.#listeners]) {
      try {
        listener(frame);
      } catch (error) {
        this.#log('warn', 'an ESPHome frame listener threw — the others still ran', {
          type: frame.type,
          error: String(error),
        });
      }
    }
  }

  #startKeepalive(): void {
    this.#lastHeard = Date.now();
    this.#keepalive = setInterval(() => {
      if (Date.now() - this.#lastHeard > KEEPALIVE_TIMEOUT_MS) {
        this.#log('warn', 'an ESPHome device stopped answering — closing the connection', {
          device: this.#peer.name,
          silentForMs: Date.now() - this.#lastHeard,
        });
        this.#ended('the device stopped answering');
        this.#socket.end();
        return;
      }
      try {
        this.send(MessageType.PingRequest, encodeEmpty());
      } catch {
      }
    }, KEEPALIVE_INTERVAL_MS);
    this.#keepalive.unref();
  }

  #ended(reason: string): void {
    if (this.#closedReason !== undefined) return;
    this.#closedReason = reason;
    if (this.#keepalive !== undefined) clearInterval(this.#keepalive);
    const waiters = [...this.#waiters];
    this.#waiters.clear();
    for (const waiter of waiters) {
      clearTimeout(waiter.timer);
      waiter.reject(new EsphomeError(`the ESPHome connection ended while waiting: ${reason}`));
    }
    for (const listener of [...this.#closeListeners]) {
      try {
        listener(reason);
      } catch (error) {
        this.#log('warn', 'an ESPHome close listener threw — the others still ran', { error: String(error) });
      }
    }
    this.#closeListeners.clear();
  }
}

function authenticationWasRemoved(hello: HelloResponse): boolean {
  const { major, minor } = AUTHENTICATION_REMOVED_API_VERSION;
  if (hello.apiVersionMajor !== major) return hello.apiVersionMajor > major;
  return hello.apiVersionMinor >= minor;
}

function withTimeout<T>(promise: Promise<T>, timeoutMs: number, what: string): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const timer = setTimeout(() => reject(new EsphomeError(`${what} did not finish within ${timeoutMs} ms`)), timeoutMs);
    promise.then(
      value => {
        clearTimeout(timer);
        resolve(value);
      },
      error => {
        clearTimeout(timer);
        reject(error instanceof Error ? error : new Error(String(error)));
      },
    );
  });
}

function openTcpSocket(host: string, port: number): Promise<EsphomeSocket> {
  return new Promise<EsphomeSocket>((resolve, reject) => {
    const socket: Socket = tcpConnect({ host, port });
    socket.setNoDelay(true);
    const timer = setTimeout(() => {
      socket.destroy();
      reject(new EsphomeError(`the ESPHome device at ${host}:${port} did not accept a connection within ${CONNECT_TIMEOUT_MS} ms`));
    }, CONNECT_TIMEOUT_MS);

    socket.once('error', (error: Error) => {
      clearTimeout(timer);
      socket.destroy();
      reject(new EsphomeError(`the ESPHome device at ${host}:${port} could not be reached: ${error.message}`));
    });
    socket.once('connect', () => {
      clearTimeout(timer);
      socket.removeAllListeners('error');
      socket.on('error', () => undefined);
      resolve({
        write: bytes => void socket.write(bytes),
        onData: listener => socket.on('data', chunk => listener(Uint8Array.from(chunk as Buffer))),
        onClose: listener => {
          socket.on('error', error => listener(error.message));
          socket.on('close', () => listener('the socket closed'));
        },
        end: () => socket.destroy(),
      });
    });
  });
}
