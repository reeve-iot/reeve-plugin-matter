import ssh2 from 'ssh2';
import { afterEach, describe, expect, it, vi } from 'vitest';

import {
  MAX_BACKOFF_MS,
  MAX_CONNECTION_AGE_MS,
  createSshBorderRouterClient,
  type SshBorderRouterClient,
  type SshBorderRouterOptions,
} from '../src/thread/sshBorderRouterClient.js';
import { isOtCtlCommand } from '../src/thread/otCtlOutput.js';
import type { SshCredential } from '../src/thread/sshCredentials.js';
import { FakeOtCtlServer, GOOD_ANSWERS, type Reply } from './support/fakeOtCtlServer.js';
import { generateKeyPair } from './support/sshKeys.js';
import { VALID_DATASET } from './support/threadDatasets.js';

const clientKey = generateKeyPair('ed25519');
const hostKey = generateKeyPair('ed25519');

interface LogLine { level: string; message: string; fields?: Record<string, unknown> }

let server: FakeOtCtlServer | undefined;
let client: SshBorderRouterClient | undefined;
const START = 7_000_000;
let clock = START;
let lines: LogLine[] = [];

afterEach(async () => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  client?.close();
  await server?.stop();
  client = undefined;
  server = undefined;
  clock = START;
  lines = [];
});

async function start(
  serverOptions: ConstructorParameters<typeof FakeOtCtlServer>[0] = {},
  clientOptions: Partial<SshBorderRouterOptions> = {},
): Promise<{ server: FakeOtCtlServer; client: SshBorderRouterClient }> {
  server = await new FakeOtCtlServer({ hostKeys: [hostKey], authorized: [clientKey.publicBlob], ...serverOptions }).listen();
  client = createSshBorderRouterClient({
    host: '127.0.0.1',
    port: server.port,
    username: 'reeve',
    hostKeyPin: hostKey.fingerprint,
    credentials: () => ({ privateKey: clientKey.privateKey }),
    log: (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) }),
    now: () => clock,
    timeoutMs: 1_000,
    ...clientOptions,
  });
  return { server, client };
}

const answering = (overrides: Record<string, Reply>) => (command: string): Reply =>
  overrides[command] ?? { stdout: GOOD_ANSWERS[command] ?? '' };

const realSetTimeout = setTimeout;
const pause = (ms: number): Promise<void> => new Promise(resolve => realSetTimeout(resolve, ms));

const holdAnswerTimers = (): void => { vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] }); };

async function until(condition: () => boolean): Promise<void> {
  while (!condition()) await pause(2);
}

describe('reading the border router over SSH', () => {
  it('reads the node state from the commands that answer', async () => {
    const { client } = await start();
    expect(await client.nodeState()).toEqual({
      ok: true,
      value: {
        role: 'leader',
        networkName: 'OpenThread-1234',
        extendedPanId: '1111111122222222',
        borderAgentId: 'aa11bb22cc33dd44ee55ff6600778899',
        routerCount: 3,
        childCount: 2,
        version: 'OPENTHREAD/thread-reference-20230119; POSIX',
      },
    });
    expect(client.transport).toBe('ssh');
  });

  it('reads the active dataset and the border agent id', async () => {
    const { client } = await start();
    expect(await client.activeDataset()).toEqual({ ok: true, value: VALID_DATASET });
    expect(await client.borderAgentId()).toEqual({ ok: true, value: 'aa11bb22cc33dd44ee55ff6600778899' });
  });

  it('sends only listed commands, whichever read runs, and each as the whole command string', async () => {
    const { server, client } = await start();
    await client.nodeState();
    await client.activeDataset();
    await client.borderAgentId();
    expect(server.commands.length).toBeGreaterThan(0);
    for (const { command } of server.commands) expect(isOtCtlCommand(command), command).toBe(true);
  });

  it('starts a node-state read with state, and sends nothing else when state is refused', async () => {
    const { server, client } = await start({ answer: answering({ state: { stderr: 'refused\n', exitCode: 1 } }) });
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unexpected-response' });
    expect(server.commands.map(entry => entry.command)).toEqual(['state']);
  });

  it('fills the node state only from the commands that succeed', async () => {
    const { client } = await start({
      answer: answering({
        networkname: { stderr: 'not allowed\n', exitCode: 1 },
        'router list': { stdout: 'Done\nDone\n' },
        version: { stdout: 'garbled' },
      }),
    });
    expect(await client.nodeState()).toEqual({
      ok: true,
      value: { role: 'leader', extendedPanId: '1111111122222222', borderAgentId: 'aa11bb22cc33dd44ee55ff6600778899', childCount: 2 },
    });
  });

  it('reads no active dataset from Error 23: NotFound, and any other error as unexpected', async () => {
    const { client } = await start({
      answer: answering({ 'dataset active -x': { stdout: 'Error 23: NotFound\n', exitCode: 1 } }),
    });
    expect(await client.activeDataset()).toEqual({ ok: true, value: undefined });
    server!.answer = answering({ 'dataset active -x': { stdout: 'Error 7: InvalidArgs\n' } });
    expect(await client.activeDataset()).toEqual({ ok: false, failure: 'unexpected-response' });
  });

  it('refuses a node state that does not answer with a role', async () => {
    const { client } = await start({ answer: answering({ state: { stdout: 'Error 23: NotFound\n' } }) });
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unexpected-response' });
  });
});

