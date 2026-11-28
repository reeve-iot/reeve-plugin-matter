import type { LogSink } from '../matter/environment.js';
import type { ProxyRadio } from './ProxyRadio.js';
import {
  BLE_PROXY_PROTOCOL_VERSION,
  decodeProxyFrame,
  encodeProxyFrame,
  type ProxyErrorReason,
  type ProxyFrame,
  type ProxyReplyResult,
  type ProxyRequest,
} from './proxyProtocol.js';

export interface ProxyServerSocket {
  send(text: string): void;
  close(): void;
}

export interface BleProxyServerOptions {
  readonly radio: ProxyRadio;
  readonly socket: ProxyServerSocket;
  readonly log: LogSink;
}

export class BleProxyServer {
  readonly #radio: ProxyRadio;
  readonly #socket: ProxyServerSocket;
  readonly #log: LogSink;
  readonly #connected = new Set<string>();
  #greeted = false;
  #closed = false;

  constructor(options: BleProxyServerOptions) {
    this.#radio = options.radio;
    this.#socket = options.socket;
    this.#log = options.log;

    this.#radio.onStateChange(state => this.#emit({ kind: 'event', event: 'radioState', state }));
    this.#radio.onDiscovered((peripheral, serviceData) =>
      this.#emit({ kind: 'event', event: 'discovered', peripheral, serviceData }),
    );
    this.#radio.onDisconnected((peripheral, reason) => {
      this.#connected.delete(peripheral);
      this.#emit({ kind: 'event', event: 'peripheralDisconnected', peripheral, reason });
    });
    this.#radio.onNotify((peripheral, service, characteristic, data) =>
      this.#emit({ kind: 'event', event: 'notify', peripheral, service, characteristic, data }),
    );
  }

  async receive(text: string): Promise<void> {
    let frame: ProxyFrame;
    try {
      frame = decodeProxyFrame(text);
    } catch (error) {
      this.#log('warn', 'BLE proxy client sent a frame this proxy could not decode — dropping it', {
        error: String(error),
      });
      return;
    }
    if (frame.kind !== 'request') {
      this.#log('warn', 'BLE proxy client sent something other than a request — ignoring', { kind: frame.kind });
      return;
    }
    if (frame.op !== 'hello' && !this.#greeted) {
      this.#fail(frame.requestId, 'the first frame on a BLE proxy session must be hello', 'failed');
      return;
    }

    try {
      this.#reply(frame.requestId, await this.#serve(frame));
    } catch (error) {
      this.#fail(frame.requestId, describe(error), reasonFor(error));
    }
  }

  async #serve(frame: ProxyRequest): Promise<ProxyReplyResult> {
    switch (frame.op) {
      case 'hello':
        this.#greeted = true;
        if (frame.protocolVersion !== BLE_PROXY_PROTOCOL_VERSION) {
          this.#log('warn', 'BLE proxy client speaks a different protocol version', {
            client: frame.protocolVersion,
            proxy: BLE_PROXY_PROTOCOL_VERSION,
          });
        }
        return { protocolVersion: BLE_PROXY_PROTOCOL_VERSION, radioState: this.#radio.state };
      case 'scan.start':
        await this.#radio.startScanning();
        return {};
      case 'scan.stop':
        await this.#radio.stopScanning();
        return {};
      case 'connect': {
        const attMtu = await this.#radio.connect(frame.peripheral);
        if (this.#closed) {
          await this.#release(frame.peripheral);
          throw new Error(`the BLE proxy session ended while connecting to ${frame.peripheral}`);
        }
        this.#connected.add(frame.peripheral);
        return { attMtu };
      }
      case 'disconnect':
        this.#connected.delete(frame.peripheral);
        await this.#radio.disconnect(frame.peripheral);
        return {};
      case 'discover':
        return { characteristics: await this.#radio.discover(frame.peripheral, frame.service) };
      case 'read':
        return { data: await this.#radio.read(frame.peripheral, frame.service, frame.characteristic) };
      case 'write':
        await this.#radio.write(
          frame.peripheral,
          frame.service,
          frame.characteristic,
          frame.data,
          frame.withResponse,
        );
        return {};
      case 'subscribe':
        await this.#radio.subscribe(frame.peripheral, frame.service, frame.characteristic);
        return {};
      case 'unsubscribe':
        await this.#radio.unsubscribe(frame.peripheral, frame.service, frame.characteristic);
        return {};
    }
  }

  async close(): Promise<void> {
    if (this.#closed) return;
    this.#closed = true;
    const peripherals = [...this.#connected];
    this.#connected.clear();
    for (const peripheral of peripherals) await this.#release(peripheral);
    await this.#radio.stopScanning().catch(() => undefined);
    this.#socket.close();
  }

  async #release(peripheral: string): Promise<void> {
    await this.#radio.disconnect(peripheral).catch((error: unknown) => {
      this.#log('warn', 'a BLE peripheral could not be released when its proxy session ended', {
        peripheral,
        error: String(error),
      });
    });
  }

  #reply(requestId: number, result: ProxyReplyResult): void {
    this.#emit({ kind: 'reply', requestId, result });
  }

  #fail(requestId: number, message: string, reason: ProxyErrorReason): void {
    this.#emit({ kind: 'error', requestId, message, reason });
  }

  #emit(frame: ProxyFrame): void {
    if (this.#closed) return;
    try {
      this.#socket.send(encodeProxyFrame(frame));
    } catch (error) {
      this.#log('warn', 'a BLE proxy frame could not be sent to the client', { error: String(error) });
    }
  }
}

function describe(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

function reasonFor(error: unknown): ProxyErrorReason {
  const message = describe(error).toLowerCase();
  if (message.includes('disconnect') || message.includes('not connected')) return 'disconnected';
  if (message.includes('not found') || message.includes('no such') || message.includes('unknown peripheral')) {
    return 'notFound';
  }
  return 'failed';
}
