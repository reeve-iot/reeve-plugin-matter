import { describe, expect, it } from 'vitest';
import { ChannelType, MatterAggregateError, Millis, ServerAddress, type Bytes, type Channel } from '@matter/general';
import { BleScanner, MatterBle } from '@matter/protocol';

import { BleProxyLink } from '../src/ble/BleProxyLink.js';
import { LinkProxyRadio } from '../src/ble/LinkProxyRadio.js';
import { ReeveBleProxy } from '../src/ble/ReeveBleProxy.js';
import { FakeProxyRadio, type FakePeripheral } from './support/fakeProxyRadio.js';

const ADDRESS = 'aa:bb:cc:dd:ee:ff';
const OTHER = '11:22:33:44:55:66';

interface Line {
  level: string;
  message: string;
  fields?: Record<string, unknown>;
}

interface Rig {
  readonly radio: FakeProxyRadio;
  readonly proxy: ReeveBleProxy;
  readonly link: BleProxyLink;
  readonly lines: Line[];
  readonly inbound: Bytes[];
  readonly inboundFrom: string[];
}

function rig(
  peripherals: readonly FakePeripheral[] = [{ address: ADDRESS }],
  radioOptions: { refuseScan?: string } = {},
): Rig {
  const radio = new FakeProxyRadio({ peripherals, ...radioOptions });
  const lines: Line[] = [];
  const link = new BleProxyLink({
    socket: radio,
    log: (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) }),
    requestTimeoutMs: 2_000,
  });
  const log = (level: string, message: string, fields?: Record<string, unknown>) =>
    lines.push({ level, message, ...(fields ? { fields } : {}) } as Line);
  const proxy = new ReeveBleProxy({
    radio: new LinkProxyRadio({ link, log: log as never, initialState: 'poweredOn', connectTimeoutMs: 2_000 }),
    log: log as never,
    handshakeTimeoutMs: 2_000,
    retryDelayMs: 0,
  });
  const inbound: Bytes[] = [];
  const inboundFrom: string[] = [];
  proxy.centralInterface.onData((socket, data) => {
    inbound.push(data);
    inboundFrom.push(socket.name);
  });
  return { radio, proxy, link, lines, inbound, inboundFrom };
}

const bleAddress = (peripheral: string): ServerAddress =>
  ({ type: 'ble', peripheralAddress: peripheral }) as ServerAddress;

function discovered(r: Rig, address = ADDRESS, options: Parameters<FakeProxyRadio['advertise']>[1] = {}): void {
  void r.proxy.scanner;
  r.radio.advertise(address, options);
}

describe('ReeveBleProxy carries a Matter session over the network', () => {
  it('opens a BTP session and delivers a Matter message the device reassembles byte for byte', async () => {
    const r = rig();
    discovered(r);
    const channel = await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));

    const message = new Uint8Array(600);
    for (let index = 0; index < message.length; index++) message[index] = (index * 7) % 256;
    await channel.send(message);

    expect(r.radio.matterMessagesAt(ADDRESS)).toHaveLength(1);
    expect(r.radio.matterMessagesAt(ADDRESS)[0]).toEqual(message);
  });

  it('carries a message back from the device, which is the half a write-only proxy would pass without', async () => {
    const r = rig();
    discovered(r);
    await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));

    const reply = new Uint8Array([1, 2, 3, 4, 5]);
    await r.radio.sendFromPeripheral(ADDRESS, reply);
    await new Promise(resolve => setTimeout(resolve, 20));

    expect(r.inbound).toHaveLength(1);
    expect(r.inbound[0]).toEqual(reply);
  });

  it('writes the handshake to C1 before subscribing to C2, the order the Matter BLE transport requires', async () => {
    const r = rig();
    discovered(r);
    await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));

    const subscribeAt = r.radio.ops.indexOf('subscribe');
    const writeAt = r.radio.ops.indexOf('write');
    expect(writeAt).toBeGreaterThanOrEqual(0);
    expect(subscribeAt).toBeGreaterThan(writeAt);
  });

  it('completes the handshake against a device that holds its answer until C2 is subscribed', async () => {
    const r = rig();
    discovered(r);
    const channel = await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));

    await channel.send(new Uint8Array([1, 2, 3, 4]));
    expect(r.radio.matterMessagesAt(ADDRESS)[0]).toEqual(new Uint8Array([1, 2, 3, 4]));
  });

  it('reports a timeout, not a hang, against a peripheral that drops what it cannot yet indicate', async () => {
    const r = rig([{ address: ADDRESS, dropsIndicationsUntilSubscribed: true }]);
    discovered(r);

    await expect(r.proxy.centralInterface.openChannel(bleAddress(ADDRESS))).rejects.toThrow(
      /did not answer the BTP handshake within 2000 ms over the proxy \(0 frame\(s\) arrived/,
    );
  });

  it('counts the frames that DID arrive, so a silent peripheral reads differently from a mishandled answer', async () => {
    const r = rig([{ address: ADDRESS, speaksBtp: false }]);
    discovered(r);
    const chatter = setInterval(() => {
      try {
        r.radio.indicateRaw(ADDRESS, new Uint8Array([1, 2, 3]));
      } catch {
      }
    }, 50);
    try {
      await expect(r.proxy.centralInterface.openChannel(bleAddress(ADDRESS))).rejects.toThrow(
        /\([1-9][0-9]* frame\(s\) arrived on the indicate characteristic\)/,
      );
    } finally {
      clearInterval(chatter);
    }
  });

  it('sizes the BTP segment from the ATT MTU the far side negotiated, not from a guess', async () => {
    const r = rig([{ address: ADDRESS, attMtu: 53 }]);
    discovered(r);
    const channel = await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));

    const before = r.radio.ops.filter(op => op === 'write').length;
    await channel.send(new Uint8Array(100));
    const dataWrites = r.radio.ops.filter(op => op === 'write').length - before;

    expect(r.radio.matterMessagesAt(ADDRESS)[0]).toEqual(new Uint8Array(100));
    expect(dataWrites).toBeGreaterThanOrEqual(3);
  });
});

