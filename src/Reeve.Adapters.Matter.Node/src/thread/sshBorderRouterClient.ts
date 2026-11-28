import type { Client, ClientChannel, ServerHostKeyAlgorithm } from 'ssh2';

import type { BorderRouterClient, BorderRouterFailure, BorderRouterNodeState, BorderRouterResult } from './borderRouterClient.js';
import {
  isOtCtlCommand,
  parseCount,
  parseExtendedPanId,
  parseHexLine,
  parseOtCtlOutput,
  parseRole,
  parseTextLine,
  type OtCtlAnswer,
  type OtCtlCommand,
} from './otCtlOutput.js';
import type { SshCredentialSupplier } from './sshCredentials.js';
import { loadSsh2 } from './ssh2Module.js';
import { hostKeyMatchesPin, parseHostKeyPin } from './sshHostKey.js';
import type { ThreadLog } from './threadSource.js';

export const SSH_TRANSPORT = 'ssh';

export const MAX_CONNECTION_AGE_MS = 12 * 60 * 60 * 1000;
const BASE_BACKOFF_MS = 1_000;
export const MAX_BACKOFF_MS = 30_000;
const DEFAULT_ANSWER_TIMEOUT_MS = 5_000;
const DEFAULT_CONNECT_TIMEOUT_MS = 10_000;
const KEEPALIVE_INTERVAL_MS = 15_000;
const KEEPALIVE_COUNT_MAX = 3;
const MAX_STDOUT_BYTES = 64 * 1024;
const MAX_STDERR_BYTES = 4 * 1024;
const STDERR_LOG_CHARS = 200;
const HOST_KEY_ALGORITHMS: ServerHostKeyAlgorithm[] = [
  'ssh-ed25519', 'ecdsa-sha2-nistp256', 'ecdsa-sha2-nistp384', 'ecdsa-sha2-nistp521', 'rsa-sha2-512', 'rsa-sha2-256',
];

export interface SshBorderRouterOptions {
  readonly host: string;
  readonly port: number;
  readonly username: string;
  readonly hostKeyPin: string;
  readonly credentials: SshCredentialSupplier;
  readonly log: ThreadLog;
  readonly now?: () => number;
  readonly timeoutMs?: number;
  readonly connectTimeoutMs?: number;
}

type Done = Extract<OtCtlAnswer, { kind: 'done' }>;
type Failed = Extract<OtCtlAnswer, { kind: 'error' }>;
type Outcome = BorderRouterResult<Done | Failed>;

export interface SshBorderRouterClient extends BorderRouterClient {
  run(command: string): Promise<Outcome>;
  close(): void;
}

interface Connection {
  readonly client: Client;
  openedAt: number;
  inFlight: number;
  dead: boolean;
  retired: boolean;
  failureRecorded: boolean;
  readonly aborts: Set<(failure: BorderRouterFailure) => void>;
}

type Dialled = { readonly ok: true; readonly connection: Connection } | { readonly ok: false; readonly failure: BorderRouterFailure };

const fail = (failure: BorderRouterFailure): { readonly ok: false; readonly failure: BorderRouterFailure } => ({ ok: false, failure });

export function createSshBorderRouterClient(options: SshBorderRouterOptions): SshBorderRouterClient {
  const pin = parseHostKeyPin(options.hostKeyPin);
  if (pin === undefined) throw new Error('the SSH host-key pin is not a SHA256:<base64> fingerprint');
  return new SshOtCtlClient(options, pin);
}

class SshOtCtlClient implements SshBorderRouterClient {
  readonly transport = SSH_TRANSPORT;
  private readonly now: () => number;
  private readonly timeoutMs: number;
  private current: Connection | undefined;
  private dialing: Promise<Dialled> | undefined;
  private failures = 0;
  private retryAt = 0;
  private lastFailure: BorderRouterFailure = 'unreachable';
  private loggedFailure: BorderRouterFailure | undefined;
  private readonly loggedRefusals = new Map<string, string>();
  private closed = false;
  private tail: Promise<unknown> = Promise.resolve();

