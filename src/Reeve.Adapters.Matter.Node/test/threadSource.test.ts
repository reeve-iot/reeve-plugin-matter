import { describe, expect, it } from 'vitest';

import type { BorderRouterClient, BorderRouterNodeState, BorderRouterResult } from '../src/thread/borderRouterClient.js';
import { createThreadSource, type ThreadLog } from '../src/thread/threadSource.js';
import { createThreadDatasetHandler } from '../src/session/handlers/threadDataset.js';
import { toThreadStatusPayload } from '../src/thread/threadHeartbeat.js';
import { NETWORK_KEY_HEX, VALID_DATASET, VALID_NETWORK_NAME, datasetWithout } from './support/threadDatasets.js';

function recorder() {
  const lines: { level: string; message: string; fields?: Record<string, unknown> }[] = [];
  const log: ThreadLog = (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) });
  return { lines, log };
}

function stub(overrides: {
  dataset?: BorderRouterResult<string | undefined>;
  node?: BorderRouterResult<BorderRouterNodeState>;
  baId?: BorderRouterResult<string>;
} = {}): BorderRouterClient {
  return {
    transport: 'rest',
    activeDataset: async () => overrides.dataset ?? { ok: true, value: VALID_DATASET },
    nodeState: async () => overrides.node ?? { ok: true, value: { role: 'leader', networkName: 'Home', routerCount: 2 } },
    borderAgentId: async () => overrides.baId ?? { ok: true, value: 'aabb' },
  };
}

const withClient = (client: BorderRouterClient, url = 'http://otbr.test:8081') =>
  createThreadSource({ kind: 'borderRouter', borderRouterUrl: url }, { log: recorder().log, createClient: () => client });

describe('choosing the Thread source', () => {
  it('is none when nothing is configured, and says so on the heartbeat', async () => {
    const source = createThreadSource({ kind: 'none' }, recorder());
    expect(source.kind).toBe('none');
    expect(await source.readDataset()).toEqual({ kind: 'not-configured' });
    expect(await source.status()).toEqual({ source: 'none', isOnline: false });
  });

  it('reports a selected empty dataset as unusable', async () => {
    const source = createThreadSource({ kind: 'dataset', dataset: '' }, recorder());
    expect(source.kind).toBe('dataset');
    expect(await source.status()).toEqual({ source: 'dataset', isOnline: false, error: 'dataset invalid: empty' });
    expect(await source.readDataset()).toEqual({ kind: 'unavailable', reason: 'dataset invalid: empty' });
  });

  it('reports an empty border router URL as unusable without dialing', async () => {
    const source = createThreadSource({ kind: 'borderRouter', borderRouterUrl: '' }, {
      log: recorder().log, createClient: () => { throw new Error('nothing may be dialled'); },
    });
    expect(await source.status()).toEqual({ source: 'border-router', isOnline: false, error: 'border router URL is not set' });
    expect(await source.readDataset()).toEqual({ kind: 'unavailable', reason: 'border router URL is not set' });
  });
});

