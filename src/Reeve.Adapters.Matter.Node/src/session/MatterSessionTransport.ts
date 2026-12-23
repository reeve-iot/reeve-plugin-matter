import {
  SessionProtocol,
  type SessionEnvelope,
  type WorkloadClientTransport,
  type WorkloadClientTransportFactory,
} from '@reeve-iot/workload-client';

import { serializeDataEnvelope } from './dataEnvelopeJson.js';

export interface InterceptorReplyChannel {
  sendEnvelope(envelope: SessionEnvelope): Promise<void>;
}

export interface InboundInterceptor {
  intercept(envelope: SessionEnvelope, reply: InterceptorReplyChannel): boolean;

  onTransportEnded?(reason: string): void;
}

export function chainInterceptors(...interceptors: readonly InboundInterceptor[]): InboundInterceptor {
  return {
    intercept: (envelope, reply) => interceptors.some(interceptor => interceptor.intercept(envelope, reply)),
    onTransportEnded: reason => {
      for (const interceptor of interceptors) interceptor.onTransportEnded?.(reason);
    },
  };
}

class CapturingTransport implements WorkloadClientTransport, InterceptorReplyChannel {
  private closed = false;

  private readonly queue: (Uint8Array | null)[] = [];
  private waiter: (() => void) | undefined;
  private pumping = false;
  private readonly drainListeners = new Set<() => void>();
  private readonly hookedSignals = new WeakSet<AbortSignal>();

  constructor(
    private readonly inner: WorkloadClientTransport,
    private readonly interceptor: (() => InboundInterceptor | undefined) | undefined,
    private readonly onPumpError: ((error: unknown) => void) | undefined,
  ) {}

  get isOpen(): boolean {
    return !this.closed;
  }

  get bufferedAmount(): number {
    const inner = this.inner as WorkloadClientTransport & { bufferedAmount?: number; socket?: { bufferedAmount?: number } };
    return inner.bufferedAmount ?? inner.socket?.bufferedAmount ?? 0;
  }

  onDrain(listener: () => void): () => void {
    this.drainListeners.add(listener);
    const source = this.inner as WorkloadClientTransport & { onDrain?: (callback: () => void) => () => void };
    const unsubscribe = source.onDrain?.(listener);
    return () => {
      this.drainListeners.delete(listener);
      unsubscribe?.();
    };
  }

  async connect(signal: AbortSignal): Promise<void> {
    await this.inner.connect(signal);
    const socket = (this.inner as WorkloadClientTransport & { socket?: { _socket?: { on?: (event: string, cb: () => void) => void } } }).socket;
    socket?._socket?.on?.('drain', () => {
      for (const listener of this.drainListeners) listener();
    });
    this.startPump(signal);
  }

  send(utf8Frame: Uint8Array, signal: AbortSignal): Promise<void> {
    return this.inner.send(utf8Frame, signal);
  }

  sendEnvelope(envelope: SessionEnvelope): Promise<void> {
    return this.inner.send(SessionProtocol.serializeToUtf8Bytes(envelope), NEVER_ABORTS);
  }

  private startPump(signal: AbortSignal): void {
    if (this.pumping) {
      return;
    }
    this.pumping = true;
    void (async () => {
      try {
        for (;;) {
          const raw = await this.inner.receive(signal);
          if (raw === null) {
            this.interceptor?.()?.onTransportEnded?.('the transport closed');
            this.enqueue(null);
            return;
          }
          if (this.tryIntercept(raw)) {
            continue;
          }
          if (this.queue.length >= MAX_QUEUED_FRAMES) {
            this.onPumpError?.(
              new Error(`inbound queue exceeded ${MAX_QUEUED_FRAMES} frames; faulting the session`),
            );
            this.enqueue(null);
            return;
          }
          this.enqueue(raw);
        }
      } catch (error) {
        if (!signal.aborted) {
          this.onPumpError?.(error);
        }
        this.enqueue(null);
      } finally {
        this.pumping = false;
      }
    })();
  }

  private tryIntercept(raw: Uint8Array): boolean {
    const interceptor = this.interceptor?.();
    if (interceptor === undefined) {
      return false;
    }
    const parsed = SessionProtocol.parseBytes(raw);
    if (!parsed.isSuccess) {
      return false;
    }
    try {
      return interceptor.intercept(parsed.envelope, this);
    } catch (error) {
      this.onPumpError?.(error);
      return false;
    }
  }

  private enqueue(frame: Uint8Array | null): void {
    this.queue.push(frame);
    const waiter = this.waiter;
    if (waiter !== undefined) {
      this.waiter = undefined;
      waiter();
    }
  }