  constructor(private readonly options: SshBorderRouterOptions, private readonly pin: string) {
    this.now = options.now ?? (() => performance.now());
    this.timeoutMs = options.timeoutMs ?? DEFAULT_ANSWER_TIMEOUT_MS;
  }

  async run(command: string): Promise<Outcome> {
    if (!isOtCtlCommand(command)) throw new TypeError('the command is not a listed command');
    return this.withConnection(connection => this.runOn(connection, command));
  }

  close(): void {
    this.closed = true;
    const connection = this.current;
    this.current = undefined;
    if (connection !== undefined) this.end(connection);
  }

  activeDataset(): Promise<BorderRouterResult<string | undefined>> {
    return this.withConnection(async connection => {
      const outcome = await this.runOn(connection, 'dataset active -x');
      if (!outcome.ok) return outcome;
      if (outcome.value.kind === 'error') {
        return outcome.value.code === 23 ? { ok: true, value: undefined } : fail('unexpected-response');
      }
      const hex = parseHexLine(outcome.value.lines);
      return hex === undefined ? fail('unexpected-response') : { ok: true, value: hex };
    });
  }

  borderAgentId(): Promise<BorderRouterResult<string>> {
    return this.withConnection(async connection => {
      const id = await this.value(connection, 'ba id', lines => parseHexLine(lines, 32));
      return id.ok && id.value !== undefined ? { ok: true, value: id.value } : id.ok ? fail('unexpected-response') : id;
    });
  }

  nodeState(): Promise<BorderRouterResult<BorderRouterNodeState>> {
    return this.withConnection(async connection => {
      const role = await this.value(connection, 'state', parseRole);
      if (!role.ok) return role;
      if (role.value === undefined) return fail('unexpected-response');
      const lostRead: { failure?: BorderRouterFailure } = {};
      const optional = async <T>(command: OtCtlCommand, parse: (lines: readonly string[]) => T | undefined): Promise<T | undefined> => {
        if (lostRead.failure !== undefined) return undefined;
        const read = await this.value(connection, command, parse);
        if (read.ok) return read.value;
        if (connection.dead) lostRead.failure = read.failure;
        return undefined;
      };
      const name = await optional('networkname', lines => parseTextLine(lines, 32));
      const xp = await optional('extpanid', parseExtendedPanId);
      const ba = await optional('ba id', lines => parseHexLine(lines, 32));
      const ver = await optional('version', lines => parseTextLine(lines, 128));
      const routers = await optional('router list', parseCount);
      const children = await optional('child list', parseCount);
      if (lostRead.failure !== undefined) return fail(lostRead.failure);
      return {
        ok: true,
        value: {
          role: role.value,
          ...(name === undefined ? {} : { networkName: name }),
          ...(xp === undefined ? {} : { extendedPanId: xp }),
          ...(ba === undefined ? {} : { borderAgentId: ba }),
          ...(ver === undefined ? {} : { version: ver }),
          ...(routers === undefined ? {} : { routerCount: routers }),
          ...(children === undefined ? {} : { childCount: children }),
        },
      };
    });
  }

  private async value<T>(
    connection: Connection, command: OtCtlCommand, parse: (lines: readonly string[]) => T | undefined,
  ): Promise<BorderRouterResult<T | undefined>> {
    const outcome = await this.runOn(connection, command);
    if (!outcome.ok) return outcome;
    return { ok: true, value: outcome.value.kind === 'done' ? parse(outcome.value.lines) : undefined };
  }

  private async withConnection<T>(read: (connection: Connection) => Promise<BorderRouterResult<T>>): Promise<BorderRouterResult<T>> {
    const acquired = await this.acquire();
    if (!acquired.ok) return acquired;
    const connection = acquired.connection;
    connection.inFlight++;
    try {
      return await read(connection);
    } finally {
      connection.inFlight--;
      if ((connection.retired || connection.dead) && connection.inFlight === 0) this.end(connection);
    }
  }

