import { Environment } from '@matter/main';
import { Ble } from '@matter/main/protocol';
import { describe, expect, it, vi } from 'vitest';

import { bleRadioSnapshot, closeBleCentral, installBleCentral } from '../src/matter/ble.js';
import { bleOnlyFault } from '../src/ble/radioFault.js';
import { EsphomeClient } from '../src/esphome/EsphomeClient.js';
import { FakeEsphomeDevice } from './support/fakeEsphomeDevice.js';
import { ReeveBleProxy } from '../src/ble/ReeveBleProxy.js';
import { FakeProxyRadio } from './support/fakeProxyRadio.js';

function scratchEnvironment(): Environment {
  return new Environment('ble-test', Environment.default);
}

const ESPHOME_KEY = Uint8Array.from(Buffer.alloc(32, 0x2b));

interface ProxyLine {
  level: string;
  message: string;
  fields?: Record<string, unknown>;
}

function proxyRig(options: { radioState?: 'poweredOn' | 'poweredOff' | 'unauthorized' } = {}) {
  const lines: ProxyLine[] = [];
  const radio = new FakeProxyRadio({
    peripherals: [],
    ...(options.radioState === undefined ? {} : { radioState: options.radioState }),
  });
  return {
    lines,
    radio,
    log: (level: string, message: string, fields?: Record<string, unknown>) =>
      lines.push({ level, message, ...(fields ? { fields } : {}) }),
  };
}

const PROXY = { endpoint: 'wss://desk.example.net:8460', token: 'x'.repeat(32), transport: 'tls' } as const;

describe('installBleCentral with no radio configured', () => {
  it('installs nothing, so a node with no dongle never loads a Bluetooth stack', async () => {
    const environment = scratchEnvironment();

    expect(await installBleCentral({ environment, log: () => undefined })).toBeUndefined();
    expect(environment.has(Ble)).toBe(false);
  });
});

describe('installBleCentral with a proxy', () => {
  it('reports an untrusted TLS certificate as a disconnected proxy link', async () => {
    const environment = scratchEnvironment();
    const statuses: { isConnected: boolean; errorReason?: string }[] = [];
    await installBleCentral({
      environment,
      radio: { kind: 'proxy', proxy: PROXY },
      log: () => undefined,
      connectProxy: async () => { throw Object.assign(new Error('certificate'), { code: 'SELF_SIGNED_CERT_IN_CHAIN' }); },
      reportProxyStatus: status => statuses.push(status),
    });
    await closeBleCentral(environment);
    expect(statuses).toContainEqual({ isConnected: false, errorReason: 'untrusted' });
  });

  it('installs a proxy Ble on a host with no Bluetooth at all', async () => {
    const environment = scratchEnvironment();
    const rig = proxyRig();

    const installed = await installBleCentral({
      environment,
      radio: { kind: 'proxy', proxy: PROXY },
      log: rig.log as never,
      connectProxy: async () => rig.radio,
    });

    expect(installed).toBe('proxy');
    expect(environment.get(Ble)).toBeInstanceOf(ReeveBleProxy);
    expect(Environment.default.has(Ble)).toBe(false);
  });

  it('reports the far side’s radio state at boot, at warn when it is not usable', async () => {
    const usable = proxyRig({ radioState: 'poweredOn' });
    await installBleCentral({
      environment: scratchEnvironment(),
      radio: { kind: 'proxy', proxy: PROXY },
      log: usable.log as never,
      connectProxy: async () => usable.radio,
    });
    expect(usable.lines.find(line => line.message === 'BLE proxy connected')).toMatchObject({
      level: 'info',
      fields: { radio: 'poweredOn' },
    });

    const broken = proxyRig({ radioState: 'unauthorized' });
    await installBleCentral({
      environment: scratchEnvironment(),
      radio: { kind: 'proxy', proxy: PROXY },
      log: broken.log as never,
      connectProxy: async () => broken.radio,
    });
    expect(broken.lines.find(line => line.message === 'BLE proxy connected')).toMatchObject({
      level: 'warn',
      fields: { radio: 'unauthorized' },
    });
  });

  it('keeps dialling a proxy that was not there at boot, instead of giving up on BLE', async () => {
    const environment = scratchEnvironment();
    const rig = proxyRig();

    const installed = await installBleCentral({
      environment,
      radio: { kind: 'proxy', proxy: PROXY },
      log: rig.log as never,
      connectProxy: async () => {
        throw new Error('ECONNREFUSED');
      },
    });

    expect(installed).toBe('proxy');
    expect(environment.get(Ble)).toBeInstanceOf(ReeveBleProxy);
    expect(rig.lines.some(line => line.level === 'warn' && /could not be reached/.test(line.message))).toBe(true);
  });

  it('refuses a Bluetooth-only commission when the proxy host reports its radio unauthorized', async () => {
    const environment = scratchEnvironment();
    const rig = proxyRig({ radioState: 'unauthorized' });
    await installBleCentral({
      environment,
      radio: { kind: 'proxy', proxy: PROXY },
      log: rig.log as never,
      connectProxy: async () => rig.radio,
    });

    expect(await bleOnlyFault(() => bleRadioSnapshot(environment, 'proxy'))).toBeDefined();
    await closeBleCentral(environment);
  });

  it.each(['tls', 'plain'] as const)('never puts the token in a log line, on any path (transport %s)', async transport => {
    const rig = proxyRig();
    await installBleCentral({
      environment: scratchEnvironment(),
      radio: {
        kind: 'proxy',
        proxy: { endpoint: 'ws://192.0.2.20:8460', token: 'super-secret-value-that-is-long-enough', transport },
      },
      log: rig.log as never,
      connectProxy: async () => rig.radio,
    });

    expect(JSON.stringify(rig.lines)).not.toContain('super-secret-value');
  });
});

