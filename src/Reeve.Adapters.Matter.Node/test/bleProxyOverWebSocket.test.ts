import { afterEach, describe, expect, it } from 'vitest';
import { Millis, ServerAddress } from '@matter/general';
import { BleScanner } from '@matter/protocol';

import { BleProxyLink } from '../src/ble/BleProxyLink.js';
import { LinkProxyRadio } from '../src/ble/LinkProxyRadio.js';
import { ReeveBleProxy } from '../src/ble/ReeveBleProxy.js';
import { connectBleProxy, MAX_PROXY_MESSAGE_BYTES, serveBleProxy, type BleProxyService } from '../src/ble/webSocketProxy.js';
import { connect as connectTcp } from 'node:net';
import { FakeGattRadio } from './support/fakeGattRadio.js';

const DEVICE = 'aa:bb:cc:dd:ee:ff';
const TOKEN = 'test-token-that-is-long-enough-to-be-accepted';

const running: BleProxyService[] = [];
const links: BleProxyLink[] = [];

afterEach(async () => {
  for (const link of links.splice(0)) await link.close().catch(() => undefined);
  for (const service of running.splice(0)) await service.close().catch(() => undefined);
});

async function proxyOn(radio: FakeGattRadio): Promise<BleProxyService> {
  const service = await serveBleProxy({ radio, token: TOKEN, log: () => undefined, host: '127.0.0.1', port: 0 });
  running.push(service);
  return service;
}

async function adapterFor(service: BleProxyService, token = TOKEN): Promise<ReeveBleProxy> {
  const socket = await connectBleProxy({
    endpoint: `ws://127.0.0.1:${service.port}`,
    token,
    log: () => undefined,
  });
  const link = new BleProxyLink({ socket, log: () => undefined, requestTimeoutMs: 5_000 });
  links.push(link);
  const greeting = await link.open();
  const radio = new LinkProxyRadio({
    link,
    log: () => undefined,
    initialState: greeting.radioState,
    connectTimeoutMs: 5_000,
  });
  return new ReeveBleProxy({ radio, log: () => undefined, handshakeTimeoutMs: 5_000, retryDelayMs: 0 });
}

const bleAddress = (peripheral: string): ServerAddress =>
  ({ type: 'ble', peripheralAddress: peripheral }) as ServerAddress;

describe('the whole BLE proxy, over a real socket', () => {
  it('discovers a commissionable device and carries a Matter message to it and back', async () => {
    const radio = new FakeGattRadio([DEVICE]);
    const proxy = await adapterFor(await proxyOn(radio));
    const inbound: Uint8Array[] = [];
    proxy.centralInterface.onData((_socket, data) => inbound.push(data as Uint8Array));

    const devices = await (proxy.scanner as BleScanner).findCommissionableDevices({ longDiscriminator: 3840 }, Millis(3_000));
    expect(devices).toHaveLength(1);
    expect(devices[0]).toMatchObject({ D: 3840, deviceIdentifier: DEVICE });

    const channel = await proxy.centralInterface.openChannel(bleAddress(DEVICE));
    const outbound = new Uint8Array(500);
    for (let index = 0; index < outbound.length; index++) outbound[index] = (index * 3) % 256;
    await channel.send(outbound);
    expect(radio.matterMessagesAt(DEVICE)).toEqual([outbound]);

    await radio.sendFromPeripheral(DEVICE, new Uint8Array([9, 8, 7]));
    await new Promise(resolve => setTimeout(resolve, 50));
    expect(inbound).toEqual([new Uint8Array([9, 8, 7])]);
  });

  it('releases the peripheral when the adapter goes away, so the next attempt can connect', async () => {
    const radio = new FakeGattRadio([DEVICE]);
    const service = await proxyOn(radio);
    const proxy = await adapterFor(service);
    proxy.centralInterface.onData(() => undefined);
    await (proxy.scanner as BleScanner).findCommissionableDevices({ longDiscriminator: 3840 }, Millis(2_000));
    await proxy.centralInterface.openChannel(bleAddress(DEVICE));
    expect(radio.isConnected(DEVICE)).toBe(true);

    await links.splice(0)[0]!.close();
    await new Promise(resolve => setTimeout(resolve, 50));

    expect(radio.isConnected(DEVICE)).toBe(false);
    expect(radio.scanning).toBe(false);
  });

  it('tells the adapter what the radio is doing without being asked', async () => {
    const radio = new FakeGattRadio([DEVICE]);
    radio.state = 'poweredOff';
    const service = await proxyOn(radio);

    const socket = await connectBleProxy({
      endpoint: `ws://127.0.0.1:${service.port}`,
      token: TOKEN,
      log: () => undefined,
    });
    const link = new BleProxyLink({ socket, log: () => undefined });
    links.push(link);

    expect(await link.open()).toMatchObject({ radioState: 'poweredOff' });
  });
});