describe('ReeveBleProxy discovery', () => {
  it('finds a commissionable device by discriminator, through matter.js’s own scanner', async () => {
    const r = rig();
    const scanner = r.proxy.scanner as BleScanner;
    const found = scanner.findCommissionableDevices({ longDiscriminator: 3840 }, Millis(1_000));
    r.radio.advertise(ADDRESS, { discriminator: 3840, vendorId: 0x117c, productId: 0x8001 });

    const devices = await found;
    expect(devices).toHaveLength(1);
    expect(devices[0]).toMatchObject({ D: 3840, VP: '4476+32769', deviceIdentifier: ADDRESS });
  });

  it('asks the far side to scan and to stop', async () => {
    const r = rig();
    const scanner = r.proxy.scanner as BleScanner;
    const found = scanner.findCommissionableDevices({ longDiscriminator: 9999 }, Millis(200));
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(r.radio.scanning).toBe(true);

    await found;
    await scanner.close();
    expect(r.radio.ops).toContain('scan.stop');
  });

  it('says out loud when the far side’s radio is not on', async () => {
    const r = rig();
    void r.proxy.scanner;
    r.radio.announceRadio('unauthorized');
    await new Promise(resolve => setTimeout(resolve, 10));

    const line = r.lines.find(entry => entry.message.includes('radio is unauthorized'));
    expect(line?.level).toBe('warn');
  });

  it('does not fail a discovery that IP can complete when the radio refuses to scan', async () => {
    const r = rig([{ address: ADDRESS }], { refuseScan: 'the Bluetooth radio is poweredOff, not poweredOn' });
    const scanner = r.proxy.scanner as BleScanner;
    let finish!: () => void;
    const finished = new Promise<void>(resolve => (finish = resolve));
    const ble = scanner.findCommissionableDevicesContinuously(
      { longDiscriminator: 3840 }, () => undefined, undefined, finished as never,
    );
    const mdns = finished.then(() => []);
    finish();

    await expect(MatterAggregateError.allSettled([ble, mdns])).resolves.toBeDefined();
  });

  it('says why the scan could not start once, however many commissions ask', async () => {
    const r = rig([{ address: ADDRESS }], { refuseScan: 'the Bluetooth radio is poweredOff, not poweredOn' });
    const scanner = r.proxy.scanner as BleScanner;

    for (let i = 0; i < 3; i++) {
      await scanner.findCommissionableDevices({ longDiscriminator: 3840 }, Millis(20));
    }

    const said = r.lines.filter(line => line.level === 'error' && line.fields?.['error'] !== undefined && /could not be started/.test(line.message));
    expect(said).toHaveLength(1);
    expect(said[0]!.fields?.['error']).toMatch(/poweredOff/);
  });

  it('names an ESPHome board’s own states, not the proxy host’s HCI socket', () => {
    const lines: Line[] = [];
    const radio = new FakeProxyRadio({ peripherals: [] });
    const link = new BleProxyLink({ socket: radio, log: () => undefined, requestTimeoutMs: 2_000 });
    const esphome = new ReeveBleProxy({
      radio: new LinkProxyRadio({ link, log: () => undefined, initialState: 'poweredOn' }),
      log: ((level: string, message: string, fields?: Record<string, unknown>) => lines.push({ level, message, ...(fields ? { fields } : {}) })) as never,
      transport: 'esphome',
    });
    void esphome.scanner;
    radio.announceRadio('poweredOff');

    return new Promise<void>(resolve => setTimeout(resolve, 10)).then(() => {
      const line = lines.find(entry => entry.message.includes('radio is poweredOff'));
      expect(line?.level).toBe('info');
      expect(String(line?.fields?.['cause'])).not.toMatch(/CAP_NET_RAW/);
    });
  });

  it('reports a healthy radio at info rather than warning about it', async () => {
    const r = rig();
    void r.proxy.scanner;
    r.radio.announceRadio('poweredOn');
    await new Promise(resolve => setTimeout(resolve, 10));

    expect(r.lines.find(entry => entry.message.includes('radio is poweredOn'))?.level).toBe('info');
  });
});

