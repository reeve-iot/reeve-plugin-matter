import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { BootstrapEnvVars, loadConfig, type AdapterConfig } from '../../src/config.js';
import { run, type RunHandle } from '../../src/main.js';
import { MatterDataKind } from '../../src/protocol/matterSessionFrames.js';
import { MockGateway } from './MockGateway.js';

let gateway: MockGateway;
let handle: RunHandle | undefined;

function configFor(gw: MockGateway, extra: Record<string, string> = {}): AdapterConfig {
  return loadConfig({
    [BootstrapEnvVars.GatewayUrl]: gw.url('inst-started'),
    [BootstrapEnvVars.WorkloadToken]: 'rwt_e2e',
    [BootstrapEnvVars.InstanceId]: 'inst-started',
    Matter__HealthIntervalMs: '1000',
    Matter__ControllerPort: '0',
    ...extra,
  });
}

beforeEach(async () => {
  gateway = await MockGateway.start();
});

afterEach(async () => {
  await handle?.stop();
  handle = undefined;
  await gateway.stop();
});

describe('the adapter-start announcement', () => {
  it('reaches the wire as a matterAdapterStarted DATA frame once the controller is ready', async () => {
    const startedAt = Date.now();
    handle = run(configFor(gateway));

    await gateway.waitFor(
      'an adapter-started frame',
      () => gateway.customData(MatterDataKind.AdapterStarted).length > 0,
    );

    const frames = gateway.customData(MatterDataKind.AdapterStarted);
    expect(frames).toHaveLength(1);
    const payload = frames[0]!.payload as Record<string, unknown>;

    expect(typeof payload['processId']).toBe('string');
    expect(String(payload['processId']).length).toBeGreaterThan(0);
    expect(String(payload['startedAtUtc'])).toMatch(/^\d{4}-\d{2}-\d{2}T.*Z$/);

    expect(Date.now() - startedAt).toBeLessThan(10_000);
  });

  it('is withheld while the controller is not ready, and sent once it is', async () => {
    gateway.kv.answer = false;
    handle = run(configFor(gateway, { Matter__KvRequestTimeoutMs: '300' }));
    await handle.storageReady;
    await gateway.waitFor('a health frame', () => gateway.healths.length > 0);
    await new Promise(resolve => setTimeout(resolve, 500));
    expect(gateway.customData(MatterDataKind.AdapterStarted)).toHaveLength(0);

    gateway.kv.answer = true;

    await gateway.waitFor(
      'the announcement once the storage retry succeeds',
      () => gateway.customData(MatterDataKind.AdapterStarted).length > 0,
      30_000,
    );
  }, 40_000);

  it('carries one id for the process, so a reconnect is not mistaken for a restart', async () => {
    handle = run(configFor(gateway));

    await gateway.waitFor(
      'the first adapter-started frame',
      () => gateway.customData(MatterDataKind.AdapterStarted).length > 0,
    );
    const first = gateway.customData(MatterDataKind.AdapterStarted)[0]!.payload as Record<string, unknown>;

    gateway.dropLatest();

    await gateway.waitFor(
      'the announcement to be repeated on the new session',
      () => gateway.customData(MatterDataKind.AdapterStarted).length > 1,
      15_000,
    );
    const second = gateway.customData(MatterDataKind.AdapterStarted)[1]!.payload as Record<string, unknown>;

    expect(second['processId']).toBe(first['processId']);
    expect(second['startedAtUtc']).toBe(first['startedAtUtc']);
  });
});
