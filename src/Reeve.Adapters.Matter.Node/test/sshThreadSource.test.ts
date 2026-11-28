import { afterEach, describe, expect, it } from 'vitest';

import type { ThreadSourceSetting } from '../src/config.js';
import type { BorderRouterClient, BorderRouterResult } from '../src/thread/borderRouterClient.js';
import { createThreadSource, type ThreadLog } from '../src/thread/threadSource.js';
import { FakeOtCtlServer } from './support/fakeOtCtlServer.js';
import { generateKeyPair } from './support/sshKeys.js';
import { NETWORK_KEY_HEX, VALID_DATASET } from './support/threadDatasets.js';

type SshSetting = Extract<ThreadSourceSetting, { kind: 'borderRouterSsh' }>;

const clientKey = generateKeyPair('ed25519');
const hostKey = generateKeyPair('ed25519');

const setting = (overrides: Partial<SshSetting> = {}): SshSetting => ({
  kind: 'borderRouterSsh',
  host: 'otbr.example.net',
  port: '',
  user: 'reeve-ot',
  privateKey: clientKey.privateKey,
  hostKey: hostKey.fingerprint,
  ...overrides,
});

function recorder() {
  const lines: { level: string; message: string; fields?: Record<string, unknown> }[] = [];
  const log: ThreadLog = (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) });
  return { lines, log };
}

const mustNotDial = (): never => { throw new Error('nothing may be dialled'); };

describe('the SSH source with a setting that cannot be used', () => {
  it.each<[string, Partial<SshSetting>, string]>([
    ['no host', { host: '' }, 'threadBorderRouterSshHost is not set'],
    ['a host with a user in it', { host: 'root@otbr.example.net' }, 'threadBorderRouterSshHost is not a host name or address'],
    ['a host that looks like an option', { host: '-oProxyCommand=x' }, 'threadBorderRouterSshHost is not a host name or address'],
    ['a port that is not a number', { port: 'ssh' }, 'threadBorderRouterSshPort is not a port'],
    ['port 0', { port: '0' }, 'threadBorderRouterSshPort is not a port'],
    ['a port above 65535', { port: '65536' }, 'threadBorderRouterSshPort is not a port'],
    ['no user', { user: '' }, 'threadBorderRouterSshUser is not set'],
    ['a user with a space', { user: 'reeve ot' }, 'threadBorderRouterSshUser is not a user name'],
    ['no key', { privateKey: '' }, 'threadBorderRouterSshPrivateKey is not set'],
    ['text that is no key', { privateKey: 'hunter2' }, 'threadBorderRouterSshPrivateKey is not a private key'],
    ['an encrypted key', { privateKey: generateKeyPair('ed25519', 'secret').privateKey }, 'threadBorderRouterSshPrivateKey is an encrypted key; use an unencrypted dedicated key'],
    ['no host-key pin', { hostKey: '' }, 'threadBorderRouterSshHostKey is not set; the host key fingerprint is required'],
    ['a host-key pin that is no fingerprint', { hostKey: 'AAAAC3NzaC1lZDI1NTE5' }, 'threadBorderRouterSshHostKey is not a SHA256:<base64> fingerprint'],
  ])('is unusable with %s, names the setting and dials nothing', async (_what, overrides, error) => {
    const { lines, log } = recorder();
    const source = createThreadSource(setting(overrides), { log, createSshClient: mustNotDial });
    expect(source.kind).toBe('border-router');
    expect(await source.status()).toEqual({ source: 'border-router', isOnline: false, error });
    expect(await source.readDataset()).toEqual({ kind: 'unavailable', reason: error });
    expect(JSON.stringify(lines)).not.toContain(clientKey.privateKey.split('\n')[1]!);
  });

  it('never quotes a refused value', async () => {
    const secret = 'hunter2-not-a-key';
    const source = createThreadSource(setting({ privateKey: secret }), { log: recorder().log, createSshClient: mustNotDial });
    expect(JSON.stringify(await source.status())).not.toContain(secret);
  });
});

