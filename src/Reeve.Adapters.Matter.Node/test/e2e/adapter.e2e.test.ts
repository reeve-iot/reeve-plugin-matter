import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { BootstrapEnvVars, ConfigError, loadConfig, type AdapterConfig } from '../../src/config.js';
import { run, type RunHandle, type RunHooks } from '../../src/main.js';
import type { HostInterfaces } from '../../src/matter/mdnsInterface.js';
import { MatterCommandKind, MatterDataKind } from '../../src/protocol/matterSessionFrames.js';
import { MockGateway } from './MockGateway.js';

let gateway: MockGateway;
let handle: RunHandle | undefined;

type ReeveGatewayContract = { protocol: Record<string, string>; apiSchema?: string };

function reeveGatewayContract(): ReeveGatewayContract {
  const manifest = JSON.parse(
    readFileSync(fileURLToPath(new URL('../../../../reeve-plugin.json', import.meta.url)), 'utf8'),
  ) as { deployment: { workloads: { id: string; extensions?: { reeve?: ReeveGatewayContract } }[] } };

  const workload = manifest.deployment.workloads.find(w => w.id === 'matter-adapter');
  expect(workload, 'matter-adapter workload not found in reeve-plugin.json').toBeTruthy();
  const reeve = workload!.extensions?.reeve;
  expect(reeve, 'matter-adapter declares no extensions.reeve namespace in reeve-plugin.json').toBeTruthy();
  return reeve!;
}

