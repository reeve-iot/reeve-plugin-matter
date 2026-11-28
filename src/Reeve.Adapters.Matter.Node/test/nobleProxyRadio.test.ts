import { afterEach, describe, expect, it, vi } from 'vitest';

import {
  NobleProxyRadio,
  type NobleCharacteristicLike,
  type NoblePeripheralLike,
  type NobleScanningClient,
  type NobleServiceLike,
} from '../src/ble/NobleProxyRadio.js';

const ADDRESS = 'aa:bb:cc:dd:ee:ff';
const OTHER = '11:22:33:44:55:66';
const MATTER_SERVICE = 'fff6';
const C1 = '18ee2ef5263d4559959f4f9c429f9d11';
const C2 = '18ee2ef5263d4559959f4f9c429f9d12';

class FakeCharacteristic implements NobleCharacteristicLike {
  readonly writes: { bytes: number; withoutResponse: boolean }[] = [];
  readonly listeners = new Set<(data: Buffer, isNotification: boolean) => void>();
  subscribed = false;

  constructor(readonly uuid: string) {}

  async readAsync(): Promise<Buffer> {
    return Buffer.from([0x11, 0x22]);
  }
  async writeAsync(data: Buffer, withoutResponse: boolean): Promise<void> {
    this.writes.push({ bytes: data.length, withoutResponse });
  }
  async subscribeAsync(): Promise<void> {
    this.subscribed = true;
  }
  async unsubscribeAsync(): Promise<void> {
    this.subscribed = false;
  }
  on(_event: 'data', listener: (data: Buffer, isNotification: boolean) => void): unknown {
    this.listeners.add(listener);
    return this;
  }
  removeListener(_event: 'data', listener: (data: Buffer, isNotification: boolean) => void): unknown {
    this.listeners.delete(listener);
    return this;
  }
  notify(data: Buffer): void {
    for (const listener of [...this.listeners]) listener(data, true);
  }
}

class FakeService implements NobleServiceLike {
  constructor(
    readonly uuid: string,
    readonly characteristics: FakeCharacteristic[],
  ) {}
  async discoverCharacteristicsAsync(): Promise<NobleCharacteristicLike[]> {
    return this.characteristics;
  }
}

class FakePeripheral implements NoblePeripheralLike {
  state = 'disconnected';
  connects = 0;
  disconnects = 0;
  mtu: number | null = null;
  #disconnectListener: ((reason: unknown) => void) | undefined;
  #mtuListener: ((mtu: number) => void) | undefined;

  constructor(
    readonly address: string,
    readonly services: FakeService[],
    readonly negotiatedMtu: number | undefined,
  ) {}

  failConnect = false;
  hangConnect = false;
  ignoreCancel = false;
  cancels = 0;
  #abandon: ((error: Error) => void) | undefined;
  #complete: (() => void) | undefined;