describe('answers that are not ot-ctl\'s', () => {
  const unexpected: [string, Reply][] = [
    ['truncated before Done', { stdout: 'leader\nDo' }],
    ['with no Done', { stdout: 'leader\n' }],
    ['with extra lines', { stdout: 'leader\nrouter\nDone\n' }],
    ['with text after Done', { stdout: 'leader\nDone\nmore\n' }],
    ['garbled', { stdout: '\u0000\u0001garbage' }],
    ['empty', { stdout: '' }],
    ['with a non-zero exit status', { stdout: 'leader\nDone\n', exitCode: 3 }],
    ['over 64 KiB', { stdout: `leader\n${'x'.repeat(70 * 1024)}\nDone\n` }],
    ['absent within the time allowed', { hang: true }],
  ];

  it.each(unexpected)('reads an answer %s as unexpected-response', async (_what, reply) => {
    const { client } = await start({ answer: answering({ state: reply }) }, { timeoutMs: 300 });
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unexpected-response' });
  });

  it('takes an answer of exactly 64 KiB and refuses one a byte longer', async () => {
    const limit = 64 * 1024;
    const answerOf = (bytes: number): string => `${'x'.repeat(bytes - 'Done\n'.length - 1)}\nDone\n`;
    const { client } = await start({ answer: answering({ version: { stdout: answerOf(limit) } }) });
    expect(await client.run('version')).toMatchObject({ ok: true, value: { kind: 'done' } });
    server!.answer = answering({ version: { stdout: answerOf(limit + 1) } });
    expect(await client.run('version')).toEqual({ ok: false, failure: 'unexpected-response' });
    expect(await client.run('state')).toMatchObject({ ok: true });
  });

  it('reads a channel that ends without an exit status after an Error as unexpected, not as the router\'s error', async () => {
    const { client } = await start({ answer: answering({ 'dataset active -x': { stdout: 'Error 23: NotFound\n', noExitStatus: true } }) });
    expect(await client.activeDataset()).toEqual({ ok: false, failure: 'unexpected-response' });
  });

  it('keeps the connection after an unexpected answer and reads on it', async () => {
    const { server, client } = await start({ answer: answering({ state: { stdout: 'garbled' } }) });
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unexpected-response' });
    server.answer = answering({});
    expect((await client.nodeState()).ok).toBe(true);
    expect(server.connections).toBe(1);
  });

  it('logs the first stderr line of a refusal at warn, cut to 200 characters, without control characters', async () => {
    const { client } = await start({
      answer: answering({ state: { stderr: `${'denied '.repeat(60)}\u001b[31m\nsecond line\n`, exitCode: 1 } }),
    });
    await client.nodeState();
    const warn = lines.find(line => line.level === 'warn' && line.message.includes('refused'));
    expect(warn).toBeDefined();
    const text = String(warn!.fields!.stderr);
    expect(text.length).toBeLessThanOrEqual(200);
    expect(text.startsWith('denied denied')).toBe(true);
    expect(text).not.toMatch(/[\u0000-\u001f]/);
    expect(JSON.stringify(lines)).not.toContain('second line');
  });
});

