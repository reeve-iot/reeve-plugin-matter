import { describe, expect, it } from 'vitest';

import { BleProxyServer, type ProxyServerSocket } from '../src/ble/BleProxyServer.js';
import type { ProxyRadio } from '../src/ble/ProxyRadio.js';
import {
  BLE_PROXY_PROTOCOL_VERSION,
  decodeProxyFrame,
  encodeProxyFrame,
  type ProxyFrame,
  type ProxyRadioState,
  type ProxyRequest,
} from '../src/ble/proxyProtocol.js';

type RequestArgs = ProxyRequest extends infer T ? (T extends ProxyRequest ? Omit<T, 'kind'> : never) : never;

const ADDRESS = 'aa:bb:cc:dd:ee:ff';
const SERVICE = 'fff6';
const CHARACTERISTIC = '18ee2ef5-263d-4559-959f-4f9c429f9d11';

class RecordingRadio implements ProxyRadio {
  state: ProxyRadioState = 'poweredOn';
  readonly calls: string[] = [];
  readonly connected: string[] = [];
  failures = new Map<string, string>();

  #stateChange: ((state: ProxyRadioState) => void) | undefined;
  #discovered: ((peripheral: string, serviceData: Uint8Array) => void) | undefined;
  #disconnected: ((peripheral: string, reason: string) => void) | undefined;
  #notify: ((peripheral: string, service: string, characteristic: string, data: Uint8Array) => void) | undefined;

  onStateChange(listener: (state: ProxyRadioState) => void): void {
    this.#stateChange = listener;
  }
  onDiscovered(listener: (peripheral: string, serviceData: Uint8Array) => void): void {
    this.#discovered = listener;
  }
  onDisconnected(listener: (peripheral: string, reason: string) => void): void {
    this.#disconnected = listener;
  }
  onNotify(
    listener: (peripheral: string, service: string, characteristic: string, data: Uint8Array) => void,
  ): void {
    this.#notify = listener;
  }

  #record(call: string): void {
    this.calls.push(call);
    const failure = this.failures.get(call.split(' ')[0]!);
    if (failure !== undefined) throw new Error(failure);
  }

  async startScanning(): Promise<void> {
    this.#record('startScanning');
  }
  async stopScanning(): Promise<void> {
    this.#record('stopScanning');
  }
  async connect(peripheral: string): Promise<number> {
    this.#record(`connect ${peripheral}`);
    this.connected.push(peripheral);
    return 247;
  }
  async disconnect(peripheral: string): Promise<void> {
    this.#record(`disconnect ${peripheral}`);
    const at = this.connected.indexOf(peripheral);
    if (at >= 0) this.connected.splice(at, 1);
  }
  async discover(peripheral: string, service: string): Promise<readonly string[]> {
    this.#record(`discover ${peripheral} ${service}`);
    return [CHARACTERISTIC];
  }
  async read(peripheral: string, _service: string, characteristic: string): Promise<Uint8Array> {
    this.#record(`read ${peripheral} ${characteristic}`);
    return new Uint8Array([0xab, 0xcd]);
  }
  async write(
    peripheral: string,
    _service: string,
    _characteristic: string,
    data: Uint8Array,
    withResponse: boolean,
  ): Promise<void> {
    this.#record(`write ${peripheral} ${data.length} ${withResponse}`);
  }
  async subscribe(peripheral: string, _service: string, characteristic: string): Promise<void> {
    this.#record(`subscribe ${peripheral} ${characteristic}`);
  }
  async unsubscribe(peripheral: string, _service: string, characteristic: string): Promise<void> {
    this.#record(`unsubscribe ${peripheral} ${characteristic}`);
  }

  announce(state: ProxyRadioState): void {
    this.state = state;
    this.#stateChange?.(state);
  }
  discovers(peripheral: string, serviceData: Uint8Array): void {
    this.#discovered?.(peripheral, serviceData);
  }
  drops(peripheral: string, reason: string): void {
    this.#disconnected?.(peripheral, reason);
  }
  notifies(peripheral: string, data: Uint8Array): void {
    this.#notify?.(peripheral, SERVICE, CHARACTERISTIC, data);
  }
}

class RecordingSocket implements ProxyServerSocket {
  readonly frames: ProxyFrame[] = [];
  closed = false;
  broken = false;

  send(text: string): void {
    if (this.broken) throw new Error('socket is gone');
    this.frames.push(decodeProxyFrame(text));
  }
  close(): void {
    this.closed = true;
  }
}

interface Rig {
  readonly radio: RecordingRadio;
  readonly socket: RecordingSocket;
  readonly server: BleProxyServer;
  readonly lines: { level: string; message: string }[];
  request(request: RequestArgs): Promise<void>;
}

