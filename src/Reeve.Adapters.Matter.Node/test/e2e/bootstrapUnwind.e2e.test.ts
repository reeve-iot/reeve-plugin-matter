import { createSocket } from 'node:dgram';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { BootstrapEnvVars, loadConfig, type AdapterConfig } from '../../src/config.js';
import { run, type RunHandle } from '../../src/main.js';
import { MockGateway } from './MockGateway.js';

vi.mock('../../src/matter/inboundSessions.js', async importOriginal => {
  const actual = await importOriginal<typeof import('../../src/matter/inboundSessions.js')>();
  return {
    ...actual,
    installInboundPostureReconciler: () => {
      throw new Error('injected: the inbound posture reconciler could not be installed');
    },
  };
});

const bleCalls = vi.hoisted(() => [] as string[]);

vi.mock('../../src/matter/ble.js', async importOriginal => {
  const actual = await importOriginal<typeof import('../../src/matter/ble.js')>();
  return {
    ...actual,
    installBleCentral: async (options: Parameters<typeof actual.installBleCentral>[0]) => {
      bleCalls.push('install');
      return actual.installBleCentral(options);
    },
    closeBleCentral: async (environment: Parameters<typeof actual.closeBleCentral>[0]) => {
      bleCalls.push('close');
      return actual.closeBleCentral(environment);
    },
  };
});

let gateway: MockGateway;
let handle: RunHandle | undefined;

async function freePort(): Promise<number> {
  const socket = createSocket('udp6');
  await new Promise<void>(resolve => socket.bind(0, '::', resolve));
  const { port } = socket.address();
  await new Promise<void>(resolve => socket.close(resolve));
  return port;
}

function portIsFree(port: number): Promise<boolean> {
  return new Promise(resolve => {
    const socket = createSocket({ type: 'udp6', reuseAddr: false });
    socket.once('error', () => resolve(false));
    socket.bind(port, '::', () => socket.close(() => resolve(true)));
  });
}

function configFor(gw: MockGateway, port: number): AdapterConfig {
  return loadConfig({
    [BootstrapEnvVars.GatewayUrl]: gw.url('inst-unwind'),
    [BootstrapEnvVars.WorkloadToken]: 'rwt_e2e',
    [BootstrapEnvVars.InstanceId]: 'inst-unwind',
    [BootstrapEnvVars.AppVersion]: '9.9.9',
    [BootstrapEnvVars.SpecHash]: 'spec-hash',
    Matter__HealthIntervalMs: '1000',
    Matter__ControllerPort: String(port),
    Matter__StoragePath: `/tmp/reeve-matter-test/${process.pid}-bootstrap-unwind`,
  });
}

beforeEach(async () => {
  bleCalls.length = 0;
  gateway = await MockGateway.start();
});

afterEach(async () => {
  await handle?.stop();
  handle = undefined;
  await gateway.stop();
});

describe('a bootstrap that fails after the controller node started', () => {
  it('closes that node, so the retry has a port to bind', async () => {
    const port = await freePort();
    expect(await portIsFree(port), 'the port must be free before the adapter starts').toBe(true);

    handle = run(configFor(gateway, port));
    await handle.storageReady;

    await gateway.waitFor('a degraded health frame', () =>
      gateway.healths.some(health => health.status === 'Degraded'),
    );

    expect(
      await portIsFree(port),
      'the started node was left holding the controller port; every later retry fails to bind',
    ).toBe(true);
  });

  it('closes the BLE central it installed before the retry installs another', async () => {
    handle = run(configFor(gateway, await freePort()));
    await handle.storageReady;
    await gateway.waitFor('the first attempt to install a central', () => bleCalls.includes('install'));

    gateway.dropLatest();
    await gateway.waitFor(
      'a second bootstrap attempt',
      () => bleCalls.filter(call => call === 'install').length >= 2,
      30_000,
    );

    const first = bleCalls.indexOf('install');
    const second = bleCalls.indexOf('install', first + 1);
    expect(
      bleCalls.slice(first, second),
      'the retry installed a second central while the first was still dialling the proxy',
    ).toContain('close');
  });
});