describe('the host key', () => {
  it('reads from a router whose key is the pinned one', async () => {
    const { client } = await start();
    expect((await client.nodeState()).ok).toBe(true);
  });

  it('refuses a router whose key is not the pinned one, before it authenticates', async () => {
    const { server, client } = await start({}, { hostKeyPin: generateKeyPair('ed25519').fingerprint });
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'untrusted' });
    expect(await client.activeDataset()).toEqual({ ok: false, failure: 'untrusted' });
    expect(server.authAttempts).toBe(0);
    expect(server.commands).toEqual([]);
  });

  it('offers ed25519 first, so a router with several host keys presents the pinned one', async () => {
    const { client } = await start({ hostKeys: [generateKeyPair('rsa'), generateKeyPair('ecdsa'), hostKey] });
    expect((await client.nodeState()).ok).toBe(true);
  });

  it('refuses a router that has only a key of another type than the pin', async () => {
    const { client } = await start({ hostKeys: [generateKeyPair('ecdsa')] });
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'untrusted' });
  });

  it('cannot be built without a usable pin', () => {
    for (const hostKeyPin of ['', 'SHA256:short', hostKey.fingerprint.slice('SHA256:'.length)]) {
      expect(() => createSshBorderRouterClient({
        host: '127.0.0.1', port: 22, username: 'reeve', hostKeyPin, credentials: () => ({ privateKey: clientKey.privateKey }),
        log: () => undefined,
      }), hostKeyPin).toThrow(/pin/);
    }
  });
});

describe('failures, as reasons', () => {
  it('reads a refused key as unauthorized, having offered nothing but a public key', async () => {
    const { server, client } = await start({ authorized: [generateKeyPair('ed25519').publicBlob] });
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
    expect(server.authMethods.length).toBeGreaterThan(0);
    expect(server.authMethods.every(method => method === 'publickey' || method === 'none')).toBe(true);
  });

  it('reads a port nobody listens on as unreachable', async () => {
    const { client } = await start();
    const dead = await new FakeOtCtlServer().listen();
    const port = dead.port;
    await dead.stop();
    client.close();
    const unreachable = createSshBorderRouterClient({
      host: '127.0.0.1', port, username: 'reeve', hostKeyPin: hostKey.fingerprint,
      credentials: () => ({ privateKey: clientKey.privateKey }), log: () => undefined, now: () => clock,
    });
    expect(await unreachable.nodeState()).toEqual({ ok: false, failure: 'unreachable' });
    unreachable.close();
  });

  it('reads a connection that drops in the middle of a read as unreachable', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>(resolve => { release = resolve; });
    const { server, client } = await start({ answer: answering({ state: { after: held } }) });
    const reading = client.nodeState();
    while (server.commands.length === 0) await new Promise(resolve => setTimeout(resolve, 5));
    server.dropAll();
    expect(await reading).toEqual({ ok: false, failure: 'unreachable' });
    release();
  });

  it('reads a router that never completes the handshake as unreachable', async () => {
    const { client } = await start({}, { connectTimeoutMs: 150 });
    server!.dropAll();
    const net = await import('node:net');
    const open = new Set<import('node:net').Socket>();
    const silent = net.createServer(socket => { open.add(socket); socket.on('error', () => undefined); });
    await new Promise<void>(resolve => silent.listen(0, '127.0.0.1', resolve));
    const port = (silent.address() as { port: number }).port;
    client.close();
    const slow = createSshBorderRouterClient({
      host: '127.0.0.1', port, username: 'reeve', hostKeyPin: hostKey.fingerprint,
      credentials: () => ({ privateKey: clientKey.privateKey }), log: () => undefined, now: () => clock, connectTimeoutMs: 150,
    });
    expect(await slow.nodeState()).toEqual({ ok: false, failure: 'unreachable' });
    slow.close();
    for (const socket of open) socket.destroy();
    await new Promise(resolve => silent.close(resolve));
  });

  it('reads a failing credential supplier as unauthorized, without dialling', async () => {
    const { server, client } = await start({}, {
      credentials: () => { throw new Error('the supplier is down'); },
    });
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
    expect(server.connections).toBe(0);
  });
});

