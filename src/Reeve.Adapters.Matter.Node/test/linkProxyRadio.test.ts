import { describe, expect, it } from 'vitest';

import { BleProxyLink, type ProxySocket } from '../src/ble/BleProxyLink.js';
import { LinkProxyRadio } from '../src/ble/LinkProxyRadio.js';
import { RadioDisconnectedError } from '../src/ble/ProxyRadio.js';
import {
  decodeProxyFrame,
  encodeProxyFrame,
  type ProxyErrorReason,
  type ProxyFrame,
  type ProxyReplyResult,
  type ProxyRequest,
} from '../src/ble/proxyProtocol.js';

class ScriptedSocket implements ProxySocket {
  readonly sent: ProxyRequest[] = [];
  readonly answers = new Map<string, (request: ProxyRequest) => ProxyReplyResult | undefined>();
  readonly errors = new Map<string, { message: string; reason: ProxyErrorReason }>();
  #message: ((text: string) => void) | undefined;
  #close: ((reason: string) => void) | undefined;

  send(text: string): void {
    const frame = decodeProxyFrame(text) as ProxyRequest;
    this.sent.push(frame);
    const failure = this.errors.get(frame.op);
    if (failure !== undefined) {
      this.#reply({ kind: 'error', requestId: frame.requestId, ...failure });
      return;
    }
    const answer = this.answers.has(frame.op) ? this.answers.get(frame.op)!(frame) : {};
    if (answer === undefined) return;
    this.#reply({ kind: 'reply', requestId: frame.requestId, result: answer });
  }
  onMessage(listener: (text: string) => void): void {
    this.#message = listener;
  }
  onClose(listener: (reason: string) => void): void {
    this.#close = listener;
  }
  close(): void {
    this.#close?.('socket closed');
  }

  emit(frame: ProxyFrame): void {
    this.#message?.(encodeProxyFrame(frame));
  }
  end(reason = 'the proxy host went away'): void {
    this.#close?.(reason);
  }

  #reply(frame: ProxyFrame): void {
    queueMicrotask(() => this.#message?.(encodeProxyFrame(frame)));
  }
}

interface Line {
  level: string;
  message: string;
  fields?: Record<string, unknown>;
}

function rig(options: { requestTimeoutMs?: number; connectTimeoutMs?: number } = {}) {
  const socket = new ScriptedSocket();
  const lines: Line[] = [];
  const log = ((level: string, message: string, fields?: Record<string, unknown>) =>
    lines.push({ level, message, ...(fields ? { fields } : {}) })) as never;
  const link = new BleProxyLink({ socket, log, requestTimeoutMs: options.requestTimeoutMs ?? 2_000 });
  const radio = new LinkProxyRadio({
    link,
    log,
    initialState: 'poweredOn',
    ...(options.connectTimeoutMs === undefined ? {} : { connectTimeoutMs: options.connectTimeoutMs }),
  });
  return { socket, link, radio, lines };
}

const settled = () => new Promise(resolve => setTimeout(resolve, 0));

describe('a radio reached over the proxy protocol', () => {
  it('reports the ATT MTU the far side negotiated', async () => {
    const r = rig();
    r.socket.answers.set('connect', () => ({ attMtu: 247 }));

    expect(await r.radio.connect('aa:bb')).toBe(247);
  });

  it('reports zero when the far side does not know the ATT MTU, rather than guessing', async () => {
    const r = rig();
    r.socket.answers.set('connect', () => ({}));

    expect(await r.radio.connect('aa:bb')).toBe(0);
  });

  it('gives a connect its own long deadline, not the deadline every other request gets', async () => {
    const r = rig({ requestTimeoutMs: 60, connectTimeoutMs: 600 });
    r.socket.answers.set('connect', () => undefined);
    r.socket.answers.set('scan.start', () => undefined);

    await expect(r.radio.startScanning()).rejects.toThrow(/timed out after 60 ms/);

    const connecting = r.radio.connect('aa:bb');
    const outcome = await Promise.race([
      connecting.then(() => 'answered').catch(() => 'gave up'),
      new Promise(resolve => setTimeout(() => resolve('still waiting'), 200)),
    ]);
    expect(outcome).toBe('still waiting');
    await expect(connecting).rejects.toThrow(/timed out after 600 ms/);
  });
});