  private async acquire(): Promise<Dialled> {
    if (this.closed) return fail('unreachable');
    const connection = this.current;
    if (connection !== undefined && !connection.dead) {
      if (this.now() - connection.openedAt < MAX_CONNECTION_AGE_MS) return { ok: true, connection };
      this.options.log('debug', 'the SSH connection reached its maximum age; dialling a new one', { host: this.options.host });
      connection.retired = true;
      this.current = undefined;
      if (connection.inFlight === 0) this.end(connection);
    }
    if (this.dialing !== undefined) return this.dialing;
    if (this.now() < this.retryAt) return fail(this.lastFailure);
    this.dialing = this.dial().then(result => {
      this.dialing = undefined;
      if (result.ok && this.closed) {
        this.end(result.connection);
        return fail('unreachable');
      }
      if (result.ok) this.succeeded(result.connection);
      else this.failed(result.failure);
      return result;
    });
    return this.dialing;
  }

  private succeeded(connection: Connection): void {
    this.failures = 0;
    this.retryAt = 0;
    this.loggedFailure = undefined;
    this.current = connection;
  }

  private failed(failure: BorderRouterFailure): void {
    this.failures++;
    this.retryAt = this.now() + Math.min(MAX_BACKOFF_MS, BASE_BACKOFF_MS * 2 ** (this.failures - 1));
    this.lastFailure = failure;
    if (this.loggedFailure !== failure) {
      this.loggedFailure = failure;
      this.options.log('warn', 'the SSH border router cannot be read', { host: this.options.host, port: this.options.port, reason: failure });
    }
  }

  private dial(): Promise<Dialled> {
    let privateKey: string;
    try {
      privateKey = this.options.credentials().privateKey;
    } catch {
      this.options.log('warn', 'the SSH credential supplier failed', { host: this.options.host });
      return Promise.resolve(fail('unauthorized'));
    }

    return new Promise<Dialled>(resolve => {
      const client = new (loadSsh2().Client)();
      const connection: Connection = {
        client, openedAt: 0, inFlight: 0, dead: false, retired: false, failureRecorded: false, aborts: new Set(),
      };
      let settled = false;
      let hostKeyRejected = false;
      let hostKeyAccepted = false;
      const settle = (result: Dialled): void => {
        if (settled) return;
        settled = true;
        if (!result.ok) client.end();
        resolve(result);
      };

      client.on('ready', () => {
        if (!hostKeyAccepted) { settle(fail('untrusted')); return; }
        connection.openedAt = this.now();
        settle({ ok: true, connection });
      });
      client.on('error', (error: Error & { level?: string; code?: string }) => {
        if (!settled) {
          settle(fail(hostKeyRejected ? 'untrusted' : error.level === 'client-authentication' ? 'unauthorized' : 'unreachable'));
          return;
        }
        this.lost(connection, hostKeyRejected ? 'untrusted' : 'unreachable');
      });
      client.on('close', () => {
        settle(fail(hostKeyRejected ? 'untrusted' : 'unreachable'));
        this.lost(connection, hostKeyRejected ? 'untrusted' : 'unreachable');
      });

      try {
        client.connect({
          host: this.options.host,
          port: this.options.port,
          username: this.options.username,
          privateKey,
          authHandler: ['publickey'],
          tryKeyboard: false,
          hostVerifier: (key: Buffer | string) => {
            hostKeyAccepted = typeof key !== 'string' && hostKeyMatchesPin(this.pin, key);
            hostKeyRejected = !hostKeyAccepted;
            return hostKeyAccepted;
          },
          algorithms: { serverHostKey: HOST_KEY_ALGORITHMS },
          readyTimeout: this.options.connectTimeoutMs ?? DEFAULT_CONNECT_TIMEOUT_MS,
          keepaliveInterval: KEEPALIVE_INTERVAL_MS,
          keepaliveCountMax: KEEPALIVE_COUNT_MAX,
        });
      } catch {
        settle(fail('unreachable'));
      }
    });
  }

