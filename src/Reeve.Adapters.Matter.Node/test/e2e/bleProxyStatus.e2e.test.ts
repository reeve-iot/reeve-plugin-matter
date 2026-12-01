import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { BootstrapEnvVars, loadConfig, type AdapterConfig } from '../../src/config.js';
import { run, type RunHandle } from '../../src/main.js';
import { MatterDataKind } from '../../src/protocol/matterSessionFrames.js';
import { MockGateway } from './MockGateway.js';

let gateway: MockGateway;
let handle: RunHandle | undefined;

function configFor(gw: MockGateway, overrides: Record<string, string> = {}): AdapterConfig {
  return loadConfig({
    [BootstrapEnvVars.GatewayUrl]: gw.url('inst-ble-status'),
    [BootstrapEnvVars.WorkloadToken]: 'rwt_e2e',
    [BootstrapEnvVars.InstanceId]: 'inst-ble-status',
    Matter__HealthIntervalMs: '1000',
    Matter__ControllerPort: '0',
    ...overrides,
  });
}

const statuses = () =>
  gateway.customData(MatterDataKind.BleProxyLinkStatus).map(frame => frame.payload as Record<string, unknown>);

beforeEach(async () => {
  gateway = await MockGateway.start();
});

afterEach(async () => {
  await handle?.stop();
  handle = undefined;
  await gateway.stop();
});

describe('the BLE proxy link status on a real socket', () => {
  it('is re-sent unchanged when the session restarts, so a rebound plugin hears the latest state', async () => {
    handle = run(configFor(gateway, {
      MATTER_BLE_SOURCE: 'bleProxy',
      MATTER_BLE_PROXY_ENDPOINT: 'ws://127.0.0.1:1',
      MATTER_BLE_PROXY_TRANSPORT: 'plain',
      MATTER_BLE_PROXY_TOKEN: 'e2e-proxy-token-0123456789abcdef',
    }));
    await handle.storageReady;
    await gateway.waitFor('the first link status', () => statuses().length > 0, 30_000);
    const reported = statuses()[0]!;
    expect(reported).toMatchObject({ isConnected: false });
    expect(reported).not.toHaveProperty('errorReason');

    gateway.dropLatest();

    await gateway.waitFor(
      'the same status on the new session',
      () => statuses().filter(s => s['timestamp'] === reported['timestamp']).length > 1,
      30_000,
    );
  });

  it('reports a ws:// endpoint as refused, without dialling it, while the transport is TLS (the default)', async () => {
    handle = run(configFor(gateway, {
      MATTER_BLE_SOURCE: 'bleProxy',
      MATTER_BLE_PROXY_ENDPOINT: 'ws://127.0.0.1:1',
      MATTER_BLE_PROXY_TOKEN: 'e2e-proxy-token-0123456789abcdef',
    }));
    await gateway.waitFor('a link status', () => statuses().length > 0, 30_000);

    expect(statuses()[0]).toMatchObject({ isConnected: false, errorReason: 'insecure' });
  });

  it.each([
    ['no Bluetooth source', {}],
    ['an ESPHome source', { MATTER_BLE_SOURCE: 'esphome', MATTER_BLE_ESPHOME_HOST: '127.0.0.1:1' }],
  ])('with %s: clears a stale proxy issue by reporting a not-connected link with no reason', async (_, overrides) => {
    handle = run(configFor(gateway, overrides));

    await gateway.waitFor('a link status', () => statuses().length > 0, 30_000);

    expect(statuses()[0]).toMatchObject({ isConnected: false });
    expect(statuses()[0]).not.toHaveProperty('errorReason');
  });
});