describe('one persistent connection, redialled after a failure with backoff', () => {
  it('reuses the connection for consecutive reads', async () => {
    const { server, client } = await start();
    await client.nodeState();
    await client.activeDataset();
    await client.borderAgentId();
    expect(server.connections).toBe(1);
  });

  it('shares one dial among reads that start together', async () => {
    const { server, client } = await start();
    await Promise.all([client.nodeState(), client.activeDataset(), client.borderAgentId()]);
    expect(server.connections).toBe(1);
  });

  it('redials on the next read after the connection dropped between reads', async () => {
    const { server, client } = await start();
    await client.nodeState();
    server.dropAll();
    await new Promise(resolve => setTimeout(resolve, 50));
    expect((await client.nodeState()).ok).toBe(true);
    expect(server.connections).toBe(2);
  });

  it('does not dial again until the backoff has passed, then dials and recovers', async () => {
    const { server, client } = await start({ authorized: [] });
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
    const attempts = server.connections;

    server.authorized = [clientKey.publicBlob];
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
    expect(server.connections).toBe(attempts);

    clock += MAX_BACKOFF_MS;
    expect((await client.nodeState()).ok).toBe(true);
    expect(server.connections).toBe(attempts + 1);
  });

  it('backs off for longer after repeated failures', async () => {
    const { server, client } = await start({ authorized: [] });
    await client.nodeState();
    clock += MAX_BACKOFF_MS;
    await client.nodeState();
    const attempts = server.connections;
    clock += 1;
    await client.nodeState();
    expect(server.connections).toBe(attempts);
  });

  it('does not back off after an unexpected answer', async () => {
    const { server, client } = await start({ answer: answering({ state: { stdout: 'garbled' } }) });
    await client.nodeState();
    await client.nodeState();
    expect(server.connections).toBe(1);
  });

  it('backs off after a drop in the middle of a read', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>(resolve => { release = resolve; });
    const { server, client } = await start({ answer: answering({ state: { after: held } }) });
    const reading = client.nodeState();
    while (server.commands.length === 0) await new Promise(resolve => setTimeout(resolve, 5));
    server.dropAll();
    await reading;
    release();
    const attempts = server.connections;
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unreachable' });
    expect(server.connections).toBe(attempts);
  });
});

describe('the failure of a connection lost in the middle of a read', () => {
  it('is recorded once, and the read after it waits out the backoff without dialling', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>(resolve => { release = resolve; });
    const { server, client } = await start({ answer: answering({ state: { stdout: GOOD_ANSWERS.state!, after: held } }) });
    const reading = client.nodeState();
    await until(() => server.commands.length > 0);
    server.dropAll();
    expect(await reading).toEqual({ ok: false, failure: 'unreachable' });
    release();
    expect(lines.filter(line => line.level === 'warn')).toHaveLength(1);
    expect(await client.run('state')).toEqual({ ok: false, failure: 'unreachable' });
    expect(server.connections).toBe(1);
    clock += 1_000;
    expect((await client.run('state')).ok).toBe(true);
    expect(server.connections).toBe(2);
  });
});

describe('the credential supplier', () => {
  it('is called on the first connect and on every redial, and its newest answer is used', async () => {
    const rotated = generateKeyPair('ed25519');
    const supplied: string[] = [];
    let current: SshCredential = { privateKey: clientKey.privateKey };
    const { server, client } = await start({ authorized: [clientKey.publicBlob, rotated.publicBlob] }, {
      credentials: () => { supplied.push(current.privateKey); return current; },
    });

    await client.nodeState();
    expect(supplied).toHaveLength(1);
    await client.activeDataset();
    expect(supplied).toHaveLength(1);

    current = { privateKey: rotated.privateKey };
    server.authorized = [rotated.publicBlob];
    server.dropAll();
    await new Promise(resolve => setTimeout(resolve, 50));
    expect((await client.nodeState()).ok).toBe(true);
    expect(supplied).toHaveLength(2);
    expect(supplied[1]).toBe(rotated.privateKey);
  });

  it('is called for each dial that fails too', async () => {
    let calls = 0;
    const { client } = await start({ authorized: [] }, { credentials: () => { calls++; return { privateKey: clientKey.privateKey }; } });
    await client.nodeState();
    clock += MAX_BACKOFF_MS;
    await client.nodeState();
    expect(calls).toBe(2);
  });
});