describe('the BLE proxy refuses what it should', () => {
  it('turns away a client with the wrong token, and says that is what happened', async () => {
    const service = await proxyOn(new FakeGattRadio([DEVICE]));

    await expect(
      connectBleProxy({ endpoint: `ws://127.0.0.1:${service.port}`, token: 'wrong-but-quite-long-token-value', log: () => undefined }),
    ).rejects.toThrow(/rejected this adapter's token/);
  });

  it('turns away a client with no token at all', async () => {
    const service = await proxyOn(new FakeGattRadio([DEVICE]));
    const { WebSocket } = await import('ws');
    const bare = new WebSocket(`ws://127.0.0.1:${service.port}`);

    const outcome = await new Promise<string>(resolve => {
      bare.once('open', () => resolve('opened'));
      bare.once('unexpected-response', (_request, response) => resolve(`http ${response.statusCode}`));
      bare.once('error', () => resolve('error'));
    });

    expect(outcome).toBe('http 401');
  });

  it('answers a plain HTTP request and closes it, so a client cannot park sockets without a token', async () => {
    const service = await proxyOn(new FakeGattRadio([DEVICE]));

    const answer = await new Promise<{ text: string; closed: boolean }>((resolve, reject) => {
      const socket = connectTcp(service.port, '127.0.0.1', () => {
        socket.write('GET / HTTP/1.1\r\nHost: proxy\r\n\r\n');
      });
      let text = '';
      socket.on('data', chunk => (text += chunk.toString('latin1')));
      socket.once('close', () => resolve({ text, closed: true }));
      socket.once('error', reject);
      setTimeout(() => {
        socket.destroy();
        resolve({ text, closed: false });
      }, 3_000).unref();
    });

    expect(answer.text).toMatch(/^HTTP\/1\.1 426 /);
    expect(answer.closed).toBe(true);
  });

  it('drops a client that sends a message larger than the proxy accepts', async () => {
    const service = await proxyOn(new FakeGattRadio([DEVICE]));
    const { WebSocket } = await import('ws');
    const client = new WebSocket(`ws://127.0.0.1:${service.port}`, { headers: { Authorization: `Bearer ${TOKEN}` } });
    await new Promise<void>((resolve, reject) => {
      client.once('open', () => resolve());
      client.once('error', reject);
    });

    const code = await new Promise<number>(resolve => {
      client.once('close', closeCode => resolve(closeCode));
      client.send('x'.repeat(MAX_PROXY_MESSAGE_BYTES + 1));
    });

    expect(code).toBe(1009);
  });

  it('refuses a second client, because there is only one radio', async () => {
    const service = await proxyOn(new FakeGattRadio([DEVICE]));
    await adapterFor(service);

    await expect(
      connectBleProxy({ endpoint: `ws://127.0.0.1:${service.port}`, token: TOKEN, log: () => undefined }),
    ).rejects.toThrow(/HTTP 409/);
  });

  it('takes the next client once the first has gone', async () => {
    const radio = new FakeGattRadio([DEVICE]);
    const service = await proxyOn(radio);
    await adapterFor(service);
    await links.splice(0)[0]!.close();
    await new Promise(resolve => setTimeout(resolve, 50));

    const second = await adapterFor(service);
    second.centralInterface.onData(() => undefined);
    await expect(
      (second.scanner as BleScanner).findCommissionableDevices({ longDiscriminator: 3840 }, Millis(2_000)),
    ).resolves.toHaveLength(1);
  });

  it('closes every open session when the proxy host disappears', async () => {
    const radio = new FakeGattRadio([DEVICE]);
    const service = await proxyOn(radio);
    const proxy = await adapterFor(service);
    proxy.centralInterface.onData(() => undefined);
    await (proxy.scanner as BleScanner).findCommissionableDevices({ longDiscriminator: 3840 }, Millis(2_000));
    const channel = await proxy.centralInterface.openChannel(bleAddress(DEVICE));

    let closed = false;
    (channel as unknown as { closed: { on(listener: () => void): void } }).closed.on(() => (closed = true));
    await running.splice(0)[0]!.close();
    await new Promise(resolve => setTimeout(resolve, 50));

    expect(closed).toBe(true);
    await expect(channel.send(new Uint8Array([1]))).rejects.toThrow();
  });
});