  private lost(connection: Connection, failure: BorderRouterFailure = 'unreachable'): void {
    connection.dead = true;
    if (this.current === connection) this.current = undefined;
    if (!connection.retired && (connection.inFlight > 0 || connection.aborts.size > 0) && !connection.failureRecorded) {
      connection.failureRecorded = true;
      this.failed(failure);
    }
    for (const abort of [...connection.aborts]) abort(failure);
    if (connection.inFlight === 0) this.end(connection);
  }

  private end(connection: Connection): void {
    connection.client.end();
  }

  private runOn(connection: Connection, command: OtCtlCommand): Promise<Outcome> {
    const turn = this.tail.then(() => this.dispatch(connection, command));
    this.tail = turn.catch(() => undefined);
    return turn;
  }

  private dispatch(connection: Connection, command: OtCtlCommand): Promise<Outcome> {
    return new Promise<Outcome>(resolve => {
      let finished = false;
      let channel: ClientChannel | undefined;
      const finish = (outcome: Outcome): void => {
        if (finished) return;
        finished = true;
        clearTimeout(timer);
        connection.aborts.delete(abort);
        resolve(outcome);
      };
      const abort = (failure: BorderRouterFailure): void => finish(fail(failure));
      const unexpected = (note: string): void => {
        if (finished) return;
        this.noteRefusal(command, note);
        finish(fail('unexpected-response'));
      };
      const timer = setTimeout(() => {
        channel?.close();
        unexpected('no answer in time');
        this.lost(connection);
      }, this.timeoutMs);

      connection.aborts.add(abort);
      if (connection.dead) { this.lost(connection); abort('unreachable'); return; }

      const onChannel = (error: Error | undefined, stream: ClientChannel): void => {
        if (error !== undefined) { unexpected('the channel was refused'); return; }
        channel = stream;
        if (finished) { stream.close(); return; }
        const out: Buffer[] = [];
        const err: Buffer[] = [];
        let outSize = 0;
        let errSize = 0;
        stream.on('data', (chunk: Buffer) => {
          outSize += chunk.length;
          if (outSize > MAX_STDOUT_BYTES) { stream.close(); unexpected('answer too long'); return; }
          out.push(chunk);
        });
        stream.stderr.on('data', (chunk: Buffer) => {
          if (errSize < MAX_STDERR_BYTES) { err.push(chunk); errSize += chunk.length; }
        });
        stream.on('error', () => { stream.close(); unexpected('the channel failed'); });
        stream.on('close', (code: number | null | undefined, signal: string | null | undefined) => {
          if (finished) return;
          if ((code === undefined || code === null) && (signal === undefined || signal === null)) { unexpected('the channel closed without an exit status'); return; }
          const answer = parseOtCtlOutput(Buffer.concat(out).toString('utf8'), code ?? undefined);
          if (answer.kind === 'malformed') { unexpected(firstLine(Buffer.concat(err).toString('utf8'))); return; }
          this.loggedRefusals.delete(command);
          finish({ ok: true, value: answer });
        });
      };
      try {
        connection.client.exec(command, onChannel);
      } catch {
        this.lost(connection);
        abort('unreachable');
      }
    });
  }

  private noteRefusal(command: OtCtlCommand, note: string): void {
    if (note === '' || this.loggedRefusals.get(command) === note) return;
    this.loggedRefusals.set(command, note);
    this.options.log('warn', 'the border router refused a command or did not answer it', { command, stderr: note });
  }
}

function firstLine(text: string): string {
  return (text.split(/\r?\n/)[0] ?? '').replace(/[\u0000-\u001f\u007f]/g, '').slice(0, STDERR_LOG_CHARS);
}