function configFor(gw: MockGateway, overrides: Record<string, string> = {}): AdapterConfig {
  return loadConfig({
    [BootstrapEnvVars.GatewayUrl]: gw.url('inst-1'),
    [BootstrapEnvVars.WorkloadToken]: 'rwt_e2e',
    [BootstrapEnvVars.InstanceId]: 'inst-1',
    [BootstrapEnvVars.AppVersion]: '9.9.9',
    [BootstrapEnvVars.SpecHash]: 'spec-hash',
    Matter__HealthIntervalMs: '1000',
    Matter__ControllerPort: '0',
    Matter__StoragePath: `/tmp/reeve-matter-test/${process.pid}-adapter-e2e`,
    ...overrides,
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

describe('adapter ↔ gateway, over a real socket', () => {
  it('connects, presents the bearer token in a header, and completes the handshake', async () => {
    handle = run(configFor(gateway));
    await gateway.waitFor('a HELLO', () => gateway.framesOfType('hello').length > 0);

    const connection = gateway.connections[0]!;
    expect(connection.authorization).toBe('Bearer rwt_e2e');
    expect(connection.url).not.toContain('rwt_e2e');

    const hello = gateway.framesOfType('hello')[0]!.payload as Record<string, unknown>;
    expect(hello['instanceId']).toBe('inst-1');
    expect(hello['appVersion']).toBe('9.9.9');
    expect(hello['specHash']).toBe('spec-hash');
    expect(hello['protocol']).toEqual(reeveGatewayContract().protocol);
    expect('apiSchema' in hello).toBe(false);
  });

  it('reports the injected pair contract in HELLO, and nothing when none is injected', async () => {
    handle = run(configFor(gateway, { [BootstrapEnvVars.ApiSchema]: '2' }));
    await gateway.waitFor('a HELLO', () => gateway.framesOfType('hello').length > 0);

    const hello = gateway.framesOfType('hello')[0]!.payload as Record<string, unknown>;
    expect(hello['apiSchema']).toBe('2');
    expect(hello['protocol']).toEqual({ version: '1', minSupported: '1' });

    expect(reeveGatewayContract().apiSchema).toBe('2');
  });

  it('pushes a snapshot before any incremental DATA', async () => {
    handle = run(configFor(gateway));
    await gateway.waitFor('a snapshot', () => gateway.snapshots.length > 0);

    const firstSnapshotIndex = gateway.frames.findIndex(f => f.type === 'snapshot');
    const firstDataIndex = gateway.frames.findIndex(f => f.type === 'data');
    expect(firstSnapshotIndex).toBeGreaterThanOrEqual(0);
    if (firstDataIndex >= 0) {
      expect(firstSnapshotIndex).toBeLessThan(firstDataIndex);
    }
    expect(gateway.snapshots[0]).toEqual({ devices: [], states: [] });
  });

  it('heartbeats health as ONLINE once storage is up and every op is served', async () => {
    handle = run(configFor(gateway));
    await handle.storageReady;
    await gateway.waitFor('a health frame after storage bootstrap', () =>
      gateway.healths.some(h => h.status === 'Online'),
    );

    const health = gateway.healths.at(-1)!;
    expect(health.adapterType).toBe('matter');
    expect(health.instanceId).toBe('inst-1');
    expect(health.status).toBe('Online');
    expect(health.lastErrorMessage ?? '').toBe('');
    expect(health.version).toBe('9.9.9');
    expect(health.capabilities).toEqual(handle!.owner.implementedKinds);
    expect([...health.capabilities!].sort()).toEqual(Object.values(MatterCommandKind).sort());
    expect(health.metadata).toMatchObject({ stack: 'matter.js' });
  });

  it('reports storage-not-hydrated ahead of not-implemented when the plugin does not answer', async () => {
    gateway.kv.answer = false;
    handle = run(configFor(gateway, { Matter__KvRequestTimeoutMs: '300' }));
    await handle.storageReady;
    await gateway.waitFor('a health frame', () => gateway.healths.length > 0);

    const health = gateway.healths.at(-1)!;
    expect(health.status).toBe('Degraded');
    expect(health.lastErrorMessage).toMatch(/storage has not been hydrated/i);
  });

  it('never puts the workload token in a health frame', async () => {
    handle = run(configFor(gateway));
    await gateway.waitFor('a health frame', () => gateway.healths.length > 0);
    expect(JSON.stringify(gateway.healths)).not.toContain('rwt_e2e');
  });

  it('keeps heartbeating health on its cadence', async () => {
    handle = run(configFor(gateway, { Matter__HealthIntervalMs: '1000' }));
    await gateway.waitFor('three health frames', () => gateway.healths.length >= 3, 4000);
    expect(gateway.healths.length).toBeGreaterThanOrEqual(3);
  });

  it('publishes health immediately after the handshake, not one cadence later', async () => {
    handle = run(configFor(gateway, { Matter__HealthIntervalMs: '600000' }));
    await gateway.waitFor('a health frame without waiting for the cadence', () => gateway.healths.length > 0, 5000);
    expect(gateway.healths[0]!.status).toBe('Degraded');
  });

  it('republishes health after a reconnect, again without waiting for the cadence', async () => {
    handle = run(configFor(gateway, { Matter__HealthIntervalMs: '600000' }));
    await gateway.waitFor('the first health frame', () => gateway.healths.length >= 1, 5000);
    const before = gateway.healths.length;

    gateway.dropLatest();

    await gateway.waitFor('a second connection', () => gateway.connections.length >= 2, 10_000);
    await gateway.waitFor('health again after reconnect', () => gateway.healths.length > before, 10_000);
  });

  it('answers every command kind with a correlated response', async () => {
    handle = run(configFor(gateway));
    await gateway.waitFor('the handshake', () => gateway.snapshots.length > 0);

    for (const [index, kind] of Object.values(MatterCommandKind).entries()) {
      gateway.sendCommand({ commandKind: kind, correlationId: `corr-${index}` });
    }

    await gateway.waitFor(
      'a response per command',
      () => gateway.commandResponses.length >= Object.values(MatterCommandKind).length,
    );

    for (const [index, kind] of Object.values(MatterCommandKind).entries()) {
      const response = gateway.commandResponses.find(r => r.correlationId === `corr-${index}`);
      expect(response, `no response for ${kind}`).toBeDefined();
      expect(response!.success, kind).toBe(false);
      const implemented = handle!.owner.implementedKinds.includes(kind);
      expect(response!.errorCode, kind).toBe(implemented ? 'invalid_payload' : 'not_implemented');
    }
  });

  it('answers an unrecognized command kind distinctly, rather than dropping it', async () => {
    handle = run(configFor(gateway));
    await gateway.waitFor('the handshake', () => gateway.snapshots.length > 0);

    gateway.sendCommand({ commandKind: 'matter.from.the.future', correlationId: 'corr-x' });
    await gateway.waitFor('a response', () =>
      gateway.commandResponses.some(r => r.correlationId === 'corr-x'),
    );

    const response = gateway.commandResponses.find(r => r.correlationId === 'corr-x')!;
    expect(response.errorCode).toBe('unknown_command_kind');
  });

  it('reconnects after an abrupt drop and re-sends the snapshot', async () => {
    handle = run(configFor(gateway));
    await gateway.waitFor('the first handshake', () => gateway.snapshots.length === 1);

    gateway.dropLatest();

    await gateway.waitFor('a second connection', () => gateway.connections.length >= 2, 10_000);
    await gateway.waitFor('a second snapshot', () => gateway.snapshots.length >= 2, 10_000);
    expect(gateway.snapshots.length).toBeGreaterThanOrEqual(2);
  });

  it('re-reads the token from the environment on reconnect', async () => {
    const previous = process.env[BootstrapEnvVars.WorkloadToken];
    try {
      process.env[BootstrapEnvVars.WorkloadToken] = 'rwt_e2e';
      handle = run(configFor(gateway));
      await gateway.waitFor('the first handshake', () => gateway.snapshots.length === 1);

      process.env[BootstrapEnvVars.WorkloadToken] = 'rwt_rotated';
      gateway.dropLatest();

      await gateway.waitFor('a second connection', () => gateway.connections.length >= 2, 10_000);
      expect(gateway.connections[1]!.authorization).toBe('Bearer rwt_rotated');
    } finally {
      if (previous === undefined) delete process.env[BootstrapEnvVars.WorkloadToken];
      else process.env[BootstrapEnvVars.WorkloadToken] = previous;
    }
  });

  it('emits a custom-dataKind frame down the live socket', async () => {
    handle = run(configFor(gateway));
    await gateway.waitFor('the handshake', () => gateway.snapshots.length > 0);

    const sent = await handle.emitData({ nodeId: '42', icdCounter: 1 }, MatterDataKind.IcdCheckin);
    expect(sent).toBe(true);

    await gateway.waitFor(
      'the ICD check-in frame',
      () => gateway.customData(MatterDataKind.IcdCheckin).length > 0,
    );
    const frame = gateway.customData(MatterDataKind.IcdCheckin)[0]!;
    expect(frame.payload).toMatchObject({ nodeId: '42', icdCounter: 1 });
  });

  it('publishes Offline on shutdown before closing the socket', async () => {
    handle = run(configFor(gateway));
    await gateway.waitFor('a health frame', () => gateway.healths.length > 0);

    await handle.stop();
    handle = undefined;

    await gateway.waitFor(
      'an Offline health frame',
      () => gateway.healths.some(h => h.status === 'Offline'),
    );
  });
});

describe('the mDNS interface the adapter actually binds', () => {
  const HOST: HostInterfaces = {
    lo: [{ address: '127.0.0.1', netmask: '255.0.0.0', family: 'IPv4', mac: '00:00:00:00:00:00', internal: true, cidr: '127.0.0.1/8' }],
    cali00000000: [{ address: '192.0.2.191', netmask: '255.255.255.255', family: 'IPv4', mac: 'ee:ee:ee:ee:ee:ee', internal: false, cidr: '192.0.2.191/32' }],
    'eth0.10': [{ address: '198.51.100.12', netmask: '255.255.255.0', family: 'IPv4', mac: '02:00:00:00:00:30', internal: false, cidr: '198.51.100.12/24' }],
  };

  function startedLine(lines: string[]): Record<string, unknown> {
    const found = lines
      .map(l => { try { return JSON.parse(l) as Record<string, unknown>; } catch { return undefined; } })
      .find(o => o?.['message'] === 'adapter started');
    expect(found, '"adapter started" was never logged').toBeTruthy();
    return found!;
  }

  async function logsOf(config: AdapterConfig, hooks: RunHooks = {}): Promise<string[]> {
    const lines: string[] = [];
    const original = console.log;
    console.log = (line: unknown) => { lines.push(String(line)); };
    try {
      handle = run(config, hooks);
      await gateway.waitFor('a HELLO', () => gateway.framesOfType('hello').length > 0);
    } finally {
      console.log = original;
    }
    return lines;
  }

  it('reports the configured interface', async () => {
    const lines = await logsOf(configFor(gateway, { MATTER_MDNS_SCOPE: 'interface', Matter__MdnsNetworkInterface: 'eth0.10' }));
    const started = startedLine(lines);
    expect(started['mdnsNetworkInterface']).toBe('eth0.10');
    expect(started['heapSizeLimitMiB']).toEqual(expect.any(Number));
    expect(started['heapSizeLimitMiB']).toBeGreaterThan(0);
    expect(started['heapFlag']).toEqual(expect.any(String));
    expect(started['nodeOptions']).toBeUndefined();
  });

  it('reports the interface resolved from the subnet, not the raw env field', async () => {
    const lines = await logsOf(configFor(gateway, { MATTER_MDNS_SCOPE: 'subnet', Matter__MdnsNetworkSubnet: '198.51.100.0/24' }), {
      listInterfaces: () => HOST,
    });
    expect(startedLine(lines)['mdnsNetworkInterface']).toBe('eth0.10');
  });

  it('refuses to start, before connecting, when no interface is on the subnet', () => {
    const start = () => run(configFor(gateway, { MATTER_MDNS_SCOPE: 'subnet', Matter__MdnsNetworkSubnet: '203.0.113.0/24' }), { listInterfaces: () => HOST });
    expect(start).toThrowError(ConfigError);
    expect(start).toThrowError(/203\.0\.113\.0\/24.*cali00000000.*eth0\.10/);
    expect(gateway.framesOfType('hello')).toHaveLength(0);
  });

  it('says so plainly when nothing identifies an interface', async () => {
    const lines = await logsOf(configFor(gateway), { listInterfaces: () => HOST });
    expect(String(startedLine(lines)['mdnsNetworkInterface'])).toContain('unset');
  });
});