describe('the maximum connection age', () => {
  it('keeps a connection younger than the limit', async () => {
    const { server, client } = await start();
    await client.nodeState();
    clock += MAX_CONNECTION_AGE_MS - 1;
    await client.nodeState();
    expect(server.connections).toBe(1);
  });

  it('dials a new connection for a read that starts at the limit, calling the supplier again', async () => {
    let calls = 0;
    const { server, client } = await start({}, { credentials: () => { calls++; return { privateKey: clientKey.privateKey }; } });
    await client.nodeState();
    clock += MAX_CONNECTION_AGE_MS;
    expect((await client.nodeState()).ok).toBe(true);
    expect(server.connections).toBe(2);
    expect(calls).toBe(2);
  });

  it('measures the age from the handshake that opened the connection, not from the last read', async () => {
    const { server, client } = await start();
    await client.nodeState();
    clock += MAX_CONNECTION_AGE_MS - 10;
    await client.nodeState();
    clock += 20;
    await client.nodeState();
    expect(server.connections).toBe(2);
  });

  it('is not a failure: no backoff, no error, and only a debug line', async () => {
    const { server, client } = await start();
    await client.nodeState();
    clock += MAX_CONNECTION_AGE_MS;
    expect((await client.nodeState()).ok).toBe(true);
    clock += MAX_CONNECTION_AGE_MS;
    expect((await client.nodeState()).ok).toBe(true);
    expect(server.connections).toBe(3);
    expect(lines.filter(line => line.level !== 'debug')).toEqual([]);
    expect(lines.some(line => line.level === 'debug')).toBe(true);
  });

  it('lets a read that has started finish all its commands on the connection it started on, one command at a time', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>(resolve => { release = resolve; });
    const { server, client } = await start({ answer: answering({ state: { stdout: GOOD_ANSWERS.state!, after: held } }) });
    const reading = client.nodeState();
    while (server.commands.length === 0) await new Promise(resolve => setTimeout(resolve, 5));

    clock += MAX_CONNECTION_AGE_MS;
    const dataset = client.activeDataset();
    while (server.connections < 2) await new Promise(resolve => setTimeout(resolve, 5));
    expect(server.commandsOn(2)).toEqual([]);
    expect(server.closed).not.toContain(1);

    release();
    expect((await reading).ok).toBe(true);
    expect((await dataset).ok).toBe(true);
    expect(new Set(server.commandsOn(1))).toEqual(new Set(['state', 'networkname', 'extpanid', 'ba id', 'version', 'router list', 'child list']));
    expect(server.commandsOn(2)).toEqual(['dataset active -x']);
    expect(server.overlaps).toBe(0);
    await new Promise(resolve => setTimeout(resolve, 100));
    expect(server.closed).toContain(1);
    expect(server.closed).not.toContain(2);
  });

  it('handles a failing redial for age like any other failure, with its reason and backoff', async () => {
    const { server, client } = await start();
    await client.nodeState();
    clock += MAX_CONNECTION_AGE_MS;
    server.authorized = [];
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
    const attempts = server.connections;
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unauthorized' });
    expect(server.connections).toBe(attempts);
  });
});