describe('installBleCentral with a plain ws:// proxy endpoint', () => {
  const REMOTE = [
    'ws://192.0.2.20:8460',
    'WS://192.0.2.20:8460',
    'ws://desk.example.net:8460',
    'ws://[2001:db8::20]:8460',
    'ws://localhost.evil.example:8460',
    'ws://127.0.0.1.evil.example',
    'ws://localhost@evil.example:8460',
    'ws://127.0.0.1:8460@evil.example',
    'ws://evil.example\\@127.0.0.1',
    'ws://[::ffff:127.0.0.1]:8460',
    'ws://localhost.:8460',
    'ws://foo.localhost:8460',
    'ws://0.0.0.0:8460',
    'ws://[::]:8460',
  ];
  const LOOPBACK = [
    'ws://localhost:8460',
    'ws://localhost',
    'ws://LOCALHOST/radio',
    'ws://127.0.0.1:8460',
    'ws://127.10.20.30:8460',
    'ws://127.1:8460',
    'ws://[::1]:8460',
    'ws://[::1]/radio',
    'ws://127.0.0.1\\@evil.example',
  ];

  async function install(endpoint: string, transport: 'tls' | 'plain') {
    const environment = scratchEnvironment();
    const rig = proxyRig();
    const statuses: { isConnected: boolean; errorReason?: string }[] = [];
    const connect = vi.fn(async () => rig.radio);
    const installed = await installBleCentral({
      environment,
      radio: { kind: 'proxy', proxy: { endpoint, token: 'x'.repeat(32), transport } },
      log: rig.log as never,
      connectProxy: connect,
      reportProxyStatus: status => statuses.push(status),
    });
    return { environment, rig, statuses, connect, installed };
  }

  it.each([...REMOTE, ...LOOPBACK])(
    'refuses %s with the default TLS transport: never dials, installs no radio, reports it insecure',
    async endpoint => {
      const { environment, rig, statuses, connect, installed } = await install(endpoint, 'tls');

      expect(connect).not.toHaveBeenCalled();
      expect(installed).toBeUndefined();
      expect(environment.has(Ble)).toBe(false);
      expect(bleRadioSnapshot(environment, 'proxy')).toBeUndefined();
      expect(statuses).toEqual([{ isConnected: false, errorReason: 'insecure' }]);
      const refusal = rig.lines.find(line => line.level === 'error');
      expect(refusal?.message).toMatch(/bleProxyTransport.*wss:\/\/.*REEVE_BLE_PROXY_TLS_CERT.*plain/);
    },
  );

  it('refuses without a status reporter too', async () => {
    const rig = proxyRig();
    const connect = vi.fn(async () => rig.radio);
    const installed = await installBleCentral({
      environment: scratchEnvironment(),
      radio: { kind: 'proxy', proxy: { endpoint: 'ws://192.0.2.20:8460', token: 'x'.repeat(32), transport: 'tls' } },
      log: rig.log as never,
      connectProxy: connect,
    });

    expect(installed).toBeUndefined();
    expect(connect).not.toHaveBeenCalled();
  });

  it.each(REMOTE)('dials %s when the transport is plain, and warns that the network sees it in clear', async endpoint => {
    const { environment, rig, statuses, connect, installed } = await install(endpoint, 'plain');

    expect(connect).toHaveBeenCalledOnce();
    expect(installed).toBe('proxy');
    expect(environment.get(Ble)).toBeInstanceOf(ReeveBleProxy);
    expect(statuses).toEqual([{ isConnected: true }]);
    const warnings = rig.lines.filter(line => line.level === 'warn' && /TLS to the BLE proxy is off/.test(line.message));
    expect(warnings).toHaveLength(1);
    expect(warnings[0]!.message).toMatch(/cross the network in clear/);
    expect(rig.lines.some(line => line.level === 'error')).toBe(false);
    await closeBleCentral(environment);
  });

  it.each(LOOPBACK)('dials %s when the transport is plain, and still warns that TLS is off', async endpoint => {
    const { environment, rig, connect, installed } = await install(endpoint, 'plain');

    expect(connect).toHaveBeenCalledOnce();
    expect(installed).toBe('proxy');
    const warnings = rig.lines.filter(line => line.level === 'warn' && /TLS to the BLE proxy is off/.test(line.message));
    expect(warnings).toHaveLength(1);
    expect(warnings[0]!.message).toMatch(/stays on this host/);
    await closeBleCentral(environment);
  });

  it.each(
    (['tls', 'plain'] as const).flatMap(transport =>
      ['wss://192.0.2.20:8460', 'wss://localhost.evil.example:8460', 'WSS://desk.example.net'].map(
        endpoint => [endpoint, transport] as const,
      ),
    ),
  )('dials %s with transport %s and without a warning', async (endpoint, transport) => {
    const { environment, rig, connect, installed } = await install(endpoint, transport);

    expect(connect).toHaveBeenCalledOnce();
    expect(installed).toBe('proxy');
    expect(rig.lines.some(line => line.level === 'warn' || line.level === 'error')).toBe(false);
    await closeBleCentral(environment);
  });
});