describe('the SSH source with usable settings', () => {
  it('hands the client the checked settings, a pin and a supplier that returns the key', () => {
    let handed: Parameters<NonNullable<Parameters<typeof createThreadSource>[1]['createSshClient']>>[0] | undefined;
    const client: BorderRouterClient = {
      transport: 'ssh',
      activeDataset: async () => ({ ok: true, value: undefined }),
      nodeState: async () => ({ ok: true, value: { role: 'leader' } }),
      borderAgentId: async () => ({ ok: true, value: 'aabb' }),
    };
    createThreadSource(setting({ host: '[fd00::1]', port: '2222' }), { log: recorder().log, createSshClient: options => ((handed = options), client) });
    expect(handed).toMatchObject({ host: 'fd00::1', port: 2222, username: 'reeve-ot', hostKeyPin: hostKey.fingerprint });
    expect(handed!.credentials().privateKey).toContain('PRIVATE KEY');
  });

  it('defaults the port to 22', () => {
    let port: number | undefined;
    createThreadSource(setting(), {
      log: recorder().log,
      createSshClient: options => { port = options.port; return { transport: 'ssh', activeDataset: mustNotDial, nodeState: mustNotDial, borderAgentId: mustNotDial }; },
    });
    expect(port).toBe(22);
  });

  const stub = (node: BorderRouterResult<{ role: string }>, dataset: BorderRouterResult<string | undefined> = { ok: true, value: VALID_DATASET }): BorderRouterClient => ({
    transport: 'ssh',
    activeDataset: async () => dataset,
    nodeState: async () => node,
    borderAgentId: async () => ({ ok: true, value: 'aabb' }),
  });
  const over = (client: BorderRouterClient) => createThreadSource(setting(), { log: recorder().log, createSshClient: () => client });

  it('closes the client when the source is closed', () => {
    let closed = 0;
    const source = createThreadSource(setting(), { log: recorder().log, createSshClient: () => ({ ...stub({ ok: true, value: { role: 'leader' } }), close: () => { closed++; } }) });
    source.close?.();
    expect(closed).toBe(1);
  });

  it.each([
    ['unreachable', 'border router unreachable'],
    ['unauthorized', 'border router refused the SSH key'],
    ['unexpected-response', 'border router answered unexpectedly'],
    ['untrusted', 'border router host key does not match the pinned fingerprint'],
  ] as const)('words a %s failure as "%s", on the heartbeat and in a dataset read', async (failure, wording) => {
    const failed = { ok: false, failure } as const;
    expect(await over(stub(failed)).status()).toMatchObject({ source: 'border-router', transport: 'ssh', isOnline: false, error: wording });
    expect(await over(stub({ ok: true, value: { role: 'leader' } }, failed)).readDataset()).toEqual({ kind: 'unavailable', reason: wording });
  });

  it.each([
    ['unreachable', undefined],
    ['unauthorized', undefined],
    ['unexpected-response', undefined],
    ['untrusted', 'untrusted'],
  ] as const)('reports %s with the error reason %s', async (failure, reason) => {
    const status = await over(stub({ ok: false, failure })).status();
    if (reason === undefined) expect(status).not.toHaveProperty('errorReason');
    else expect(status).toHaveProperty('errorReason', reason);
  });
});

describe('the SSH source against a router', () => {
  let server: FakeOtCtlServer | undefined;
  afterEach(async () => { await server?.stop(); server = undefined; });

  const start = async (hostKeys = [hostKey]) => {
    server = await new FakeOtCtlServer({ hostKeys, authorized: [clientKey.publicBlob] }).listen();
    return server;
  };

  it('is online with the mesh facts, and serves the dataset with the border agent id', async () => {
    const router = await start();
    const source = createThreadSource(setting({ host: '127.0.0.1', port: String(router.port) }), recorder());
    expect(await source.status()).toMatchObject({
      source: 'border-router',
      transport: 'ssh',
      isOnline: true,
      role: 'leader',
      networkName: 'OpenThread-1234',
      routerCount: 3,
      childCount: 2,
      configuredExtendedPanId: '1111111122222222',
    });
    expect(await source.readDataset()).toEqual({
      kind: 'dataset',
      operationalDatasetTlv: VALID_DATASET,
      borderAgentId: 'aa11bb22cc33dd44ee55ff6600778899',
    });
  });

  it('reports a router whose host key is not the pinned one as untrusted, and gives no dataset', async () => {
    const router = await start([generateKeyPair('ed25519')]);
    const source = createThreadSource(setting({ host: '127.0.0.1', port: String(router.port) }), recorder());
    expect(await source.status()).toMatchObject({
      isOnline: false,
      error: 'border router host key does not match the pinned fingerprint',
      errorReason: 'untrusted',
    });
    expect(await source.readDataset()).toEqual({
      kind: 'unavailable',
      reason: 'border router host key does not match the pinned fingerprint',
    });
    expect(router.authAttempts).toBe(0);
  });

  it('never puts the private key or the dataset in a log line or the heartbeat', async () => {
    const router = await start();
    const { lines, log } = recorder();
    const source = createThreadSource(setting({ host: '127.0.0.1', port: String(router.port) }), { log });
    const heartbeat = await source.status();
    await source.readDataset();
    const everything = JSON.stringify([lines, heartbeat]);
    expect(everything).not.toContain(clientKey.privateKey.split('\n')[1]!);
    expect(everything.toLowerCase()).not.toContain(NETWORK_KEY_HEX);
  });
});