  async connectAsync(): Promise<void> {
    this.connects++;
    if (this.hangConnect) {
      this.state = 'connecting';
      await new Promise<void>((resolve, reject) => {
        this.#abandon = reject;
        this.#complete = resolve;
      });
      this.state = 'connected';
    }
    if (this.failConnect) throw new Error('LE Create Connection refused');
    this.state = 'connected';
    if (this.negotiatedMtu !== undefined) setTimeout(() => this.announceMtu(this.negotiatedMtu!), 0);
  }
  cancelConnect(): void {
    this.cancels++;
    if (this.ignoreCancel) return;
    this.state = 'disconnected';
    this.#abandon?.(new Error('connection canceled!'));
  }
  completesLate(): void {
    this.#complete?.();
  }
  async disconnectAsync(): Promise<void> {
    this.disconnects++;
    this.state = 'disconnected';
  }
  async discoverServicesAsync(): Promise<NobleServiceLike[]> {
    return this.services;
  }
  once(event: 'disconnect' | 'mtu', listener: (value: never) => void): unknown {
    if (event === 'mtu') this.#mtuListener = listener as (mtu: number) => void;
    else this.#disconnectListener = listener as (reason: unknown) => void;
    return this;
  }
  removeListener(_event: 'mtu', listener: (mtu: number) => void): unknown {
    if (this.#mtuListener === listener) this.#mtuListener = undefined;
    return this;
  }
  announceMtu(mtu: number): void {
    this.mtu = mtu;
    this.#mtuListener?.(mtu);
  }
  drops(reason: unknown = 0x3e): void {
    this.state = 'disconnected';
    this.#disconnectListener?.(reason);
  }
}

interface Rig {
  readonly radio: NobleProxyRadio;
  readonly peripheral: FakePeripheral;
  readonly c1: FakeCharacteristic;
  readonly c2: FakeCharacteristic;
  readonly notifications: { peripheral: string; service: string; characteristic: string; data: Uint8Array }[];
  readonly drops: { peripheral: string; reason: string }[];
  readonly scanCalls: string[];
  readonly announce: (peripheral: NoblePeripheralLike) => void;
  readonly lines: { level: string; message: string; fields?: Record<string, unknown> | undefined }[];
}

function rig(
  options: {
    mtu?: number | undefined;
    extraService?: boolean;
    state?: 'poweredOn' | 'poweredOff' | 'unknown' | 'unauthorized';
    connectTimeoutMs?: number;
    radioReadyGraceMs?: number;
  } = {},
): Rig {
  const c1 = new FakeCharacteristic(C1);
  const c2 = new FakeCharacteristic(C2);
  const services = [new FakeService(MATTER_SERVICE, [c1, c2])];
  if (options.extraService === true) {
    services.unshift(new FakeService('180a', [new FakeCharacteristic('2a29')]));
  }
  const peripheral = new FakePeripheral(ADDRESS, services, 'mtu' in options ? options.mtu : 247);

  let announce: ((peripheral: NoblePeripheralLike, serviceData: Uint8Array) => void) | undefined;
  const scanCalls: string[] = [];
  let generation = 0;
  const client: NobleScanningClient = {
    setDiscoveryCallback: callback => (announce = callback),
    get scanGeneration() {
      return generation;
    },
    startScanning: async () => void (generation++, scanCalls.push('start')),
    stopScanning: async () => void scanCalls.push('stop'),
    pauseScanning: async () => void scanCalls.push('pause'),
    resumeScanning: async () => void (generation++, scanCalls.push('resume')),
  };
  const lines: Rig['lines'] = [];
  const radio = new NobleProxyRadio({
    client,
    log: (level, message, fields) => lines.push({ level, message, fields }),
    initialState: options.state ?? 'poweredOn',
    attMtuTimeoutMs: 50,
    ...(options.connectTimeoutMs === undefined ? {} : { connectTimeoutMs: options.connectTimeoutMs }),
    ...(options.radioReadyGraceMs === undefined ? {} : { radioReadyGraceMs: options.radioReadyGraceMs }),
  });

  const notifications: Rig['notifications'] = [];
  radio.onNotify((peripheralAddress, service, characteristic, data) =>
    notifications.push({ peripheral: peripheralAddress, service, characteristic, data }),
  );
  const drops: Rig['drops'] = [];
  radio.onDisconnected((peripheralAddress, reason) => drops.push({ peripheral: peripheralAddress, reason }));

  announce?.(peripheral, new Uint8Array(8));

  return {
    radio,
    peripheral,
    c1,
    c2,
    notifications,
    drops,
    scanCalls,
    lines,
    announce: extra => announce?.(extra, new Uint8Array(8)),
  };
}

describe('NobleProxyRadio connects', () => {
  it('does NOT resume scanning while it is holding a connection', async () => {
    const r = rig();

    await r.radio.connect(ADDRESS);

    expect(r.scanCalls).toEqual(['pause']);
  });

  it('resumes scanning when the last peripheral goes away', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);
    r.scanCalls.length = 0;

    await r.radio.disconnect(ADDRESS);

    expect(r.scanCalls).toEqual(['resume']);
  });

  it('stops scanning before it opens a connection', async () => {
    const r = rig();

    await r.radio.connect(ADDRESS);

    expect(r.scanCalls[0]).toBe('pause');
  });

  it('resumes the scan even when the connection failed', async () => {
    const r = rig();
    r.peripheral.failConnect = true;

    await expect(r.radio.connect(ADDRESS)).rejects.toThrow();

    expect(r.scanCalls).toEqual(['pause', 'resume']);
  });