function rig(): Rig {
  const radio = new RecordingRadio();
  const socket = new RecordingSocket();
  const lines: { level: string; message: string }[] = [];
  const server = new BleProxyServer({
    radio,
    socket,
    log: (level, message) => lines.push({ level, message }),
  });
  return {
    radio,
    socket,
    server,
    lines,
    request: request => server.receive(encodeProxyFrame({ kind: 'request', ...request } as ProxyFrame)),
  };
}

async function greeted(): Promise<Rig> {
  const r = rig();
  await r.request({ requestId: 0, op: 'hello', protocolVersion: BLE_PROXY_PROTOCOL_VERSION });
  return r;
}

const lastResult = (r: Rig) => {
  const frame = r.socket.frames.at(-1);
  return frame?.kind === 'reply' ? frame.result : undefined;
};
const lastError = (r: Rig) => {
  const frame = r.socket.frames.at(-1);
  return frame?.kind === 'error' ? frame : undefined;
};

describe('BleProxyServer greeting', () => {
  it('answers hello with what it speaks and what its radio is doing', async () => {
    const r = rig();
    r.radio.state = 'poweredOff';
    await r.request({ requestId: 0, op: 'hello', protocolVersion: BLE_PROXY_PROTOCOL_VERSION });

    expect(lastResult(r)).toEqual({
      protocolVersion: BLE_PROXY_PROTOCOL_VERSION,
      radioState: 'poweredOff',
    });
  });

  it('refuses every op until it has been greeted', async () => {
    const r = rig();
    await r.request({ requestId: 1, op: 'connect', peripheral: ADDRESS });

    expect(lastError(r)?.message).toMatch(/must be hello/);
    expect(r.radio.calls).toEqual([]);
  });

  it('answers a client on another protocol version rather than hanging up on it', async () => {
    const r = rig();
    await r.request({ requestId: 0, op: 'hello', protocolVersion: BLE_PROXY_PROTOCOL_VERSION + 5 });

    expect(lastResult(r)).toMatchObject({ protocolVersion: BLE_PROXY_PROTOCOL_VERSION });
    expect(r.socket.closed).toBe(false);
    expect(r.lines.some(line => line.level === 'warn' && /protocol version/.test(line.message))).toBe(true);
  });
});

describe('BleProxyServer serving GATT', () => {
  it('maps every op onto the radio and answers with what it returned', async () => {
    const r = await greeted();

    await r.request({ requestId: 1, op: 'scan.start' });
    await r.request({ requestId: 2, op: 'connect', peripheral: ADDRESS });
    expect(lastResult(r)).toEqual({ attMtu: 247 });

    await r.request({ requestId: 3, op: 'discover', peripheral: ADDRESS, service: SERVICE });
    expect(lastResult(r)).toEqual({ characteristics: [CHARACTERISTIC] });

    await r.request({ requestId: 4, op: 'read', peripheral: ADDRESS, service: SERVICE, characteristic: CHARACTERISTIC });
    expect(lastResult(r)).toEqual({ data: new Uint8Array([0xab, 0xcd]) });

    await r.request({
      requestId: 5,
      op: 'write',
      peripheral: ADDRESS,
      service: SERVICE,
      characteristic: CHARACTERISTIC,
      data: new Uint8Array([1, 2, 3]),
      withResponse: true,
    });
    await r.request({ requestId: 6, op: 'subscribe', peripheral: ADDRESS, service: SERVICE, characteristic: CHARACTERISTIC });
    await r.request({ requestId: 7, op: 'unsubscribe', peripheral: ADDRESS, service: SERVICE, characteristic: CHARACTERISTIC });
    await r.request({ requestId: 8, op: 'scan.stop' });

    expect(r.radio.calls).toEqual([
      'startScanning',
      `connect ${ADDRESS}`,
      `discover ${ADDRESS} ${SERVICE}`,
      `read ${ADDRESS} ${CHARACTERISTIC}`,
      `write ${ADDRESS} 3 true`,
      `subscribe ${ADDRESS} ${CHARACTERISTIC}`,
      `unsubscribe ${ADDRESS} ${CHARACTERISTIC}`,
      'stopScanning',
    ]);
  });

  it('passes the write mode through rather than deciding it here', async () => {
    const r = await greeted();
    await r.request({
      requestId: 1,
      op: 'write',
      peripheral: ADDRESS,
      service: SERVICE,
      characteristic: CHARACTERISTIC,
      data: new Uint8Array([9]),
      withResponse: false,
    });

    expect(r.radio.calls).toContain(`write ${ADDRESS} 1 false`);
  });

  it('forwards every radio event as its own frame', async () => {
    const r = await greeted();
    const before = r.socket.frames.length;

    r.radio.announce('poweredOff');
    r.radio.discovers(ADDRESS, new Uint8Array(8));
    r.radio.notifies(ADDRESS, new Uint8Array([4, 5]));
    r.radio.drops(ADDRESS, '0x3e');

    expect(r.socket.frames.slice(before).map(frame => (frame.kind === 'event' ? frame.event : frame.kind))).toEqual([
      'radioState',
      'discovered',
      'notify',
      'peripheralDisconnected',
    ]);
  });
});