describe('one command at a time, because the router serves one CLI session', () => {
  const sleep = (ms: number): Promise<void> => new Promise(resolve => setTimeout(resolve, ms));
  const slowly = (ms: number) => (command: string): Reply => ({ stdout: GOOD_ANSWERS[command] ?? '', after: sleep(ms) });

  it('reads the whole node state without ever overlapping two commands', async () => {
    const { server, client } = await start({ answer: slowly(10) });
    const node = await client.nodeState();
    expect(node).toMatchObject({ ok: true, value: { role: 'leader', networkName: 'OpenThread-1234', routerCount: 3, childCount: 2 } });
    expect(server.commands.map(entry => entry.command)).toEqual(['state', 'networkname', 'extpanid', 'ba id', 'version', 'router list', 'child list']);
    expect(server.overlaps).toBe(0);
  });

  it('answers a heartbeat that runs during a dataset read, and the dataset read, in full', async () => {
    const { server, client } = await start({ answer: slowly(20) });
    const dataset = client.activeDataset();
    while (server.commands.length === 0) await sleep(2);
    const [heartbeat, read] = await Promise.all([client.nodeState(), dataset]);
    expect(read).toEqual({ ok: true, value: expect.stringMatching(/^0e08/) });
    expect(heartbeat).toMatchObject({ ok: true, value: { role: 'leader', extendedPanId: '1111111122222222', borderAgentId: expect.any(String) } });
    expect(server.overlaps).toBe(0);
  });

  it('keeps the commands of many simultaneous reads from overlapping', async () => {
    const { server, client } = await start({ answer: slowly(5) });
    const reads = await Promise.all([client.nodeState(), client.activeDataset(), client.borderAgentId(), client.nodeState(), client.run('version')]);
    expect(reads.every(read => read.ok)).toBe(true);
    expect(server.overlaps).toBe(0);
    expect(server.commands).toHaveLength(7 + 1 + 1 + 7 + 1);
  });

  it('starts a command\'s time allowance when it is sent, not when it waits behind another', async () => {
    holdAnswerTimers();
    const releases = new Map<string, () => void>();
    const { server, client } = await start({
      answer: command => ({
        stdout: GOOD_ANSWERS[command] ?? '',
        after: new Promise<void>(resolve => { releases.set(command, resolve); }),
      }),
    }, { timeoutMs: 600 });
    const reads = Promise.all([client.run('state'), client.run('version'), client.run('ba id')]);
    for (const command of ['state', 'version', 'ba id']) {
      await until(() => server.commands.some(entry => entry.command === command));
      vi.advanceTimersByTime(540);
      releases.get(command)!();
    }
    expect((await reads).map(result => result.ok)).toEqual([true, true, true]);
  });

  it('lets the next command go once one has timed out, on a new connection', async () => {
    holdAnswerTimers();
    const { server, client } = await start({ answer: answering({ version: { hang: true } }) }, { timeoutMs: 150 });
    const reads = Promise.all([client.run('version'), client.run('state')]);
    await until(() => server.commands.some(entry => entry.command === 'version'));
    vi.advanceTimersByTime(150);
    const [first, second] = await reads;
    expect(first).toEqual({ ok: false, failure: 'unexpected-response' });
    expect(second.ok).toBe(false);
    await until(() => server.closed.includes(1));
    clock += MAX_BACKOFF_MS;
    expect((await client.run('state')).ok).toBe(true);
    expect(server.connections).toBe(2);
    expect(server.overlaps).toBe(0);
  });

  it('shows parallel sends as a failed read, because the router cuts the earlier command off', async () => {
    holdAnswerTimers();
    let release: () => void = () => undefined;
    const held = new Promise<void>(resolve => { release = resolve; });
    const { server } = await start({ answer: command => ({ stdout: GOOD_ANSWERS[command] ?? '', ...(command === 'state' ? { after: held } : {}) }) });
    const make = (): SshBorderRouterClient => createSshBorderRouterClient({
      host: '127.0.0.1', port: server.port, username: 'reeve', hostKeyPin: hostKey.fingerprint,
      credentials: () => ({ privateKey: clientKey.privateKey }), log: () => undefined, now: () => clock, timeoutMs: 1_000,
    });
    const direct = make();
    const second = make();
    const first = direct.run('state');
    await until(() => server.commands.some(entry => entry.command === 'state'));
    const cutting = await second.run('version');
    const cut = await first;
    release();
    direct.close();
    second.close();
    expect(server.overlaps).toBe(1);
    expect(cutting.ok).toBe(true);
    expect(cut).toEqual({ ok: false, failure: 'unexpected-response' });
  });
});