  it('does not resume the scan when another peripheral drops mid-connect', async () => {
    const r = rig();
    const other = new FakePeripheral(OTHER, [new FakeService(MATTER_SERVICE, [new FakeCharacteristic(C1)])], 247);
    r.announce(other);

    await r.radio.connect(OTHER);
    r.scanCalls.length = 0;

    let release: (() => void) | undefined;
    r.peripheral.connectAsync = async () => {
      r.peripheral.connects++;
      await new Promise<void>(resolve => (release = resolve));
      r.peripheral.state = 'connected';
    };
    const connecting = r.radio.connect(ADDRESS);
    await new Promise(resolve => setImmediate(resolve));
    expect(r.scanCalls).toEqual(['pause']);

    other.drops();
    await new Promise(resolve => setImmediate(resolve));
    expect(r.scanCalls).toEqual(['pause']);

    release?.();
    await connecting;
    expect(r.scanCalls).toEqual(['pause']);
  });

  it('does not touch the scan when the peripheral is already connected', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);
    r.scanCalls.length = 0;

    await r.radio.connect(ADDRESS);

    expect(r.scanCalls).toEqual([]);
  });
});

describe('NobleProxyRadio writes', () => {
  it('inverts withResponse into noble’s withoutResponse, in both directions', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);
    await r.radio.discover(ADDRESS, MATTER_SERVICE);

    await r.radio.write(ADDRESS, MATTER_SERVICE, C1, new Uint8Array([1, 2, 3]), true);
    await r.radio.write(ADDRESS, MATTER_SERVICE, C1, new Uint8Array([4]), false);

    expect(r.c1.writes).toEqual([
      { bytes: 3, withoutResponse: false },
      { bytes: 1, withoutResponse: true },
    ]);
  });
});

describe('NobleProxyRadio discovery and connection', () => {
  it('refuses a peripheral no scan has surfaced, rather than inventing one', async () => {
    const r = rig();
    await expect(r.radio.connect('99:99:99:99:99:99')).rejects.toThrow(/no such peripheral/);
  });

  it('waits for the ATT exchange rather than reading the MTU before it has answered', async () => {
    expect(await rig({ mtu: 185 }).radio.connect(ADDRESS)).toBe(185);
  });

  it('returns zero rather than a guess when the ATT exchange never answers', async () => {
    expect(await rig({ mtu: undefined }).radio.connect(ADDRESS)).toBe(0);
  });

  it('does not reconnect a peripheral that is already connected', async () => {
    const r = rig();
    r.peripheral.state = 'connected';
    await r.radio.connect(ADDRESS);
    expect(r.peripheral.connects).toBe(0);
  });

  it('reports only the characteristics of the service that was asked for', async () => {
    const r = rig({ extraService: true });
    await r.radio.connect(ADDRESS);

    expect(await r.radio.discover(ADDRESS, MATTER_SERVICE)).toEqual([C1, C2]);
  });

  it('matches the service however it is spelled', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);

    expect(await r.radio.discover(ADDRESS, '0000FFF6-0000-1000-8000-00805F9B34FB')).toEqual([C1, C2]);
  });

  it('refuses an operation on a characteristic nothing has discovered', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);

    await expect(r.radio.read(ADDRESS, MATTER_SERVICE, C1)).rejects.toThrow(/no such characteristic/);
  });

  it('refuses an operation on a peripheral that is not connected', async () => {
    const r = rig();
    await expect(r.radio.discover(ADDRESS, MATTER_SERVICE)).rejects.toThrow(/not connected/);
  });
});

describe('NobleProxyRadio notifications', () => {
  it('forwards a notification with the service it came from', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);
    await r.radio.discover(ADDRESS, MATTER_SERVICE);
    await r.radio.subscribe(ADDRESS, MATTER_SERVICE, C2);

    r.c2.notify(Buffer.from([0x65, 0x6c, 4, 0, 0, 0]));

    expect(r.c2.subscribed).toBe(true);
    expect(r.notifications).toEqual([
      {
        peripheral: ADDRESS,
        service: MATTER_SERVICE,
        characteristic: C2,
        data: new Uint8Array([0x65, 0x6c, 4, 0, 0, 0]),
      },
    ]);
  });

  it('attaches one listener however many times the same characteristic is subscribed', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);
    await r.radio.discover(ADDRESS, MATTER_SERVICE);
    await r.radio.subscribe(ADDRESS, MATTER_SERVICE, C2);
    await r.radio.subscribe(ADDRESS, MATTER_SERVICE, C2);

    r.c2.notify(Buffer.from([1]));

    expect(r.notifications).toHaveLength(1);
  });

  it('detaches on unsubscribe', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);
    await r.radio.discover(ADDRESS, MATTER_SERVICE);
    await r.radio.subscribe(ADDRESS, MATTER_SERVICE, C2);
    await r.radio.unsubscribe(ADDRESS, MATTER_SERVICE, C2);

    r.c2.notify(Buffer.from([1]));

    expect(r.notifications).toEqual([]);
    expect(r.c2.subscribed).toBe(false);
  });
});