describe('runtime imported Thread source', () => {
  it('accepts, serves, reports and replaces a dataset, then forgets it', async () => {
    const source = createThreadSource({ kind: 'none' }, recorder());
    expect(await source.setNetwork(VALID_DATASET.toUpperCase())).toEqual({ success: true });
    expect(source.kind).toBe('imported');
    expect(await source.readDataset()).toEqual({ kind: 'dataset', operationalDatasetTlv: VALID_DATASET });
    expect(await source.status()).toMatchObject({ source: 'imported', isOnline: true, configuredExtendedPanId: '1111111122222222', networkName: VALID_NETWORK_NAME });
    const heartbeat = toThreadStatusPayload(await source.status(), '2026-10-01T00:00:00.000Z');
    expect(heartbeat).toMatchObject({
      source: 'imported', configuredExtendedPanId: '1111111122222222', networkName: VALID_NETWORK_NAME,
    });
    expect(JSON.stringify(heartbeat).toLowerCase()).not.toContain(NETWORK_KEY_HEX);
    const datasetResponse = await createThreadDatasetHandler(source)(
      { commandKind: 'matter.thread.get-dataset', correlationId: 'frame', payloadJson: '{"correlationId":"get"}' },
      new AbortController().signal,
    );
    expect(JSON.parse(datasetResponse.payloadJson!)).toMatchObject({ success: true, operationalDatasetTlv: VALID_DATASET });
    const replacement = datasetWithout('extPanId', 'networkName')
      + '0208aaaaaaaabbbbbbbb'
      + `030e${Buffer.from('AltNetwork-987').toString('hex')}`;
    expect(replacement).not.toBe(VALID_DATASET);
    expect(await source.setNetwork(replacement)).toEqual({ success: true });
    expect(await source.readDataset()).toEqual({ kind: 'dataset', operationalDatasetTlv: replacement });
    expect(await source.status()).toMatchObject({
      source: 'imported', configuredExtendedPanId: 'aaaaaaaabbbbbbbb', networkName: 'AltNetwork-987',
    });
    expect(await source.setNetwork(null)).toEqual({ success: true });
    expect(source.kind).toBe('none');
    expect(await source.readDataset()).toEqual({ kind: 'not-configured' });
  });

  it('refuses malformed replacements without changing an imported dataset', async () => {
    const source = createThreadSource({ kind: 'none' }, recorder());
    await source.setNetwork(VALID_DATASET);
    for (const malformed of ['zz', datasetWithout('networkKey')]) {
      expect(await source.setNetwork(malformed)).toEqual({ success: false, errorCode: 'invalid-dataset' });
      expect(await source.readDataset()).toEqual({ kind: 'dataset', operationalDatasetTlv: VALID_DATASET });
      expect(await source.status()).toMatchObject({
        source: 'imported', configuredExtendedPanId: '1111111122222222', networkName: VALID_NETWORK_NAME,
      });
    }
  });

  it('refuses a set and a forget on configured sources without changing their dataset', async () => {
    const configured = [
      createThreadSource({ kind: 'dataset', dataset: VALID_DATASET }, recorder()),
      withClient(stub()),
    ];
    for (const source of configured) {
      const beforeRead = await source.readDataset();
      const beforeStatus = await source.status();
      expect(await source.setNetwork(VALID_DATASET)).toEqual({ success: false, errorCode: 'source-configured' });
      expect(await source.setNetwork('zz')).toEqual({ success: false, errorCode: 'source-configured' });
      expect(await source.setNetwork(null)).toEqual({ success: false, errorCode: 'source-configured' });
      expect(await source.readDataset()).toEqual(beforeRead);
      expect(await source.status()).toEqual(beforeStatus);
    }
  });

  it('makes forgetting none an idempotent success', async () => {
    const source = createThreadSource({ kind: 'none' }, recorder());
    expect(await source.setNetwork(null)).toEqual({ success: true });
    expect(source.kind).toBe('none');
    expect(await source.readDataset()).toEqual({ kind: 'not-configured' });
  });
});

describe('the dataset source', () => {
  it('serves a valid pasted dataset and reports it online with its network name', async () => {
    const source = createThreadSource({ kind: 'dataset', dataset: VALID_DATASET.toUpperCase() }, recorder());
    expect(await source.readDataset()).toEqual({ kind: 'dataset', operationalDatasetTlv: VALID_DATASET });
    expect(await source.status()).toEqual({
      source: 'dataset',
      isOnline: true,
      networkName: VALID_NETWORK_NAME,
      configuredExtendedPanId: '1111111122222222',
    });
  });

  it('reports an invalid dataset rather than treating it as none', async () => {
    const source = createThreadSource({ kind: 'dataset', dataset: datasetWithout('networkKey') }, recorder());
    expect(await source.status()).toEqual({ source: 'dataset', isOnline: false, error: 'dataset invalid: no network key' });
    expect(await source.readDataset()).toEqual({ kind: 'unavailable', reason: 'dataset invalid: no network key' });
  });
});

