import type { LogSink } from '../matter/environment.js';
import {
  BLE_PROXY_PROTOCOL_VERSION,
  decodeProxyFrame,
  encodeProxyFrame,
  type ProxyErrorReason,
  type ProxyFrame,
  type ProxyRadioState,
  type ProxyReplyResult,
  type ProxyRequest,
} from './proxyProtocol.js';

export interface ProxySocket {
  send(text: string): void;
  onMessage(listener: (text: string) => void): void;
  onClose(listener: (reason: string) => void): void;
  close(): void;
}

export type ProxyEvent = Extract<ProxyFrame, { kind: 'event' }>;

type DistributiveOmit<T, K extends PropertyKey> = T extends unknown ? Omit<T, K> : never;

export type ProxyRequestArgs = DistributiveOmit<ProxyRequest, 'kind' | 'requestId'>;

export class BleProxyRequestError extends Error {
  constructor(
    message: string,
    readonly reason: ProxyErrorReason,
  ) {
    super(message);
    this.name = 'BleProxyRequestError';
  }
}

export interface BleProxyLinkOptions {
  readonly socket: ProxySocket;
  readonly log: LogSink;
  readonly requestTimeoutMs?: number;
}

const DEFAULT_REQUEST_TIMEOUT_MS = 30_000;

interface Pending {
  readonly resolve: (result: ProxyReplyResult) => void;
  readonly reject: (error: Error) => void;
  readonly timer: ReturnType<typeof setTimeout>;
  readonly op: string;
}

export class BleProxyLink {
  readonly #socket: ProxySocket;
  readonly #log: LogSink;
  readonly #requestTimeoutMs: number;
  readonly #pending = new Map<number, Pending>();
  readonly #eventListeners = new Set<(event: ProxyEvent) => void>();
  readonly #closeListeners = new Set<(reason: string) => void>();
  #nextRequestId = 0;
  #closedReason: string | undefined;

  constructor(options: BleProxyLinkOptions) {
    this.#socket = options.socket;
    this.#log = options.log;
    this.#requestTimeoutMs = options.requestTimeoutMs ?? DEFAULT_REQUEST_TIMEOUT_MS;
    this.#socket.onMessage(text => this.#receive(text));
    this.#socket.onClose(reason => this.#endAll(reason));
  }

  async open(): Promise<{ readonly protocolVersion: number; readonly radioState: ProxyRadioState }> {
    const result = await this.request({ op: 'hello', protocolVersion: BLE_PROXY_PROTOCOL_VERSION }).catch(
      (error: unknown) => {
        this.#socket.close();
        throw error instanceof Error ? error : new Error(String(error));
      },
    );
    if (result.protocolVersion === undefined || result.radioState === undefined) {
      this.#socket.close();
      throw new Error('BLE proxy answered hello without a protocol version and a radio state');
    }
    if (result.protocolVersion !== BLE_PROXY_PROTOCOL_VERSION) {
      this.#socket.close();
      throw new Error(
        `BLE proxy speaks protocol version ${result.protocolVersion}, this adapter speaks ` +
          `${BLE_PROXY_PROTOCOL_VERSION} — refusing rather than guessing`,
      );
    }
    return { protocolVersion: result.protocolVersion, radioState: result.radioState };
  }

  request(args: ProxyRequestArgs, options: { readonly timeoutMs?: number } = {}): Promise<ProxyReplyResult> {
    if (this.#closedReason !== undefined) {
      return Promise.reject(new Error(`BLE proxy link is closed: ${this.#closedReason}`));
    }
    const requestId = this.#nextRequestId++;
    const frame = { kind: 'request', requestId, ...args } as ProxyRequest;

    const timeoutMs = options.timeoutMs ?? this.#requestTimeoutMs;

    return new Promise<ProxyReplyResult>((resolve, reject) => {
      const timer = setTimeout(() => {
        this.#pending.delete(requestId);
        reject(new Error(`BLE proxy request ${args.op} timed out after ${timeoutMs} ms`));
      }, timeoutMs);

      this.#pending.set(requestId, { resolve, reject, timer, op: args.op });
      try {
        this.#socket.send(encodeProxyFrame(frame));
      } catch (error) {
        clearTimeout(timer);
        this.#pending.delete(requestId);
        reject(error instanceof Error ? error : new Error(String(error)));
      }
    });
  }

  get closed(): boolean {
    return this.#closedReason !== undefined;
  }

  onEvent(listener: (event: ProxyEvent) => void): () => void {
    this.#eventListeners.add(listener);
    return () => this.#eventListeners.delete(listener);
  }

  onClosed(listener: (reason: string) => void): void {
    if (this.#closedReason !== undefined) {
      listener(this.#closedReason);
      return;
    }
    this.#closeListeners.add(listener);
  }

  async close(): Promise<void> {
    this.#endAll('closed by this adapter');
    this.#socket.close();
  }

  #receive(text: string): void {
    let frame: ProxyFrame;
    try {
      frame = decodeProxyFrame(text);
    } catch (error) {
      this.#log('warn', 'BLE proxy sent a frame this adapter could not decode — dropping it', {
        error: String(error),
      });
      return;
    }

    if (frame.kind === 'event') {
      this.#emit(frame);
      return;
    }
    if (frame.kind === 'request') {
      this.#log('warn', 'BLE proxy sent a request, which this end never serves — ignoring', { op: frame.op });
      return;
    }

    const pending = this.#pending.get(frame.requestId);
    if (pending === undefined) {
      this.#log('info', 'BLE proxy answered a request nobody is waiting on any more', {
        requestId: frame.requestId,
      });
      return;
    }
    this.#pending.delete(frame.requestId);
    clearTimeout(pending.timer);
    if (frame.kind === 'error') {
      pending.reject(new BleProxyRequestError(`BLE proxy refused ${pending.op}: ${frame.message}`, frame.reason));
      return;
    }
    pending.resolve(frame.result);
  }

  #emit(event: ProxyEvent): void {
    for (const listener of [...this.#eventListeners]) {
      try {
        listener(event);
      } catch (error) {
        this.#log('warn', 'a BLE proxy event listener threw — the other listeners still ran', {
          event: event.event,
          error: String(error),
        });
      }
    }
  }

  #endAll(reason: string): void {
    if (this.#closedReason !== undefined) return;
    this.#closedReason = reason;
    const pending = [...this.#pending.values()];
    this.#pending.clear();
    for (const entry of pending) {
      clearTimeout(entry.timer);
      entry.reject(new Error(`BLE proxy link ended while ${entry.op} was outstanding: ${reason}`));
    }
    for (const listener of [...this.#closeListeners]) {
      try {
        listener(reason);
      } catch (error) {
        this.#log('warn', 'a BLE proxy close listener threw — the others still ran', { error: String(error) });
      }
    }
    this.#closeListeners.clear();
  }
}