describe('a connection and its channels', () => {
  const sleep = (ms: number): Promise<void> => new Promise(resolve => setTimeout(resolve, ms));
  const noWarnings = (): boolean => lines.every(line => line.level !== 'warn' || line.message.includes('refused a command'));

  it.each([
    ['an exec request the router refuses', { refuse: true }],
    ['a channel that ends without an exit status', { stdout: 'leader\n', noExitStatus: true }],
  ] as const)('reads %s as that command\'s unexpected answer and keeps the connection and the other commands', async (_name, reply) => {
    const { server, client } = await start({ answer: answering({ version: reply }) });
    expect((await client.run('state')).ok).toBe(true);
    expect(await client.run('version')).toEqual({ ok: false, failure: 'unexpected-response' });
    expect((await client.run('state')).ok).toBe(true);
    expect(await client.nodeState()).toMatchObject({ ok: true, value: { role: 'leader' } });
    expect(server.connections).toBe(1);
    expect(server.closed).toEqual([]);
    expect(noWarnings()).toBe(true);
  });

  it('fails a node-state read whose connection drops after state answered, not reporting a partial node', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>(resolve => { release = resolve; });
    const { server, client } = await start({ answer: answering({ extpanid: { stdout: GOOD_ANSWERS.extpanid!, after: held } }) });
    const reading = client.nodeState();
    await until(() => server.commands.some(entry => entry.command === 'extpanid'));
    server.dropAll();
    expect(await reading).toEqual({ ok: false, failure: 'unreachable' });
    release();
  });

  it('sends the next command after one that threw, because a rejected command does not stop the queue', async () => {
    const { server, client } = await start({}, {
      log: (level, message) => { if (level === 'warn' && message.includes('cannot be read')) throw new Error('the log is broken'); },
    });
    vi.spyOn(ssh2.Client.prototype, 'exec').mockImplementationOnce(() => { throw new Error('the socket is not writable'); });
    await expect(client.run('state')).rejects.toThrow('the log is broken');
    clock += MAX_BACKOFF_MS;
    expect((await client.run('state')).ok).toBe(true);
    expect(server.connections).toBe(2);
  });

  it('answers a read after close() with a failure, and dials nothing', async () => {
    const { server, client } = await start();
    expect((await client.nodeState()).ok).toBe(true);
    client.close();
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'unreachable' });
    expect(await client.run('state')).toEqual({ ok: false, failure: 'unreachable' });
    expect(server.connections).toBe(1);
  });

  it('answers a read after close() that was never connected, and dials nothing', async () => {
    const { server, client } = await start();
    client.close();
    expect(await client.activeDataset()).toEqual({ ok: false, failure: 'unreachable' });
    expect(server.connections).toBe(0);
  });

  it('closes a connection that is still being dialled when close() is called, and reads on nothing', async () => {
    const { server, client } = await start();
    const reading = client.nodeState();
    client.close();
    expect(await reading).toEqual({ ok: false, failure: 'unreachable' });
    await sleep(100);
    expect(server.commands).toEqual([]);
  });

  it('does not hold a healthy replacement connection to account for the death of a retired one', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>(resolve => { release = resolve; });
    const { server, client } = await start({ answer: answering({ state: { stdout: GOOD_ANSWERS.state!, after: held } }) });
    const reading = client.nodeState();
    while (server.commands.length === 0) await sleep(5);
    clock += MAX_CONNECTION_AGE_MS;
    const next = client.activeDataset();
    while (server.connections < 2) await sleep(5);

    server.dropConnection(1);
    expect(await reading).toEqual({ ok: false, failure: 'unreachable' });
    release();
    expect((await next).ok).toBe(true);
    expect((await client.nodeState()).ok).toBe(true);
    expect(server.connections).toBe(2);
    expect(lines.filter(line => line.level === 'warn')).toEqual([]);
  });

  it('reads a host key that stops matching at a rekey as untrusted, for the read in progress and the next one', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>(resolve => { release = resolve; });
    const { server, client } = await start({ answer: answering({ state: { stdout: GOOD_ANSWERS.state!, after: held } }) });
    const reading = client.nodeState();
    while (server.commands.length === 0) await sleep(5);
    server.rekeyWithHostKey(generateKeyPair('ed25519'));
    expect(await reading).toEqual({ ok: false, failure: 'untrusted' });
    release();
    expect(await client.nodeState()).toEqual({ ok: false, failure: 'untrusted' });
    expect(server.connections).toBe(1);
  });

  it('drops the connection of a command that did not answer in time, and redials on the next read after the backoff', async () => {
    holdAnswerTimers();
    const { server, client } = await start({ answer: answering({ version: { hang: true } }) }, { timeoutMs: 150 });
    expect((await client.run('state')).ok).toBe(true);
    const silent = client.run('version');
    await until(() => server.commands.some(entry => entry.command === 'version'));
    vi.advanceTimersByTime(150);
    expect(await silent).toEqual({ ok: false, failure: 'unexpected-response' });
    expect(await client.run('state')).toEqual({ ok: false, failure: 'unreachable' });
    expect(server.connections).toBe(1);
    await until(() => server.closed.includes(1));
    clock += 1_000;
    expect((await client.run('state')).ok).toBe(true);
    expect(server.connections).toBe(2);
  });
});

describe('what can be sent', () => {
  it.each(['state; reboot', 'dataset active', 'factoryreset', 'STATE', 'state\n', '', 'ba id && id', 'dataset set active 0e08'])(
    'refuses %j before anything reaches the router',
    async command => {
      const { server, client } = await start();
      await expect(client.run(command)).rejects.toThrow(/not a listed command/);
      expect(server.connections).toBe(0);
      expect(server.commands).toEqual([]);
    },
  );

  it('runs a listed command and returns the router\'s answer', async () => {
    const { client } = await start();
    expect(await client.run('state')).toEqual({ ok: true, value: { kind: 'done', lines: ['leader'] } });
  });
});