describe('ReeveBleProxy when the device or the link misbehaves', () => {
  it('retries a connection that fails to be established, because that is the ordinary case', async () => {
    const r = rig([{ address: ADDRESS, failConnects: 2 }]);
    discovered(r);

    const channel = await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));

    expect(channel).toBeDefined();
    expect(r.radio.ops.filter(op => op === 'connect')).toHaveLength(3);
  });

  it('retries the connect after a real pause, and the pause grows with the attempt', async () => {
    const radio = new FakeProxyRadio({ peripherals: [{ address: ADDRESS, failConnects: 2 }] });
    const link = new BleProxyLink({ socket: radio, log: () => undefined, requestTimeoutMs: 2_000 });
    const proxy = new ReeveBleProxy({
      radio: new LinkProxyRadio({ link, log: () => undefined, initialState: 'poweredOn' }),
      log: () => undefined,
      retryDelayMs: 60,
    });
    proxy.centralInterface.onData(() => undefined);
    void proxy.scanner;
    radio.advertise(ADDRESS);

    const startedAt = Date.now();
    await proxy.centralInterface.openChannel(bleAddress(ADDRESS));
    const elapsed = Date.now() - startedAt;

    expect(elapsed).toBeGreaterThanOrEqual(180);
    expect(radio.ops.filter(op => op === 'connect')).toHaveLength(3);
  });

  it('gives up after three attempts rather than retrying a device that is not coming back', async () => {
    const r = rig([{ address: ADDRESS, failConnects: 99 }]);
    discovered(r);

    await expect(r.proxy.centralInterface.openChannel(bleAddress(ADDRESS))).rejects.toThrow(/after 3 attempts/);
    expect(r.radio.ops.filter(op => op === 'connect')).toHaveLength(3);
  });

  it('releases a half-open connection between attempts, or the retry is refused as already connected', async () => {
    const r = rig([{ address: ADDRESS, failDiscovers: 1 }]);
    discovered(r);

    const channel = await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));

    expect(channel).toBeDefined();
    const firstDisconnect = r.radio.ops.indexOf('disconnect');
    expect(firstDisconnect).toBeGreaterThan(r.radio.ops.indexOf('connect'));
    expect(firstDisconnect).toBeLessThan(r.radio.ops.lastIndexOf('connect'));
  });

  it('refuses a peripheral that does not expose the Matter characteristics', async () => {
    const r = rig([{ address: ADDRESS, characteristics: ['180a'] }]);
    discovered(r);

    await expect(r.proxy.centralInterface.openChannel(bleAddress(ADDRESS))).rejects.toThrow(/C1 and C2/);
  });

  it('accepts the characteristics however the far side spells them', async () => {
    const r = rig([
      { address: ADDRESS, characteristics: ['18ee2ef5263d4559959f4f9c429f9d11', '18EE2EF5-263D-4559-959F-4F9C429F9D12'] },
    ]);
    discovered(r);

    await expect(r.proxy.centralInterface.openChannel(bleAddress(ADDRESS))).resolves.toBeDefined();
  });

  it('reads C3 only when the advertisement said there is something there', async () => {
    const withData = rig([{ address: ADDRESS, characteristics: [
      MatterBle.C1_CHARACTERISTIC_UUID,
      MatterBle.C2_CHARACTERISTIC_UUID,
      MatterBle.C3_CHARACTERISTIC_UUID,
    ] }]);
    discovered(withData, ADDRESS, { additionalData: true });
    await withData.proxy.centralInterface.openChannel(bleAddress(ADDRESS));
    expect(withData.radio.ops).toContain('read');

    const without = rig([{ address: ADDRESS, characteristics: [
      MatterBle.C1_CHARACTERISTIC_UUID,
      MatterBle.C2_CHARACTERISTIC_UUID,
      MatterBle.C3_CHARACTERISTIC_UUID,
    ] }]);
    discovered(without, ADDRESS, { additionalData: false });
    await without.proxy.centralInterface.openChannel(bleAddress(ADDRESS));
    expect(without.radio.ops).not.toContain('read');
  });

  it('closes the channel when the far side reports the peripheral gone', async () => {
    const r = rig();
    discovered(r);
    const channel = await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));

    let closed = false;
    (channel as unknown as { closed: { on(listener: () => void): void } }).closed.on(() => (closed = true));
    r.radio.dropPeripheral(ADDRESS);
    await new Promise(resolve => setTimeout(resolve, 10));

    expect(closed).toBe(true);
    await expect(channel.send(new Uint8Array([1]))).rejects.toThrow();
  });

  it('routes a notification to its own channel, leaving the other session alive', async () => {
    const r = rig([{ address: ADDRESS }, { address: OTHER }]);
    discovered(r, ADDRESS);
    discovered(r, OTHER);
    const mine = await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));
    await r.proxy.centralInterface.openChannel(bleAddress(OTHER));

    await r.radio.sendFromPeripheral(OTHER, new Uint8Array([7, 7, 7]));
    await new Promise(resolve => setTimeout(resolve, 20));

    expect(r.inbound).toEqual([new Uint8Array([7, 7, 7])]);
    expect(r.inboundFrom).toEqual([`ble://${OTHER}`]);

    await mine.send(new Uint8Array([1, 2, 3]));
    expect(r.radio.matterMessagesAt(ADDRESS)).toEqual([new Uint8Array([1, 2, 3])]);
  });

  it('refuses a second channel to a peripheral that already has one', async () => {
    const r = rig();
    discovered(r);
    await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));

    await expect(r.proxy.centralInterface.openChannel(bleAddress(ADDRESS))).rejects.toThrow(/already connected/);
  });

  it('refuses to open a channel before anything is listening for Matter messages', async () => {
    const radio = new FakeProxyRadio({ peripherals: [{ address: ADDRESS }] });
    const link = new BleProxyLink({ socket: radio, log: () => undefined, requestTimeoutMs: 2_000 });
    const proxy = new ReeveBleProxy({
      radio: new LinkProxyRadio({ link, log: () => undefined, initialState: 'poweredOn' }),
      log: () => undefined,
      retryDelayMs: 0,
    });
    void proxy.scanner;
    radio.advertise(ADDRESS);

    await expect(proxy.centralInterface.openChannel(bleAddress(ADDRESS))).rejects.toThrow(/no listener/);
  });

  it('refuses an address that is not BLE', async () => {
    const r = rig();
    await expect(
      r.proxy.centralInterface.openChannel({ type: 'udp', ip: '::1', port: 5540 } as unknown as ServerAddress),
    ).rejects.toThrow(/not BLE/);
  });

  it('supports BLE channels and no others', () => {
    const r = rig();
    expect(r.proxy.centralInterface.supports(ChannelType.BLE)).toBe(true);
    expect(r.proxy.centralInterface.supports(ChannelType.UDP)).toBe(false);
  });

  it('refuses to be a peripheral, rather than pretending to advertise', async () => {
    const r = rig();
    expect(() => r.proxy.peripheralInterface).toThrow(/central only/);
  });

  it('fails an open, rather than hanging it, when the proxy host goes away mid-connect', async () => {
    const r = rig();
    discovered(r);
    const opening = r.proxy.centralInterface.openChannel(bleAddress(ADDRESS));
    r.radio.drop('proxy host rebooted');

    await expect(opening).rejects.toThrow(/proxy host rebooted/);
  });
});

describe('ReeveBleProxy shutting down', () => {
  it('disconnects the peripherals it still holds when the transport closes', async () => {
    const r = rig();
    discovered(r);
    const channel = (await r.proxy.centralInterface.openChannel(bleAddress(ADDRESS))) as Channel<Bytes>;
    expect(channel).toBeDefined();

    await r.proxy.centralInterface.close();

    expect(r.radio.ops).toContain('disconnect');
  });

  it('refuses to open anything once closed', async () => {
    const r = rig();
    discovered(r);
    await r.proxy.centralInterface.close();

    await expect(r.proxy.centralInterface.openChannel(bleAddress(ADDRESS))).rejects.toThrow(/closed/);
  });
});
