import { createServer, type Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { BootstrapEnvVars, loadConfig, type AdapterConfig } from '../../src/config.js';
import { run, type RunHandle } from '../../src/main.js';
import { MatterCommandKind, MatterDataKind } from '../../src/protocol/matterSessionFrames.js';
import type { ThreadSource } from '../../src/thread/threadSource.js';
import type { ThreadHeartbeat } from '../../src/thread/threadHeartbeat.js';
import { NETWORK_KEY_HEX, VALID_DATASET, VALID_NETWORK_NAME } from '../support/threadDatasets.js';
import { MockGateway } from './MockGateway.js';

let gateway: MockGateway;
let handle: RunHandle | undefined;
let router: Server | undefined;

function configFor(gw: MockGateway, overrides: Record<string, string> = {}): AdapterConfig {
  return loadConfig({
    [BootstrapEnvVars.GatewayUrl]: gw.url('inst-thread'),
    [BootstrapEnvVars.WorkloadToken]: 'rwt_e2e',
    [BootstrapEnvVars.InstanceId]: 'inst-thread',
    Matter__HealthIntervalMs: '1000',
    Matter__ControllerPort: '0',
    Matter__ThreadStatusIntervalSeconds: '1',
    ...overrides,
  });
}

async function standInBorderRouter(): Promise<string> {
  router = createServer((request, response) => {
    if (request.url === '/node') {
      response.writeHead(200, { 'content-type': 'application/json' });
      response.end(JSON.stringify({ state: 'leader', networkName: 'Home', routerCount: 2, baId: 'AABB', extPanId: '1111111122222222' }));
    } else if (request.url === '/node/dataset/active') {
      response.writeHead(200, { 'content-type': 'text/plain' }).end(VALID_DATASET);
    } else if (request.url === '/node/ba-id') {
      response.writeHead(200, { 'content-type': 'application/json' }).end('"AABB"');
    } else {
      response.writeHead(404).end();
    }
  });
  await new Promise<void>(resolve => router!.listen(0, '127.0.0.1', resolve));
  return `http://127.0.0.1:${(router.address() as AddressInfo).port}`;
}

const heartbeats = () =>
  gateway.customData(MatterDataKind.ThreadStatus).map(frame => frame.payload as Record<string, unknown>);

async function askDataset(id: string) {
  gateway.sendCommand({
    commandKind: MatterCommandKind.GetThreadDataset,
    correlationId: id,
    payloadJson: JSON.stringify({ correlationId: id }),
  });
  await gateway.waitFor('the dataset answer', () => gateway.commandResponses.some(r => r.correlationId === id), 30_000);
  return gateway.commandResponses.find(r => r.correlationId === id)!;
}

async function setNetwork(id: string, operationalDatasetTlv: string | null) {
  gateway.sendCommand({
    commandKind: MatterCommandKind.SetThreadNetwork,
    correlationId: id,
    payloadJson: JSON.stringify({ correlationId: id, operationalDatasetTlv }),
  });
  await gateway.waitFor('the set-network answer', () => gateway.commandResponses.some(r => r.correlationId === id), 30_000);
  return gateway.commandResponses.find(r => r.correlationId === id)!;
}

beforeEach(async () => {
  gateway = await MockGateway.start();
});

afterEach(async () => {
  await handle?.stop();
  handle = undefined;
  router?.closeAllConnections();
  await new Promise<void>(resolve => (router ? router.close(() => resolve()) : resolve()));
  router = undefined;
  await gateway.stop();
});

describe('the Thread source on a real socket', () => {
  it('with no source: says none on the heartbeat and refuses the dataset as thread_disabled', async () => {
    handle = run(configFor(gateway));
    await gateway.waitFor('a heartbeat', () => heartbeats().length > 0);
    expect(heartbeats()[0]).toMatchObject({ source: 'none', isOnline: false });

    await handle.storageReady;
    const answer = await askDataset('none-dataset');
    expect(answer.errorCode).toBe('thread_disabled');
    expect(JSON.parse(answer.payloadJson!).errorCode).toBe('thread_disabled');
  });

  it('serves matter.thread.read-shared-dataset: no hub offering a code means not-offered, with the helper never run', async () => {
    const ran: string[] = [];
    handle = run(configFor(gateway), { runEpskc: async (endpoint) => { ran.push(endpoint.host); return { kind: 'not-started' }; } });
    await handle.storageReady;
    const ask = async (id: string, sharingCode: string) => {
      gateway.sendCommand({
        commandKind: MatterCommandKind.ReadSharedThreadDataset,
        correlationId: id,
        payloadJson: JSON.stringify({ correlationId: id, sharingCode }),
      });
      await gateway.waitFor('the read-shared-dataset answer', () => gateway.commandResponses.some(r => r.correlationId === id), 30_000);
      return gateway.commandResponses.find(r => r.correlationId === id)!;
    };

    expect((await ask('shared-malformed', '12')).errorCode).toBe('sharing-code-malformed');
    const answer = await ask('shared-none', '123456789');
    expect(answer.errorCode).toBe('sharing-code-not-offered');
    expect(JSON.stringify(answer)).not.toContain('123456789');
    expect(ran).toEqual([]);
  });

  it('serves matter.thread.list-sharing-code-offers: an empty list when no hub offers a code, with no helper run', async () => {
    const ran: string[] = [];
    handle = run(configFor(gateway), { runEpskc: async (endpoint) => { ran.push(endpoint.host); return { kind: 'not-started' }; } });
    await handle.storageReady;
    gateway.sendCommand({
      commandKind: MatterCommandKind.ListSharingCodeOffers,
      correlationId: 'offers',
      payloadJson: JSON.stringify({ correlationId: 'offers' }),
    });
    await gateway.waitFor('the offers answer', () => gateway.commandResponses.some(r => r.correlationId === 'offers'), 30_000);
    const answer = gateway.commandResponses.find(r => r.correlationId === 'offers')!;
    expect(answer.success).toBe(true);
    expect(JSON.parse(answer.payloadJson!)).toEqual({ correlationId: 'offers', success: true, offers: [] });
    expect(ran).toEqual([]);
  });

  it('sets, reads and forgets the imported dataset through the registered session commands', async () => {
    handle = run(configFor(gateway, { Matter__ThreadStatusIntervalSeconds: '60' }));
    await handle.storageReady;
    await gateway.waitFor('the initial Thread status', () => heartbeats().length > 0);

    expect((await setNetwork('imported-set', VALID_DATASET)).success).toBe(true);
    const dataset = JSON.parse((await askDataset('imported-read')).payloadJson!);
    expect(dataset.operationalDatasetTlv).toBe(VALID_DATASET);
    await gateway.waitFor('the imported Thread heartbeat', () => heartbeats().some(h => h.source === 'imported'));
    expect(heartbeats().at(-1)).toMatchObject({ source: 'imported', configuredExtendedPanId: '1111111122222222' });

    expect((await setNetwork('imported-forget', null)).success).toBe(true);
    await gateway.waitFor('the cleared Thread heartbeat', () => heartbeats().at(-1)?.source === 'none');
    expect((await askDataset('imported-after-forget')).errorCode).toBe('thread_disabled');
  });

  it('publishes a queued source change after an in-flight status read settles', async () => {
    let state: ThreadHeartbeat = { source: 'none', isOnline: false };
    let releaseInitial: ((heartbeat: ThreadHeartbeat) => void) | undefined;
    let statusCalls = 0;
    const source: ThreadSource = {
      kind: 'none',
      readDataset: async () => state.source === 'imported'
        ? { kind: 'dataset', operationalDatasetTlv: VALID_DATASET }
        : { kind: 'not-configured' },
      setNetwork: async dataset => {
        state = dataset === null
          ? { source: 'none', isOnline: false }
          : { source: 'imported', isOnline: true, configuredExtendedPanId: '1111111122222222' };
        return { success: true };
      },
      status: () => {
        statusCalls++;
        return statusCalls === 1
          ? new Promise(resolve => { releaseInitial = resolve; })
          : Promise.resolve(state);
      },
    };
    handle = run(configFor(gateway, { Matter__ThreadStatusIntervalSeconds: '60' }), { threadSource: source });
    await gateway.waitFor('the first status read to start', () => releaseInitial !== undefined);
    await handle.storageReady;
    expect((await setNetwork('queued-import', VALID_DATASET)).success).toBe(true);
    releaseInitial!({ source: 'none', isOnline: false });
    await gateway.waitFor('the queued imported heartbeat', () => heartbeats().some(h => h.source === 'imported'));
    expect(statusCalls).toBe(2);
  });

  it('lists border routers once the controller is up, whatever the source, and names the configured mesh', async () => {
    handle = run(configFor(gateway, { MATTER_THREAD_SOURCE: 'dataset', MATTER_THREAD_DATASET: VALID_DATASET }));
    await handle.storageReady;
    await gateway.waitFor('a heartbeat with the list', () => heartbeats().some(h => Array.isArray(h.borderRouters)), 15_000);
    expect(heartbeats().find(h => Array.isArray(h.borderRouters))).toMatchObject({ configuredExtendedPanId: '1111111122222222' });
  });

  it('with a pasted dataset: online with its network name, and the op serves it', async () => {
    handle = run(configFor(gateway, { MATTER_THREAD_SOURCE: 'dataset', MATTER_THREAD_DATASET: VALID_DATASET }));
    await gateway.waitFor('a heartbeat', () => heartbeats().length > 0);
    expect(heartbeats()[0]).toMatchObject({ source: 'dataset', isOnline: true, networkName: VALID_NETWORK_NAME });

    const answer = await askDataset('pasted-dataset');
    expect(JSON.parse(answer.payloadJson!).operationalDatasetTlv).toBe(VALID_DATASET);
  });

  it('with an external border router: its mesh on the heartbeat, its dataset and agent id on the op', async () => {
    handle = run(configFor(gateway, { MATTER_THREAD_SOURCE: 'borderRouter', MATTER_THREAD_BORDER_ROUTER_URL: await standInBorderRouter() }));
    await gateway.waitFor('a heartbeat', () => heartbeats().length > 0);
    expect(heartbeats()[0]).toMatchObject({
      source: 'border-router',
      transport: 'rest',
      isOnline: true,
      role: 'leader',
      networkName: 'Home',
      routerCount: 2,
    });

    await gateway.waitFor(
      'the configured router identity',
      () => heartbeats().some(h => h.configuredBorderAgentId === 'aabb' && h.configuredExtendedPanId === '1111111122222222'),
    );

    const payload = JSON.parse((await askDataset('router-dataset')).payloadJson!);
    expect(payload).toMatchObject({ operationalDatasetTlv: VALID_DATASET, borderAgentId: 'aabb' });
  });

  it('with a border router that is down: offline and unreachable, and the adapter stays up', async () => {
    const url = await standInBorderRouter();
    await new Promise<void>(resolve => router!.close(() => resolve()));
    router = undefined;
    handle = run(configFor(gateway, { MATTER_THREAD_SOURCE: 'borderRouter', MATTER_THREAD_BORDER_ROUTER_URL: url }));
    await gateway.waitFor('a heartbeat', () => heartbeats().length > 0);
    expect(heartbeats()[0]).toMatchObject({ source: 'border-router', isOnline: false, error: 'border router unreachable' });
    await gateway.waitFor('an Online health frame', () => gateway.healths.some(h => h.status === 'Online'));
  });

  it('asks a border router that never answers once, not once per interval', async () => {
    let statusCalls = 0;
    const hung: ThreadSource = {
      kind: 'border-router',
      readDataset: async () => ({ kind: 'not-configured' }),
      setNetwork: async () => ({ success: false, errorCode: 'source-configured' }),
      status: () => {
        statusCalls++;
        return new Promise(() => undefined);
      },
    };
    handle = run(configFor(gateway), { threadSource: hung });
    await gateway.waitFor('four health frames, a second apart', () => gateway.healths.length >= 4, 10_000);
    expect(statusCalls).toBe(1);
  });

  it('releases the source\'s connection when the adapter stops', async () => {
    let closed = 0;
    const holding: ThreadSource = {
      kind: 'border-router',
      readDataset: async () => ({ kind: 'not-configured' }),
      setNetwork: async () => ({ success: false, errorCode: 'source-configured' }),
      status: async () => ({ source: 'border-router', isOnline: true }),
      close: () => { closed++; },
    };
    handle = run(configFor(gateway), { threadSource: holding });
    await gateway.waitFor('a heartbeat', () => heartbeats().length > 0);
    expect(closed).toBe(0);
    await handle.stop();
    expect(closed).toBeGreaterThan(0);
  });

  it('never puts the dataset on a heartbeat', async () => {
    handle = run(configFor(gateway, { MATTER_THREAD_SOURCE: 'dataset', MATTER_THREAD_DATASET: VALID_DATASET }));
    await gateway.waitFor('three heartbeats', () => heartbeats().length >= 3, 10_000);
    expect(JSON.stringify(heartbeats()).toLowerCase()).not.toContain(NETWORK_KEY_HEX);
  });
});