describe('closing an installed BLE central', () => {
  it('closes the proxy link, so a retried bootstrap finds the slot free', async () => {
    const environment = scratchEnvironment();
    const rig = proxyRig();

    await installBleCentral({
      environment,
      radio: { kind: 'proxy', proxy: PROXY },
      log: rig.log as never,
      connectProxy: async () => rig.radio,
    });
    expect(rig.radio.closed).toBe(false);

    await closeBleCentral(environment);

    expect(rig.radio.closed).toBe(true);
  });

  it('leaves no radio behind when the close lands while the install is still dialling', async () => {
    const environment = scratchEnvironment();
    const rig = proxyRig();
    let finishDial!: () => void;
    const dialling = new Promise<void>(resolve => {
      finishDial = resolve;
    });

    const installing = installBleCentral({
      environment,
      radio: { kind: 'proxy', proxy: PROXY },
      log: rig.log as never,
      connectProxy: async () => {
        await dialling;
        return rig.radio;
      },
    });

    await closeBleCentral(environment);
    finishDial();

    expect(await installing, 'the caller was told a radio is driving BLE after the shutdown').toBeUndefined();
    expect(environment.owns(Ble)).toBe(false);
    expect(rig.radio.closed, 'the leaked radio reconnects forever and holds the proxy’s one client slot').toBe(true);
  });

  it('is a no-op where no central was installed', async () => {
    await expect(closeBleCentral(scratchEnvironment())).resolves.toBeUndefined();
    await expect(closeBleCentral(undefined)).resolves.toBeUndefined();
  });
});