  private hookAbort(signal: AbortSignal): void {
    if (this.hookedSignals.has(signal)) {
      return;
    }
    this.hookedSignals.add(signal);
    const wake = (): void => {
      const waiter = this.waiter;
      if (waiter !== undefined) {
        this.waiter = undefined;
        waiter();
      }
    };
    if (signal.aborted) {
      wake();
    } else {
      signal.addEventListener('abort', wake, { once: true });
    }
  }

  async receive(signal: AbortSignal): Promise<Uint8Array | null> {
    this.hookAbort(signal);
    for (;;) {
      if (this.queue.length > 0) {
        return this.queue.shift() ?? null;
      }
      if (signal.aborted) {
        throw new Error('receive aborted');
      }
      await new Promise<void>(resolve => {
        this.waiter = resolve;
      });
    }
  }

  async close(code: number, reason: string): Promise<void> {
    this.closed = true;
    this.interceptor?.()?.onTransportEnded?.('the transport was closed');
    await this.inner.close(code, reason);
  }

  async dispose(): Promise<void> {
    this.closed = true;
    this.interceptor?.()?.onTransportEnded?.('the transport was disposed');
    await this.inner.dispose();
  }
}

const MAX_QUEUED_FRAMES = 1024;

export class CapturingTransportFactory implements WorkloadClientTransportFactory {
  private current: CapturingTransport | undefined;
  private established = false;
  private interceptor: InboundInterceptor | undefined;
  private readonly coalesced = new Map<string, { bytes: Uint8Array }>();
  private drainCleanup: (() => void) | undefined;

  constructor(
    private readonly inner: WorkloadClientTransportFactory,
    private readonly onEmitError?: (error: unknown) => void,
  ) {}

  setInboundInterceptor(interceptor: InboundInterceptor | undefined): void {
    this.interceptor = interceptor;
  }

  create(): WorkloadClientTransport {
    this.drainCleanup?.();
    this.drainCleanup = undefined;
    const transport = new CapturingTransport(
      this.inner.create(),
      () => this.interceptor,
      this.onEmitError,
    );
    this.current = transport;
    this.drainCleanup = transport.onDrain(() => this.flushCoalesced(transport));
    this.established = false;
    return transport;
  }

  markEstablished(): void {
    this.established = true;
    if (this.current !== undefined) this.flushCoalesced(this.current);
  }

  markLost(): void {
    this.established = false;
  }

  get isConnected(): boolean {
    return this.established && this.current?.isOpen === true;
  }

  async sendData(payload: unknown, dataKind: string): Promise<boolean> {
    const transport = this.current;
    if (transport === undefined || !this.isConnected) {
      return false;
    }
    try {
      const bytes = serializeDataEnvelope(SessionProtocol.createData(payload, dataKind));
      if (transport.bufferedAmount > MAX_BUFFERED_AMOUNT || this.coalesced.size > 0) {
        if (dataKind === 'matterSubscriptionKeepAlive' && transport.bufferedAmount > MAX_BUFFERED_AMOUNT) return true;
        const key = reportKey(payload, dataKind);
        if (key !== undefined) {
          this.coalesced.set(key, { bytes });
          return true;
        }
      }
      this.flushCoalesced(transport);
      await transport.send(bytes, NEVER_ABORTS);
      return true;
    } catch (error) {
      this.onEmitError?.(error);
      return false;
    }
  }

  private flushCoalesced(transport: CapturingTransport): void {
    if (this.coalesced.size === 0 || transport !== this.current || !this.isConnected || transport.bufferedAmount > MAX_BUFFERED_AMOUNT) return;
    const queued = [...this.coalesced.entries()];
    this.coalesced.clear();
    for (const [key, frame] of queued) {
      if (transport.bufferedAmount > MAX_BUFFERED_AMOUNT) {
        this.coalesced.set(key, frame);
        continue;
      }
      void transport.send(frame.bytes, NEVER_ABORTS).catch(error => {
        if (!this.coalesced.has(key)) this.coalesced.set(key, frame);
        this.onEmitError?.(error);
      });
    }
  }
}

export const MAX_BUFFERED_AMOUNT = 1024 * 1024;

function reportKey(payload: unknown, dataKind: string): string | undefined {
  if (dataKind !== 'matterClusterSubscribeEvent' || typeof payload !== 'object' || payload === null) return undefined;
  const report = payload as Record<string, unknown>;
  return [report.nodeId, report.endpointId, report.clusterId, report.attributeId].map(String).join(':');
}


const NEVER_ABORTS = new AbortController().signal;