describe('NobleProxyRadio when a peripheral goes away', () => {
  it('reports the disconnect with the reason the radio gave', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);

    r.peripheral.drops(0x3e);

    expect(r.drops).toEqual([{ peripheral: ADDRESS, reason: '0x3e' }]);
  });

  it('leaves no listener behind, so the NEXT session is not delivered every segment twice', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);
    await r.radio.discover(ADDRESS, MATTER_SERVICE);
    await r.radio.subscribe(ADDRESS, MATTER_SERVICE, C2);
    expect(r.c2.listeners.size).toBe(1);

    r.peripheral.drops();

    expect(r.c2.listeners.size).toBe(0);

    const reconnecting = r.radio.connect(ADDRESS);
    await new Promise(resolve => setImmediate(resolve));
    r.announce(r.peripheral);
    await reconnecting;
    await r.radio.discover(ADDRESS, MATTER_SERVICE);
    await r.radio.subscribe(ADDRESS, MATTER_SERVICE, C2);
    r.c2.notify(Buffer.from([7]));
    expect(r.notifications).toHaveLength(1);
  });

  it('does not ask a disconnected peripheral to disconnect again', async () => {
    const r = rig();
    await r.radio.connect(ADDRESS);
    r.peripheral.drops();

    await expect(r.radio.disconnect(ADDRESS)).resolves.toBeUndefined();
    expect(r.peripheral.disconnects).toBe(0);
  });

  it('is a no-op for a peripheral it never connected', async () => {
    await expect(rig().radio.disconnect('11:22:33:44:55:66')).resolves.toBeUndefined();
  });
});

describe('NobleProxyRadio and a connect that never completes', () => {
  afterEach(() => vi.useRealTimers());

  it('gives up within the bound, cancels at the radio, names the peripheral and resumes the scan', async () => {
    vi.useFakeTimers();
    const r = rig({ connectTimeoutMs: 8_000 });
    r.peripheral.hangConnect = true;

    const outcome = r.radio.connect(ADDRESS).then(
      () => 'connected',
      (error: Error) => error.message,
    );
    await vi.advanceTimersByTimeAsync(7_999);
    r.scanCalls.push('(still waiting)');
    await vi.advanceTimersByTimeAsync(1);

    expect(await outcome).toContain(ADDRESS);
    expect(r.peripheral.cancels).toBe(1);
    expect(r.scanCalls).toEqual(['pause', '(still waiting)', 'resume']);
    const said = r.lines.find(line => line.level === 'warn' && line.fields?.['peripheral'] === ADDRESS);
    expect(said?.fields?.['elapsedMs']).toBe(8_000);
  });

  it('disconnects a connection the radio completes after it was given up on', async () => {
    vi.useFakeTimers();
    const r = rig({ connectTimeoutMs: 1_000 });
    r.peripheral.hangConnect = true;
    r.peripheral.ignoreCancel = true;

    const outcome = r.radio.connect(ADDRESS).catch((error: Error) => error);
    await vi.advanceTimersByTimeAsync(1_000);
    expect(await outcome).toBeInstanceOf(Error);

    r.peripheral.completesLate();
    await vi.advanceTimersByTimeAsync(0);

    expect(r.peripheral.disconnects).toBe(1);
  });

  it('does not connect to a peripheral heard only before the current scan, until it is heard again', async () => {
    vi.useFakeTimers();
    const r = rig({ connectTimeoutMs: 8_000 });
    await r.radio.startScanning();

    const connecting = r.radio.connect(ADDRESS);
    await vi.advanceTimersByTimeAsync(100);
    expect(r.peripheral.connects).toBe(0);

    r.announce(r.peripheral);
    await vi.advanceTimersByTimeAsync(10);
    await connecting;

    expect(r.peripheral.connects).toBe(1);
  });

  it('fails a stale peripheral that is never heard again, without opening a connection', async () => {
    vi.useFakeTimers();
    const r = rig({ connectTimeoutMs: 5_000 });
    await r.radio.startScanning();

    const outcome = r.radio.connect(ADDRESS).catch((error: Error) => error);
    await vi.advanceTimersByTimeAsync(5_000);

    expect((await outcome as Error).message).toMatch(/no such peripheral .* not heard again/);
    expect(r.peripheral.connects).toBe(0);
  });

  it('listens for the peripheral itself when nobody is scanning, and stops again afterwards', async () => {
    vi.useFakeTimers();
    const r = rig({ connectTimeoutMs: 8_000 });
    await r.radio.startScanning();
    await r.radio.stopScanning();
    r.scanCalls.length = 0;

    const connecting = r.radio.connect(ADDRESS);
    await vi.advanceTimersByTimeAsync(50);
    expect(r.scanCalls).toEqual(['start']);
    r.announce(r.peripheral);
    await vi.advanceTimersByTimeAsync(10);
    await connecting;

    expect(r.scanCalls).toEqual(['start', 'stop', 'pause']);
  });
});