describe('BleProxyServer when things fail', () => {
  it('answers a radio failure as an error frame the client can act on', async () => {
    const r = await greeted();
    r.radio.failures.set('connect', 'Disconnected while connecting');
    await r.request({ requestId: 1, op: 'connect', peripheral: ADDRESS });

    expect(lastError(r)).toMatchObject({ reason: 'disconnected' });
  });

  it('classifies a missing peripheral as notFound and everything else as failed', async () => {
    const r = await greeted();
    r.radio.failures.set('discover', 'no such service on this device');
    await r.request({ requestId: 1, op: 'discover', peripheral: ADDRESS, service: SERVICE });
    expect(lastError(r)).toMatchObject({ reason: 'notFound' });

    r.radio.failures.clear();
    r.radio.failures.set('read', 'the adapter is sulking');
    await r.request({ requestId: 2, op: 'read', peripheral: ADDRESS, service: SERVICE, characteristic: CHARACTERISTIC });
    expect(lastError(r)).toMatchObject({ reason: 'failed' });
  });

  it('drops a frame it cannot decode instead of taking the radio down with it', async () => {
    const r = await greeted();
    await r.server.receive('{"op":"somethingFromTheFuture","requestId":3}');

    expect(r.socket.closed).toBe(false);
    expect(r.lines.some(line => line.level === 'warn' && /decode/.test(line.message))).toBe(true);
  });

  it('does not throw out of a radio event when the client socket has gone', async () => {
    const r = await greeted();
    r.socket.broken = true;

    expect(() => r.radio.notifies(ADDRESS, new Uint8Array([1]))).not.toThrow();
    expect(r.lines.some(line => line.level === 'warn' && /could not be sent/.test(line.message))).toBe(true);
  });
});

describe('BleProxyServer ending a session', () => {
  it('releases every peripheral it connected when the session ends', async () => {
    const r = await greeted();
    await r.request({ requestId: 1, op: 'connect', peripheral: ADDRESS });
    await r.request({ requestId: 2, op: 'connect', peripheral: '11:22:33:44:55:66' });

    await r.server.close();

    expect(r.radio.connected).toEqual([]);
    expect(r.radio.calls).toContain(`disconnect ${ADDRESS}`);
    expect(r.radio.calls).toContain('disconnect 11:22:33:44:55:66');
  });

  it('does not try to release a peripheral that already dropped on its own', async () => {
    const r = await greeted();
    await r.request({ requestId: 1, op: 'connect', peripheral: ADDRESS });
    r.radio.drops(ADDRESS, 'walked out of range');

    await r.server.close();

    expect(r.radio.calls.filter(call => call === `disconnect ${ADDRESS}`)).toEqual([]);
  });

  it('stops scanning, so a dongle is not left advertising interest in nothing', async () => {
    const r = await greeted();
    await r.request({ requestId: 1, op: 'scan.start' });

    await r.server.close();

    expect(r.radio.calls).toContain('stopScanning');
    expect(r.socket.closed).toBe(true);
  });

  it('still releases the rest when one release fails', async () => {
    const r = await greeted();
    await r.request({ requestId: 1, op: 'connect', peripheral: ADDRESS });
    await r.request({ requestId: 2, op: 'connect', peripheral: '11:22:33:44:55:66' });
    r.radio.failures.set('disconnect', 'the radio is wedged');

    await r.server.close();

    expect(r.radio.calls.filter(call => call.startsWith('disconnect'))).toHaveLength(2);
    expect(r.lines.some(line => line.level === 'warn' && /could not be released/.test(line.message))).toBe(true);
  });

  it('releases a peripheral whose connect landed after the session had closed', async () => {
    const r = await greeted();
    let arrive: ((mtu: number) => void) | undefined;
    r.radio.connect = async (peripheral: string) => {
      r.radio.calls.push(`connect ${peripheral}`);
      const mtu = await new Promise<number>(resolve => (arrive = resolve));
      r.radio.connected.push(peripheral);
      return mtu;
    };

    const connecting = r.request({ requestId: 1, op: 'connect', peripheral: ADDRESS });
    await r.server.close();
    arrive?.(247);
    await connecting;

    expect(r.radio.connected).toEqual([]);
    expect(r.radio.calls).toContain(`disconnect ${ADDRESS}`);
  });

  it('closes once however many times it is asked', async () => {
    const r = await greeted();
    await r.request({ requestId: 1, op: 'connect', peripheral: ADDRESS });

    await r.server.close();
    await r.server.close();

    expect(r.radio.calls.filter(call => call === `disconnect ${ADDRESS}`)).toHaveLength(1);
  });
});