describe('the border-router source', () => {
  it('reads the dataset and the border agent id per request', async () => {
    expect(await withClient(stub()).readDataset()).toEqual({
      kind: 'dataset',
      operationalDatasetTlv: VALID_DATASET,
      borderAgentId: 'aabb',
    });
  });

  it('still serves the dataset when the border agent id cannot be read', async () => {
    const answer = await withClient(stub({ baId: { ok: false, failure: 'unexpected-response' } })).readDataset();
    expect(answer).toEqual({ kind: 'dataset', operationalDatasetTlv: VALID_DATASET });
  });

  it.each([
    [{ ok: false, failure: 'unreachable' } as const, 'border router unreachable'],
    [{ ok: false, failure: 'unauthorized' } as const, 'border router refused the credentials'],
    [{ ok: false, failure: 'unexpected-response' } as const, 'border router answered unexpectedly'],
    [{ ok: false, failure: 'untrusted' } as const, 'border router certificate not trusted'],
    [{ ok: true, value: undefined } as const, 'border router has no active dataset'],
    [{ ok: true, value: datasetWithout('channel') } as const, 'dataset invalid: no channel'],
  ])('words a dataset read of %j as %s', async (dataset, reason) => {
    expect(await withClient(stub({ dataset })).readDataset()).toEqual({ kind: 'unavailable', reason });
  });

  it.each(['child', 'router', 'leader'])('is online as %s', async role => {
    expect(await withClient(stub({ node: { ok: true, value: { role } } })).status()).toEqual({
      source: 'border-router',
      transport: 'rest',
      isOnline: true,
      role,
    });
  });

  it.each(['detached', 'disabled'])('is offline and detached as %s', async role => {
    expect(await withClient(stub({ node: { ok: true, value: { role } } })).status()).toMatchObject({
      isOnline: false,
      role,
      error: 'border router is detached',
    });
  });

  it('carries the mesh facts the router reports', async () => {
    expect(await withClient(stub()).status()).toEqual({
      source: 'border-router',
      transport: 'rest',
      isOnline: true,
      role: 'leader',
      networkName: 'Home',
      routerCount: 2,
    });
  });

  it.each(['ssh', 'ftp'])('refuses the %s scheme, which has no transport, naming it', async scheme => {
    const source = createThreadSource({ kind: 'borderRouter', borderRouterUrl: `${scheme}://otbr.test` }, recorder());
    expect(await source.status()).toEqual({
      source: 'border-router',
      isOnline: false,
      error: `unsupported border router URL scheme: ${scheme}`,
    });
  });

  it('calls a role it does not know offline and unexpected, not detached', async () => {
    const status = await withClient(stub({ node: { ok: true, value: { role: 'sleepy-end-device' } } })).status();
    expect(status).toMatchObject({ isOnline: false, role: 'sleepy-end-device', error: 'border router answered unexpectedly' });
  });

  it.each(['otbr.example.net:8081', '192.0.2.20:8081', 'not a url'])('calls %j not a valid URL', async raw => {
    const source = createThreadSource({ kind: 'borderRouter', borderRouterUrl: raw }, recorder());
    expect(await source.status()).toMatchObject({ isOnline: false, error: 'border router URL is not valid' });
  });

  it('drops user info from the URL and never logs it', () => {
    const { lines, log } = recorder();
    let handed: URL | undefined;
    createThreadSource(
      { kind: 'borderRouter', borderRouterUrl: 'http://admin:s3cret@otbr.test:8081/' },
      { log, createClient: url => ((handed = url), stub()) },
    );
    expect(handed?.username).toBe('');
    expect(handed?.password).toBe('');
    expect(JSON.stringify(lines)).not.toContain('s3cret');
    expect(JSON.stringify(lines)).not.toContain('admin');
  });

  it.each([
    [{ ok: false, failure: 'unreachable' } as const, undefined],
    [{ ok: false, failure: 'unauthorized' } as const, undefined],
    [{ ok: false, failure: 'unexpected-response' } as const, undefined],
    [{ ok: false, failure: 'untrusted' } as const, 'untrusted'],
  ])('sets errorReason only for untrusted failures', async (nodeResult, expectedErrorReason) => {
    const status = await withClient(stub({ node: nodeResult })).status();
    if (expectedErrorReason) {
      expect(status).toHaveProperty('errorReason', expectedErrorReason);
    } else {
      expect(status).not.toHaveProperty('errorReason');
    }
  });
});