describe('NobleProxyRadio and a radio that is not powered on', () => {
  afterEach(() => vi.useRealTimers());

  it('accepts a scan request and says why it cannot run yet, once however many ask', async () => {
    const r = rig({ state: 'unknown' });

    await r.radio.startScanning();
    await r.radio.startScanning();

    expect(r.scanCalls).toEqual(['start', 'start']);
    const said = r.lines.filter(line => line.level === 'error');
    expect(said).toHaveLength(1);
    expect(String(said[0]!.fields?.['cause'])).toMatch(/CAP_NET_RAW/);
  });

  it('says it again after the radio has been up and fails once more', async () => {
    const r = rig({ state: 'unknown' });
    await r.radio.startScanning();
    r.radio.announceState('poweredOn');
    r.radio.announceState('poweredOff');

    await r.radio.startScanning();

    expect(r.lines.filter(line => line.level === 'error')).toHaveLength(2);
  });

  it('refuses a connect once the grace has run out', async () => {
    vi.useFakeTimers();
    const r = rig({ state: 'unknown', radioReadyGraceMs: 2_000 });

    const outcome = r.radio.connect(ADDRESS).catch((error: Error) => error);
    await vi.advanceTimersByTimeAsync(2_000);

    expect(await outcome).toBeInstanceOf(Error);
    expect(r.peripheral.connects).toBe(0);
  });

  it('lets a connect through when the radio arrives inside the grace, even from poweredOff', async () => {
    vi.useFakeTimers();
    const r = rig({ state: 'poweredOff', radioReadyGraceMs: 2_000 });

    const connecting = r.radio.connect(ADDRESS);
    await vi.advanceTimersByTimeAsync(500);
    r.radio.announceState('poweredOn');
    await vi.advanceTimersByTimeAsync(10);
    await connecting;

    expect(r.peripheral.connects).toBe(1);
  });

  it('refuses a connect at once, with no wait, when the radio says it is unauthorized', async () => {
    const r = rig({ state: 'unauthorized' });

    await expect(r.radio.connect(ADDRESS)).rejects.toThrow(/unauthorized/);
    expect(r.peripheral.connects).toBe(0);
  });

  it('is told apart from a vanished peripheral by the proxy server’s classifier', async () => {
    const r = rig({ state: 'unauthorized' });
    const message = await r.radio.connect(ADDRESS).catch((error: Error) => error.message);

    expect(message).not.toMatch(/disconnect|not connected|not found|no such|unknown peripheral/i);
  });
});

describe('NobleProxyRadio when a scan is requested while one is borrowed to hear a peripheral', () => {
  afterEach(() => vi.useRealTimers());

  it('leaves the requested scan running when the borrowing connect gives up', async () => {
    vi.useFakeTimers();
    const r = rig({ connectTimeoutMs: 5_000 });
    await r.radio.startScanning();
    await r.radio.stopScanning();
    r.scanCalls.length = 0;

    const stale = r.radio.connect(ADDRESS).catch((error: Error) => error);
    await vi.advanceTimersByTimeAsync(100);
    await r.radio.startScanning();
    await vi.advanceTimersByTimeAsync(5_000);
    expect(await stale).toBeInstanceOf(Error);

    expect(r.scanCalls.at(-1)).not.toBe('stop');
  });
});
