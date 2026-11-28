import { afterEach, describe, expect, it, vi } from 'vitest';

import { BleProxyLink, type ProxySocket } from '../src/ble/BleProxyLink.js';
import { BLE_PROXY_PROTOCOL_VERSION, encodeProxyFrame, type ProxyFrame } from '../src/ble/proxyProtocol.js';

interface Sent {
  readonly requestId: number;
  readonly op: string;
  readonly [field: string]: unknown;
}

class FakeSocket implements ProxySocket {
  readonly sent: Sent[] = [];
  closed = false;
  #message: ((text: string) => void) | undefined;
  #close: ((reason: string) => void) | undefined;

  send(text: string): void {
    if (this.closed) throw new Error('socket is closed');
    this.sent.push(JSON.parse(text) as Sent);
  }
  onMessage(listener: (text: string) => void): void {
    this.#message = listener;
  }
  onClose(listener: (reason: string) => void): void {
    this.#close = listener;
  }
  close(): void {
    this.closed = true;
  }

  deliver(frame: ProxyFrame): void {
    this.#message?.(encodeProxyFrame(frame));
  }
  deliverRaw(text: string): void {
    this.#message?.(text);
  }
  drop(reason = 'peer went away'): void {
    this.closed = true;
    this.#close?.(reason);
  }
}

interface Harness {
  readonly socket: FakeSocket;
  readonly link: BleProxyLink;
  readonly lines: { level: string; message: string; fields?: Record<string, unknown> }[];
}

function harness(options: { requestTimeoutMs?: number } = {}): Harness {
  const socket = new FakeSocket();
  const lines: Harness['lines'] = [];
  const link = new BleProxyLink({
    socket,
    log: (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) }),
    ...(options.requestTimeoutMs === undefined ? {} : { requestTimeoutMs: options.requestTimeoutMs }),
  });
  return { socket, link, lines };
}

function completeHello(h: Harness, protocolVersion = BLE_PROXY_PROTOCOL_VERSION): void {
  h.socket.deliver({ kind: 'reply', requestId: 0, result: { protocolVersion, radioState: 'poweredOn' } });
}

afterEach(() => {
  vi.useRealTimers();
});

describe('BleProxyLink opening', () => {
  it('says hello first, and says which protocol version it speaks', async () => {
    const h = harness();
    const opened = h.link.open();

    expect(h.socket.sent).toEqual([
      { requestId: 0, op: 'hello', protocolVersion: BLE_PROXY_PROTOCOL_VERSION },
    ]);

    h.socket.deliver({
      kind: 'reply',
      requestId: 0,
      result: { protocolVersion: BLE_PROXY_PROTOCOL_VERSION, radioState: 'poweredOn' },
    });
    await expect(opened).resolves.toMatchObject({ radioState: 'poweredOn' });
  });

  it('refuses a far side that speaks a different protocol version', async () => {
    const h = harness();
    const opened = h.link.open();
    h.socket.deliver({
      kind: 'reply',
      requestId: 0,
      result: { protocolVersion: BLE_PROXY_PROTOCOL_VERSION + 1, radioState: 'poweredOn' },
    });

    await expect(opened).rejects.toThrow(/protocol version/i);
    expect(h.socket.closed).toBe(true);
  });

  it('gives up on a far side that accepts the socket and never answers hello', async () => {
    vi.useFakeTimers();
    const h = harness({ requestTimeoutMs: 5_000 });
    const opened = h.link.open();
    const settled = opened.catch((error: Error) => error.message);

    await vi.advanceTimersByTimeAsync(5_000);
    expect(await settled).toMatch(/timed out/i);
    expect(h.socket.closed).toBe(true);
  });
});

describe('BleProxyLink correlation', () => {
  it('resolves each request with its own reply, whatever order they arrive in', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);

    const first = h.link.request({ op: 'connect', peripheral: 'aa' });
    const second = h.link.request({ op: 'connect', peripheral: 'bb' });
    const [firstId, secondId] = h.socket.sent.slice(1).map(frame => frame.requestId);

    h.socket.deliver({ kind: 'reply', requestId: secondId!, result: { attMtu: 200 } });
    h.socket.deliver({ kind: 'reply', requestId: firstId!, result: { attMtu: 100 } });

    expect(await first).toEqual({ attMtu: 100 });
    expect(await second).toEqual({ attMtu: 200 });
  });

  it('never reuses a request id inside one connection', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);

    for (let index = 0; index < 5; index++) void h.link.request({ op: 'scan.start' });

    const ids = h.socket.sent.map(frame => frame.requestId);
    expect(new Set(ids).size).toBe(ids.length);
  });

  it('rejects a request the far side answered with an error, keeping the reason', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);

    const pending = h.link.request({ op: 'connect', peripheral: 'aa' });
    const id = h.socket.sent.at(-1)!.requestId;
    h.socket.deliver({ kind: 'error', requestId: id, message: 'no such peripheral', reason: 'notFound' });

    await expect(pending).rejects.toMatchObject({ message: /no such peripheral/, reason: 'notFound' });
  });

  it('gives up on a request whose reply never comes', async () => {
    vi.useFakeTimers();
    const h = harness({ requestTimeoutMs: 30_000 });
    void h.link.open();
    completeHello(h);

    const pending = h.link.request({ op: 'connect', peripheral: 'aa' });
    const settled = pending.catch((error: Error) => error.message);
    await vi.advanceTimersByTimeAsync(30_000);

    expect(await settled).toMatch(/timed out/i);
  });

  it('honours a per-request deadline over the default, because connecting is not reading', async () => {
    vi.useFakeTimers();
    const h = harness({ requestTimeoutMs: 1_000 });
    void h.link.open();
    completeHello(h);

    const pending = h.link.request({ op: 'connect', peripheral: 'aa' }, { timeoutMs: 60_000 });
    const settled = pending.then(() => 'resolved').catch((error: Error) => error.message);

    await vi.advanceTimersByTimeAsync(30_000);
    h.socket.deliver({ kind: 'reply', requestId: h.socket.sent.at(-1)!.requestId, result: { attMtu: 247 } });
    expect(await settled).toBe('resolved');
  });

  it('stops the deadline timer when the reply arrives, so timers cannot accumulate per request', async () => {
    vi.useFakeTimers();
    const h = harness({ requestTimeoutMs: 1_000 });
    void h.link.open();
    completeHello(h);
    expect(vi.getTimerCount()).toBe(0);

    for (let index = 0; index < 20; index++) {
      const pending = h.link.request({ op: 'scan.start' });
      h.socket.deliver({ kind: 'reply', requestId: h.socket.sent.at(-1)!.requestId, result: {} });
      await expect(pending).resolves.toEqual({});
    }

    expect(vi.getTimerCount()).toBe(0);
  });
});