describe('the far side saying a peripheral is gone', () => {
  it('is believed, rather than re-derived from the words in the message', async () => {
    const r = rig();
    r.socket.errors.set('write', { message: 'peripheral aa:bb is not connected', reason: 'disconnected' });

    await expect(r.radio.write('aa:bb', 'fff6', '18ee2ef5', new Uint8Array([1]), true)).rejects.toBeInstanceOf(
      RadioDisconnectedError,
    );
  });

  it('is not read into a refusal that means something else', async () => {
    const r = rig();
    r.socket.errors.set('discover', { message: 'no such service', reason: 'notFound' });

    await expect(r.radio.discover('aa:bb', 'fff6')).rejects.not.toBeInstanceOf(RadioDisconnectedError);
  });

  it('is what a request outstanding when the link dies is reported as', async () => {
    const r = rig();
    r.socket.answers.set('write', () => undefined);
    const writing = r.radio.write('aa:bb', 'fff6', '18ee2ef5', new Uint8Array([1]), true);
    r.socket.end();

    await expect(writing).rejects.toBeInstanceOf(RadioDisconnectedError);
  });
});

describe('the link ending', () => {
  it('is reported as every held peripheral disconnecting', async () => {
    const r = rig();
    const gone: Array<[string, string]> = [];
    r.radio.onDisconnected((peripheral, reason) => gone.push([peripheral, reason]));
    await r.radio.connect('aa:bb');
    await r.radio.connect('cc:dd');

    r.socket.end('the proxy host rebooted');
    await settled();

    expect(gone.map(([peripheral]) => peripheral).sort()).toEqual(['aa:bb', 'cc:dd']);
    expect(gone[0]![1]).toMatch(/the proxy host rebooted/);
    expect(r.lines.some(line => line.level === 'warn' && /every open peripheral session is gone/.test(line.message))).toBe(
      true,
    );
  });

  it('does not report a peripheral that was already gone', async () => {
    const r = rig();
    const gone: string[] = [];
    r.radio.onDisconnected(peripheral => gone.push(peripheral));
    await r.radio.connect('aa:bb');
    await r.radio.connect('cc:dd');

    r.socket.emit({ kind: 'event', event: 'peripheralDisconnected', peripheral: 'aa:bb', reason: 'HCI 0x3e' });
    await r.radio.disconnect('cc:dd');
    r.socket.end();
    await settled();

    expect(gone).toEqual(['aa:bb']);
    expect(r.lines.some(line => /every open peripheral session is gone/.test(line.message))).toBe(false);
  });

  it('does not turn stopping the scan into a rejection nobody can catch', async () => {
    const r = rig();
    r.socket.end();

    await expect(r.radio.stopScanning()).resolves.toBeUndefined();
    expect(r.socket.sent.some(request => request.op === 'scan.stop')).toBe(false);
  });
});

describe('what the far side reports', () => {
  it('carries advertisements, notifications and the radio state through', async () => {
    const r = rig();
    const discovered: Array<[string, Uint8Array]> = [];
    const notified: Array<[string, string, Uint8Array]> = [];
    const states: string[] = [];
    r.radio.onDiscovered((peripheral, serviceData) => discovered.push([peripheral, serviceData]));
    r.radio.onNotify((peripheral, _service, characteristic, data) => notified.push([peripheral, characteristic, data]));
    r.radio.onStateChange(state => states.push(state));

    r.socket.emit({ kind: 'event', event: 'discovered', peripheral: 'aa:bb', serviceData: new Uint8Array([1, 2]) });
    r.socket.emit({
      kind: 'event',
      event: 'notify',
      peripheral: 'aa:bb',
      service: 'fff6',
      characteristic: '18ee2ef5',
      data: new Uint8Array([3, 4]),
    });
    r.socket.emit({ kind: 'event', event: 'radioState', state: 'poweredOff' });

    expect(discovered).toEqual([['aa:bb', new Uint8Array([1, 2])]]);
    expect(notified).toEqual([['aa:bb', '18ee2ef5', new Uint8Array([3, 4])]]);
    expect(states).toEqual(['poweredOff']);
    expect(r.radio.state).toBe('poweredOff');
  });

  it('answers a discover that found nothing with nothing, not with a failure', async () => {
    const r = rig();
    r.socket.answers.set('discover', () => ({}));

    expect(await r.radio.discover('aa:bb', 'fff6')).toEqual([]);
  });

  it('refuses a read that came back with no data, rather than inventing an empty value', async () => {
    const r = rig();
    r.socket.answers.set('read', () => ({}));

    await expect(r.radio.read('aa:bb', 'fff6', '64630238')).rejects.toThrow(/answered a read .* with no data/);
  });
});