describe('a radio that is an ESP32', () => {
  function esphomeRig() {
    const lines: ProxyLine[] = [];
    const device = new FakeEsphomeDevice({ addresses: [], encryptionKey: ESPHOME_KEY });
    return {
      lines,
      device,
      log: (level: string, message: string, fields?: Record<string, unknown>) =>
        lines.push({ level, message, ...(fields ? { fields } : {}) }),
      openEsphome: (async (options: Parameters<typeof EsphomeClient.open>[0]) =>
        await EsphomeClient.open({ ...options, openSocket: async () => device.socket })) as never,
    };
  }

  it('installs the central and says which stack is driving the radio', async () => {
    const rig = esphomeRig();
    const environment = scratchEnvironment();

    const installed = await installBleCentral({
      environment,
      radio: { kind: 'esphome', esphome: { host: 'esp32-ble.example.net', port: 6053, encryptionKey: ESPHOME_KEY } },
      log: rig.log as never,
      openEsphome: rig.openEsphome,
    });

    expect(installed).toBe('esphome');
    expect(environment.has(Ble)).toBe(true);
    const configured = rig.lines.find(line => line.message === 'BLE central configured');
    expect(configured?.fields?.driver).toMatch(/ESPHome/);
    expect(configured?.fields?.device).toBe('esphome-proxy');
  });

  it('does not refuse a Bluetooth-only commission before the board has been asked to scan', async () => {
    const rig = esphomeRig();
    const environment = scratchEnvironment();
    await installBleCentral({
      environment,
      radio: { kind: 'esphome', esphome: { host: 'esp32-ble.example.net', port: 6053, encryptionKey: ESPHOME_KEY } },
      log: rig.log as never,
      openEsphome: rig.openEsphome,
    });

    const snapshot = bleRadioSnapshot(environment, 'esphome');

    expect(snapshot?.state).toBe('unknown');
    expect(await bleOnlyFault(() => snapshot)).toBeUndefined();
    await closeBleCentral(environment);
  });

  it('is closed again by closeBleCentral, so a retried bootstrap does not leave it dialling', async () => {
    const rig = esphomeRig();
    const environment = scratchEnvironment();
    let ended = false;
    rig.device.socket.onClose(() => {
      ended = true;
    });

    await installBleCentral({
      environment,
      radio: { kind: 'esphome', esphome: { host: 'esp32-ble.example.net', port: 6053, encryptionKey: ESPHOME_KEY } },
      log: rig.log as never,
      openEsphome: rig.openEsphome,
    });

    await closeBleCentral(environment);

    expect(ended).toBe(true);
  });

  it('warns, once and out loud, when the device has no api encryption key', async () => {
    const lines: ProxyLine[] = [];
    const device = new FakeEsphomeDevice({ addresses: [] });

    await installBleCentral({
      environment: scratchEnvironment(),
      radio: { kind: 'esphome', esphome: { host: 'esp32-ble.example.net', port: 6053 } },
      log: ((level: string, message: string, fields?: Record<string, unknown>) =>
        lines.push({ level, message, ...(fields ? { fields } : {}) })) as never,
      openEsphome: (async (options: Parameters<typeof EsphomeClient.open>[0]) =>
        await EsphomeClient.open({ ...options, openSocket: async () => device.socket })) as never,
    });

    expect(lines.some(line => line.level === 'warn' && /no api encryption key/.test(line.message))).toBe(true);
  });

  it('keeps dialling a board that was not answering at boot, instead of giving up on BLE', async () => {
    const rig = esphomeRig();
    const environment = scratchEnvironment();
    let dials = 0;

    const installed = await installBleCentral({
      environment,
      radio: { kind: 'esphome', esphome: { host: 'esp32-ble.example.net', port: 6053, encryptionKey: ESPHOME_KEY } },
      log: rig.log as never,
      openEsphome: (async () => {
        dials++;
        throw new Error('EHOSTUNREACH');
      }) as never,
    });

    expect(installed).toBe('esphome');
    expect(environment.get(Ble)).toBeInstanceOf(ReeveBleProxy);
    await vi.waitFor(() => expect(dials).toBeGreaterThan(1), { timeout: 8_000, interval: 50 });
  });

  it('says BLE is unavailable rather than reporting the central as configured', async () => {
    const rig = esphomeRig();

    await installBleCentral({
      environment: scratchEnvironment(),
      radio: { kind: 'esphome', esphome: { host: 'esp32-ble.example.net', port: 6053, encryptionKey: ESPHOME_KEY } },
      log: rig.log as never,
      openEsphome: (async () => {
        throw new Error('EHOSTUNREACH');
      }) as never,
    });

    const warned = rig.lines.find(line => /could not be reached/.test(line.message));
    expect(warned?.level).toBe('warn');
    expect(rig.lines.some(line => line.message === 'BLE central configured')).toBe(false);
  });

  it('picks the board up once it boots, without restarting the adapter', async () => {
    const board = new FakeEsphomeDevice({ addresses: [], encryptionKey: ESPHOME_KEY, powered: false });
    const lines: ProxyLine[] = [];

    await installBleCentral({
      environment: scratchEnvironment(),
      radio: { kind: 'esphome', esphome: { host: 'esp32-ble.example.net', port: 6053, encryptionKey: ESPHOME_KEY } },
      log: ((level: string, message: string, fields?: Record<string, unknown>) =>
        lines.push({ level, message, ...(fields ? { fields } : {}) })) as never,
      openEsphome: (async (options: Parameters<typeof EsphomeClient.open>[0]) =>
        await EsphomeClient.open({ ...options, openSocket: board.dial })) as never,
    });

    board.powerOn();

    await vi.waitFor(() => expect(lines.some(line => /answered at last/.test(line.message))).toBe(true), {
      timeout: 8_000,
      interval: 50,
    });
  });

  it('never puts the encryption key in a log line', async () => {
    const rig = esphomeRig();
    await installBleCentral({
      environment: scratchEnvironment(),
      radio: { kind: 'esphome', esphome: { host: 'esp32-ble.example.net', port: 6053, encryptionKey: ESPHOME_KEY } },
      log: rig.log as never,
      openEsphome: rig.openEsphome,
    });

    expect(JSON.stringify(rig.lines)).not.toContain(Buffer.from(ESPHOME_KEY).toString('base64'));
  });

  it('opens the link again when the board drops it, instead of holding a dead radio forever', async () => {
    const opened: FakeEsphomeDevice[] = [];
    const lines: ProxyLine[] = [];
    const openEsphome = (async (options: Parameters<typeof EsphomeClient.open>[0]) => {
      const device = new FakeEsphomeDevice({ addresses: [], encryptionKey: ESPHOME_KEY });
      opened.push(device);
      return await EsphomeClient.open({ ...options, openSocket: async () => device.socket });
    }) as never;

    await installBleCentral({
      environment: scratchEnvironment(),
      radio: { kind: 'esphome', esphome: { host: 'esp32-ble.example.net', port: 6053, encryptionKey: ESPHOME_KEY } },
      log: ((level: string, message: string, fields?: Record<string, unknown>) =>
        lines.push({ level, message, ...(fields ? { fields } : {}) })) as never,
      openEsphome,
    });
    expect(opened).toHaveLength(1);

    opened[0]!.end('the ESP32 rebooted');
    await vi.waitFor(() => expect(opened.length).toBeGreaterThan(1), { timeout: 8_000, interval: 50 });
  });
});