describe('BleProxyLink events', () => {
  it('hands every event to the listener', async () => {
    const h = harness();
    const seen: ProxyFrame[] = [];
    h.link.onEvent(event => seen.push(event));
    void h.link.open();
    completeHello(h);

    h.socket.deliver({ kind: 'event', event: 'discovered', peripheral: 'aa', serviceData: new Uint8Array(8) });
    h.socket.deliver({ kind: 'event', event: 'radioState', state: 'poweredOn' });

    expect(seen.map(event => (event.kind === 'event' ? event.event : '?'))).toEqual(['discovered', 'radioState']);
  });

  it('survives a listener that throws, because one bad handler must not take the radio', async () => {
    const h = harness();
    h.link.onEvent(() => {
      throw new Error('handler is broken');
    });
    const seen: string[] = [];
    h.link.onEvent(event => seen.push(event.kind === 'event' ? event.event : '?'));
    void h.link.open();
    completeHello(h);

    h.socket.deliver({ kind: 'event', event: 'radioState', state: 'poweredOn' });

    expect(seen).toEqual(['radioState']);
    expect(h.lines.some(line => line.level === 'warn' && /listener/i.test(line.message))).toBe(true);
  });
});

describe('BleProxyLink when things go wrong', () => {
  it('drops a frame it cannot decode and keeps the link, rather than failing the radio over one packet', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);

    h.socket.deliverRaw('{"event":"somethingNewerThanUs"}');

    expect(h.socket.closed).toBe(false);
    expect(h.lines.some(line => line.level === 'warn' && /frame/i.test(line.message))).toBe(true);

    const pending = h.link.request({ op: 'scan.start' });
    h.socket.deliver({ kind: 'reply', requestId: h.socket.sent.at(-1)!.requestId, result: {} });
    await expect(pending).resolves.toEqual({});
  });

  it('ignores a reply for a request nobody is waiting on', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);

    expect(() => h.socket.deliver({ kind: 'reply', requestId: 4242, result: {} })).not.toThrow();
    expect(h.socket.closed).toBe(false);
  });

  it('fails every pending request at once when the socket drops', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);

    const first = h.link.request({ op: 'connect', peripheral: 'aa' });
    const second = h.link.request({ op: 'scan.start' });
    h.socket.drop('proxy host rebooted');

    await expect(first).rejects.toThrow(/proxy host rebooted/);
    await expect(second).rejects.toThrow(/proxy host rebooted/);
  });

  it('refuses a new request once the link is closed, instead of hanging until a deadline', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);
    h.socket.drop();

    await expect(h.link.request({ op: 'scan.start' })).rejects.toThrow(/closed/i);
  });

  it('reports a send that throws as a failed request, not as a rejection nobody catches', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);
    h.socket.closed = true;

    await expect(h.link.request({ op: 'scan.start' })).rejects.toThrow(/socket is closed/);
  });

  it('tells its close listeners, so a session holding timers can stop them', async () => {
    const h = harness();
    const reasons: string[] = [];
    h.link.onClosed(reason => reasons.push(reason));
    void h.link.open();
    completeHello(h);

    h.socket.drop('proxy host rebooted');

    expect(reasons).toEqual(['proxy host rebooted']);
  });

  it('tells a listener that arrives after the link has already ended', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);
    h.socket.drop('gone');

    const reasons: string[] = [];
    h.link.onClosed(reason => reasons.push(reason));

    expect(reasons).toEqual(['gone']);
  });

  it('closes the socket exactly once however many times it is asked', async () => {
    const h = harness();
    void h.link.open();
    completeHello(h);

    await h.link.close();
    await h.link.close();

    expect(h.socket.closed).toBe(true);
  });
});