describe('the mesh the source is configured for', () => {
  it('is named by nothing for none, and for a dataset that cannot be used', async () => {
    expect(await createThreadSource({ kind: 'none' }, recorder()).status()).not.toHaveProperty('configuredExtendedPanId');
    expect(await createThreadSource({ kind: 'dataset', dataset: 'zz' }, recorder()).status()).not.toHaveProperty('configuredExtendedPanId');
  });

  it('is the extended PAN id of a pasted dataset, without reading anything over the network', async () => {
    const source = createThreadSource({ kind: 'dataset', dataset: VALID_DATASET }, recorder());
    expect(await source.status()).toMatchObject({ configuredExtendedPanId: '1111111122222222' });
  });

  it('is what the border router reports about itself in the one /node read the heartbeat already makes', async () => {
    const node: BorderRouterNodeState = { role: 'leader', borderAgentId: 'aabb', extendedPanId: '1111111122222222' };
    let reads = 0;
    const client: BorderRouterClient = { ...stub(), nodeState: async () => (reads++, { ok: true, value: node }) };
    expect(await withClient(client).status()).toMatchObject({
      configuredExtendedPanId: '1111111122222222',
      configuredBorderAgentId: 'aabb',
    });
    expect(reads).toBe(1);
  });

  it('is unknown while the router is unreachable, and the heartbeat still goes out', async () => {
    const down: BorderRouterClient = { ...stub(), nodeState: async () => ({ ok: false, failure: 'unreachable' }) };
    const heartbeat = await withClient(down).status();
    expect(heartbeat).toMatchObject({ isOnline: false, error: 'border router unreachable' });
    expect(heartbeat).not.toHaveProperty('configuredExtendedPanId');
  });
});

describe('the network key', () => {
  const sources = {
    'a valid pasted dataset': () => createThreadSource({ kind: 'dataset', dataset: VALID_DATASET }, deps()),
    'an invalid pasted dataset that still holds the key': () =>
      createThreadSource({ kind: 'dataset', dataset: datasetWithout('channel') }, deps()),
    'a border router serving it': () => withClientLogging(stub()),
    'a border router whose dataset is invalid': () =>
      withClientLogging(stub({ dataset: { ok: true, value: datasetWithout('extPanId') } })),
  };
  let captured: ReturnType<typeof recorder>;
  const deps = () => ({ log: captured.log });
  const withClientLogging = (client: BorderRouterClient) =>
    createThreadSource({ kind: 'borderRouter', borderRouterUrl: 'http://otbr.test:8081' }, { ...deps(), createClient: () => client });

  it.each(Object.keys(sources))('never reaches a log line or the heartbeat with %s', async name => {
    captured = recorder();
    const source = sources[name as keyof typeof sources]();
    const answer = await source.readDataset();
    const heartbeat = toThreadStatusPayload(await source.status(), '2026-09-30T09:00:00.000Z');

    const reason = answer.kind === 'unavailable' ? answer.reason : undefined;
    const everythingOutbound = JSON.stringify([captured.lines, heartbeat, reason]).toLowerCase();
    expect(everythingOutbound).not.toContain(NETWORK_KEY_HEX);
    if (answer.kind === 'dataset') expect(answer.operationalDatasetTlv).toContain(NETWORK_KEY_HEX);
  });
});
