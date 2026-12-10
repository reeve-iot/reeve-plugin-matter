import { Environment, LogLevel, Logger, ServerNode, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { BootstrapEnvVars, loadConfig, type AdapterConfig } from '../../src/config.js';
import { installLogBridge } from '../../src/matter/environment.js';
import { run, type RunHandle } from '../../src/main.js';
import { MatterCommandKind, MatterDataKind } from '../../src/protocol/matterSessionFrames.js';
import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { MockGateway } from './MockGateway.js';
import { closeAll, type Closeable } from './teardown.js';

let gateway: MockGateway;
let handle: RunHandle | undefined;
const teardown: Closeable[] = [];

function configFor(gw: MockGateway, overrides: Record<string, string> = {}): AdapterConfig {
  return loadConfig({
    [BootstrapEnvVars.GatewayUrl]: gw.url('inst-kv'),
    [BootstrapEnvVars.WorkloadToken]: 'rwt_kv',
    [BootstrapEnvVars.InstanceId]: 'inst-kv',
    [BootstrapEnvVars.AppVersion]: '9.9.9',
    [BootstrapEnvVars.SpecHash]: 'spec-hash',
    Matter__HealthIntervalMs: '600000',
    Matter__KvRequestTimeoutMs: '2000',
    Matter__ControllerPort: '0',
    ...overrides,
  });
}

beforeEach(async () => {
  gateway = await MockGateway.start();
});

afterEach(async () => {
  await handle?.stop();
  handle = undefined;
  await closeAll(teardown);
  await gateway.stop();
}, 150_000);

describe('the reverse KV RPC', () => {
  it('completes a storage round trip WHILE a command handler is blocked on it', async () => {
    handle = run(configFor(gateway));
    await handle.storageReady;
    const store = handle.store;
    expect(store, 'the store must exist once storageReady resolves').toBeDefined();

    const generationBefore = gateway.kv.currentGeneration;

    let handlerFinished = false;
    handle.owner.register(MatterCommandKind.Commission, async cmd => {
      const driver = store!.memoryFor('reeve-matter');
      driver.set(['fabrics'], 'fabrics', [{ fabricId: 7n }]);
      store!.markDirty();
      await store!.flush();
      handlerFinished = true;
      return { correlationId: cmd.correlationId, success: true };
    });

    gateway.sendCommand({ commandKind: MatterCommandKind.Commission, correlationId: 'commission-1' });

    await gateway.waitFor(
      'the blocked handler to complete a storage write and answer',
      () => gateway.commandResponses.some(r => r.correlationId === 'commission-1'),
      8000,
    );
    expect(handlerFinished).toBe(true);
    expect(gateway.kv.currentGeneration).toBeGreaterThan(generationBefore);
    expect(
      gateway.kv.storedText,
      'the persisted store must carry what the blocked handler wrote',
    ).toContain('fabrics');

    handle.owner.register(MatterCommandKind.ClusterRead, cmd => ({
      correlationId: cmd.correlationId,
      success: true,
    }));
    gateway.sendCommand({ commandKind: MatterCommandKind.ClusterRead, correlationId: 'after-1' });
    await gateway.waitFor('a command after the storage write', () =>
      gateway.commandResponses.some(r => r.correlationId === 'after-1'),
    );
  });

  it('loads at boot, saves what matter.js writes, and a fresh process reads it back', async () => {
    handle = run(configFor(gateway));
    await handle.storageReady;

    const loads = gateway.kv.requests.filter(r => r.op === 'load');
    expect(loads.length, 'exactly one load per process, at boot').toBe(1);
    expect(gateway.kv.storedBytes, 'nothing stored before the first write').toBeUndefined();

    const store = handle.store!;
    const generationBeforeWrite = gateway.kv.currentGeneration;
    store.memoryFor('reeve-matter').set(['certificates'], 'rootKeyPair', new Uint8Array([1, 2, 3]));
    store.markDirty();
    await store.flush();
    expect(gateway.kv.currentGeneration).toBe(generationBeforeWrite + 1);

    await handle.stop();
    handle = run(configFor(gateway));
    await handle.storageReady;

    const restored = handle.store!.memoryFor('reeve-matter').get(['certificates'], 'rootKeyPair');
    expect(restored).toBeInstanceOf(Uint8Array);
    expect([...(restored as Uint8Array)]).toEqual([1, 2, 3]);
    expect(handle.store!.currentGeneration).toBe(gateway.kv.currentGeneration);
  });

  it('answers the intercepted reply with an ACK and a COMMAND_RESPONSE', async () => {
    handle = run(configFor(gateway));
    await handle.storageReady;

    const kvRequestId = gateway.kv.requests[0]!.requestId;
    await gateway.waitFor('a command response for the kv reply', () =>
      gateway.commandResponses.some(r => r.correlationId === kvRequestId),
    );
    const response = gateway.commandResponses.find(r => r.correlationId === kvRequestId)!;
    expect(response.success).toBe(true);
    expect(gateway.framesOfType('ack').length).toBeGreaterThan(0);
  });

  it('never sends a kv request before the snapshot', async () => {
    handle = run(configFor(gateway));
    await handle.storageReady;

    const snapshotIndex = gateway.frames.findIndex(f => f.type === 'snapshot');
    const kvIndex = gateway.frames.findIndex(
      f => f.type === 'data' && f.dataKind === MatterDataKind.KvRequest,
    );
    expect(snapshotIndex).toBeGreaterThanOrEqual(0);
    expect(kvIndex).toBeGreaterThan(snapshotIndex);
  });

  it('flushes a pending debounced write at shutdown', async () => {
    handle = run(configFor(gateway));
    await handle.storageReady;

    handle.store!.memoryFor('reeve-matter').set(['nodes'], 'peer', 'value');
    handle.store!.markDirty();
    expect(gateway.kv.currentGeneration).toBe(0);

    await handle.stop();
    handle = undefined;
    expect(gateway.kv.currentGeneration, 'stop() must flush before closing the socket').toBe(1);
  });

  it('does not hang shutdown when the plugin has stopped answering', async () => {
    handle = run(configFor(gateway, { Matter__KvRequestTimeoutMs: '200' }));
    await handle.storageReady;

    handle.store!.memoryFor('reeve-matter').set(['a'], 'k', 'pending');
    handle.store!.markDirty();

    gateway.kv.answer = false;

    const started = Date.now();
    await handle.stop();
    handle = undefined;
    const elapsed = Date.now() - started;

    expect(elapsed, 'shutdown must be bounded when storage cannot be written').toBeLessThan(4000);
  });

  it('bounds the shutdown flush even when the store keeps retrying', async () => {
    handle = run(configFor(gateway, { Matter__KvRequestTimeoutMs: '60000' }));
    await handle.storageReady;

    handle.store!.memoryFor('reeve-matter').set(['a'], 'k', 'pending');
    handle.store!.markDirty();
    gateway.kv.answer = false;

    const started = Date.now();
    await handle.stop();
    handle = undefined;
    const elapsed = Date.now() - started;

    expect(elapsed, 'the shutdown flush must be bounded by the budget, not by the request timeout').toBeLessThan(
      9000,
    );
  }, 30_000);

  it('stops issuing storage loads once stopped', async () => {
    gateway.kv.answer = false;
    handle = run(configFor(gateway, { Matter__KvRequestTimeoutMs: '200' }));
    await handle.storageReady;

    await handle.stop();
    handle = undefined;

    const after = gateway.kv.requests.length;
    await new Promise(resolve => setTimeout(resolve, 500));
    expect(gateway.kv.requests.length, 'no storage request may be issued after stop()').toBe(after);
  });

  it('fails an in-flight request the moment the socket dies, without waiting out the timeout', async () => {
    gateway.kv.answer = false;
    handle = run(configFor(gateway, { Matter__KvRequestTimeoutMs: '60000' }));
    await gateway.waitFor('a kv request in flight', () => gateway.kv.requests.length > 0);

    const started = Date.now();
    gateway.dropLatest();
    await handle.storageReady;
    expect(Date.now() - started, 'the in-flight load must fail on the drop, not on the timeout').toBeLessThan(
      10_000,
    );
  }, 30_000);

  it('survives a hydration failure the RPC calls terminal, names it in health, and recovers', async () => {
    const fatals: Error[] = [];
    gateway.kv.failNextWith = 'malformed_request';
    handle = run(configFor(gateway, { Matter__KvRequestTimeoutMs: '500' }), {
      onStorageFatal: error => fatals.push(error),
    });
    await handle.storageReady;

    expect(fatals, 'a boot-time read failure must NOT exit the process').toEqual([]);

    await gateway.waitFor('a health frame naming the terminal reason', () =>
      gateway.healths.some(h => /malformed/i.test(h.lastErrorMessage ?? '')),
    );
    expect(gateway.healths.at(-1)!.status).toBe('Degraded');

    gateway.dropLatest();
    await gateway.waitFor('storage hydrated after the plugin recovered', () => handle?.store !== undefined, 15_000);
    expect(handle.store, 'the adapter must pick the store up once the plugin answers').toBeDefined();
  }, 30_000);

  it('stops the process when a DIFFERENT writer owns the store', async () => {
    const fatals: Error[] = [];
    handle = run(configFor(gateway), { onStorageFatal: error => fatals.push(error) });
    await handle.storageReady;

    gateway.kv.overwriteAs('99999999-9999-9999-9999-999999999999', new Uint8Array([9]));

    handle.store!.memoryFor('reeve-matter').set(['fabrics'], 'fabrics', ['ours']);
    handle.store!.markDirty();
    await handle.store!.flush();

    expect(fatals).toHaveLength(1);
    expect(fatals[0]!.name).toBe('MatterKvConflictError');
    expect(handle.store!.fatalError).toBeDefined();
  });

  it('does NOT stop when the conflict is with our own earlier write', async () => {
    const fatals: Error[] = [];
    handle = run(configFor(gateway), { onStorageFatal: error => fatals.push(error) });
    await handle.storageReady;

    const store = handle.store!;
    store.memoryFor('reeve-matter').set(['a'], 'k', 1);
    store.markDirty();
    await store.flush();
    expect(store.currentGeneration).toBe(1);

    const ourWriter = gateway.kv.requests.at(-1)!.writerId;
    gateway.kv.overwriteAs(ourWriter, gateway.kv.storedBytes!);

    store.memoryFor('reeve-matter').set(['a'], 'k', 2);
    store.markDirty();
    await store.flush();

    expect(fatals, 'our own landed write must not be treated as split brain').toEqual([]);
    expect(store.fatalError).toBeUndefined();
    expect(gateway.kv.currentGeneration).toBe(3);
  });

  it('retries a transient failure and keeps the newest state', async () => {
    handle = run(configFor(gateway));
    await handle.storageReady;

    const store = handle.store!;
    gateway.kv.failNextWith = 'migration_in_progress';

    store.memoryFor('reeve-matter').set(['a'], 'k', 'first');
    store.markDirty();
    const flushing = store.flush();
    store.memoryFor('reeve-matter').set(['a'], 'k2', 'second');
    await flushing;

    expect(gateway.kv.currentGeneration).toBe(1);
    const saved = gateway.kv.requests.filter(r => r.op === 'save');
    expect(saved.length, 'one failed attempt plus one that landed').toBe(2);

    await handle.stop();
    handle = run(configFor(gateway));
    await handle.storageReady;
    const restored = handle.store!.memoryFor('reeve-matter');
    expect(restored.get(['a'], 'k')).toBe('first');
    expect(restored.get(['a'], 'k2'), 'the write made during the backoff survived').toBe('second');
  });

  it('never puts store bytes into a log line or a health frame', async () => {
    handle = run(configFor(gateway));
    await handle.storageReady;

    const store = handle.store!;
    store.memoryFor('reeve-matter').set(['certificates'], 'rootKeyPair', 'SUPER-SECRET-KEY-MATERIAL');
    store.markDirty();
    await store.flush();

    expect(JSON.stringify(gateway.healths)).not.toContain('SUPER-SECRET');
  });
});

describe('a commissioned peer across an adapter restart', () => {
  it('is served again from the compressed store it saved', async () => {
    const dutEnv = new Environment('kv-restart-dut', Environment.default);
    dutEnv.vars.set('storage.path', `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/kv-restart-dut`);
    const dut = await ServerNode.create({
      environment: dutEnv,
      id: 'kv-restart-dut',
      network: { port: 0 },
      commissioning: {
        passcode: 20202021,
        discriminator: nextDiscriminator(E2E_DISCRIMINATOR_SLOTS.kvStorageRestart),
      },
      basicInformation: {
        vendorId: VendorId(0xfff1),
        vendorName: 'Probe',
        productId: 0x8000,
        productName: 'Probe Light',
      },
    });
    const light = await dut.add(OnOffLightDevice, { id: 'light' });
    await dut.start();
    teardown.push({ what: 'the light DUT', close: () => dut.close() });
    const pairingCode = String(
      (dut.state as { commissioning: { pairingCodes: { manualPairingCode: string } } }).commissioning
        .pairingCodes.manualPairingCode,
    );

    handle = run(configFor(gateway, { Matter__KvRequestTimeoutMs: '10000' }));
    await handle.storageReady;
    gateway.sendCommand({
      commandKind: MatterCommandKind.Commission,
      correlationId: 'kv-commission',
      payloadJson: JSON.stringify({ correlationId: 'kv-commission', setupPayload: pairingCode, timeoutSeconds: 60 }),
    });
    await gateway.waitFor(
      'the commissioning to answer',
      () => gateway.commandResponses.some(r => r.correlationId === 'kv-commission'),
      90_000,
    );
    const commissioned = gateway.commandResponses.find(r => r.correlationId === 'kv-commission')!;
    expect(commissioned.success, commissioned.errorMessage).toBe(true);
    const nodeId = /"nodeId":"?(\d+)/.exec(commissioned.payloadJson ?? '')![1]!;

    await handle.stop();
    handle = undefined;
    const persisted = gateway.kv.storedText;
    expect(persisted, 'the store must hold the peer it commissioned').toContain(nodeId);

    await light.set({ onOff: { onOff: true } });
    handle = run(configFor(gateway, { Matter__KvRequestTimeoutMs: '10000' }));
    await handle.storageReady;
    gateway.sendCommand({
      commandKind: MatterCommandKind.ClusterRead,
      correlationId: 'kv-read',
      payloadJson: `{"correlationId":"kv-read","nodeId":${nodeId},"endpointId":1,"clusterId":6,"attributeIds":[0]}`,
    });
    await gateway.waitFor(
      'the read after the restart to answer',
      () => gateway.commandResponses.some(r => r.correlationId === 'kv-read'),
      60_000,
    );
    const read = gateway.commandResponses.find(r => r.correlationId === 'kv-read')!;
    expect(read.success, read.errorMessage).toBe(true);
    const values = JSON.parse((JSON.parse(read.payloadJson!) as { attributeValuesJson: string }).attributeValuesJson) as Record<string, unknown>;
    expect(values['0']).toBe(true);
  }, 240_000);
});

describe('the matter.js log level, from the environment through to matter.js', () => {
  afterEach(() => {
    installLogBridge(() => undefined, 'notice');
  });

  it('carries MATTER_LOG_LEVEL all the way into matter.js own logger', async () => {
    handle = run(configFor(gateway, { MATTER_LOG_LEVEL: 'debug' }));
    await handle.storageReady;

    expect(Logger.level).toBe(LogLevel.DEBUG);
  });

  it('leaves matter.js at NOTICE when nobody asked for more', async () => {
    handle = run(configFor(gateway));
    await handle.storageReady;

    expect(Logger.level).toBe(LogLevel.NOTICE);
  });
});
