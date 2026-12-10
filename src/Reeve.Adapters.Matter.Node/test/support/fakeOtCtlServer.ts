import type { AddressInfo, Socket } from 'node:net';

import { Server, utils, type AcceptConnection, type ExecInfo, type RejectConnection, type ServerChannel } from 'ssh2';

import { generateKeyPair, type TestKeyPair } from './sshKeys.js';

export interface Reply {
  readonly stdout?: string;
  readonly stderr?: string;
  readonly exitCode?: number;
  readonly hang?: boolean;
  readonly refuse?: boolean;
  readonly noExitStatus?: boolean;
  readonly after?: Promise<void>;
}

export interface FakeServerOptions {
  readonly hostKeys?: readonly TestKeyPair[];
  readonly authorized?: readonly Buffer[];
  readonly answer?: (command: string, connection: number) => Reply;
}

export const GOOD_ANSWERS: Readonly<Record<string, string>> = {
  'state': 'leader\nDone\n',
  'networkname': 'OpenThread-1234\nDone\n',
  'extpanid': '1111111122222222\nDone\n',
  'ba id': 'aa11bb22cc33dd44ee55ff6600778899\nDone\n',
  'version': 'OPENTHREAD/thread-reference-20230119; POSIX\nDone\n',
  'router list': '8 24 50\nDone\n',
  'child list': '1 2\nDone\n',
  'dataset active -x':
    '0e080000000000010000000300001935060004001fffe0020811111111222222220708fd00000000000000051000112233445566778899aabbccddeeff030f4f70656e5468726561642d31323334010212340c0402a0f7f8\nDone\n',
};

export class FakeOtCtlServer {
  readonly commands: { command: string; connection: number }[] = [];
  readonly authMethods: string[] = [];
  readonly closed: number[] = [];
  overlaps = 0;
  connections = 0;
  authAttempts = 0;
  port = 0;
  authorized: Buffer[];
  answer: (command: string, connection: number) => Reply;
  private readonly server: Server;
  private readonly sockets = new Set<Socket>();
  private readonly clients = new Map<number, { _protocol: { _hostKeys: Record<string, unknown>; rekey(): void } }>();
  private readonly socketOf = new Map<number, Socket>();
  private session: { readonly connection: number; cutOff(): void } | undefined;

  constructor(options: FakeServerOptions = {}) {
    const hostKeys = options.hostKeys ?? [generateKeyPair('ed25519')];
    this.authorized = [...(options.authorized ?? [])];
    this.answer = options.answer ?? (command => ({ stdout: GOOD_ANSWERS[command] ?? '', exitCode: command in GOOD_ANSWERS ? 0 : 1 }));
    this.server = new Server({ hostKeys: hostKeys.map(key => key.privateKey) }, client => {
      const id = ++this.connections;
      const socket = (client as unknown as { _sock: Socket })._sock;
      this.sockets.add(socket);
      this.socketOf.set(id, socket);
      this.clients.set(id, client as never);
      socket.on('close', () => this.sockets.delete(socket));
      client.on('authentication', context => {
        this.authAttempts++;
        this.authMethods.push(context.method);
        const known = context.method === 'publickey' ? this.authorized.find(blob => blob.equals(context.key.data)) : undefined;
        if (context.method === 'publickey' && known !== undefined) {
          if (context.signature === undefined) { context.accept(); return; }
          const key = utils.parseKey(`${context.key.algo} ${known.toString('base64')}`);
          if (!(key instanceof Error) && !Array.isArray(key) && key.verify(context.blob!, context.signature, context.hashAlgo)) {
            context.accept();
            return;
          }
        }
        context.reject(['publickey']);
      });
      client.on('ready', () => client.on('session', accept => {
        const session = accept();
        session.on('exec', (acceptExec, rejectExec, info) => this.serveExec(id, acceptExec, rejectExec, info));
      }));
      client.on('close', () => {
        this.closed.push(id);
        if (this.session?.connection === id) this.session = undefined;
      });
      client.on('error', () => undefined);
    });
  }

  private serveExec(id: number, acceptExec: AcceptConnection<ServerChannel>, rejectExec: RejectConnection, info: ExecInfo): void {
    this.commands.push({ command: info.command, connection: id });
    const reply = this.answer(info.command, id);
    if (reply.refuse) { rejectExec(); return; }
    const stream = acceptExec();
    let over = false;
    const mine = { connection: id, cutOff: (): void => { over = true; stream.exit(0); stream.end(); } };
    if (this.session !== undefined) {
      this.overlaps++;
      this.session.cutOff();
    }
    this.session = mine;
    stream.on('close', () => { if (this.session === mine) this.session = undefined; });
    const respond = (): void => {
      if (over || reply.hang) return;
      if (reply.stderr !== undefined) stream.stderr.write(reply.stderr);
      if (reply.stdout !== undefined) stream.write(reply.stdout);
      if (!reply.noExitStatus) stream.exit(reply.exitCode ?? 0);
      stream.end();
      if (this.session === mine) this.session = undefined;
    };
    if (reply.after === undefined) respond();
    else void reply.after.then(respond);
  }

  async listen(): Promise<this> {
    await new Promise<void>(resolve => this.server.listen(0, '127.0.0.1', resolve));
    this.port = (this.server.address() as AddressInfo).port;
    return this;
  }

  dropAll(): void {
    for (const socket of this.sockets) socket.destroy();
  }

  dropConnection(connection: number): void {
    this.socketOf.get(connection)?.destroy();
  }

  rekeyWithHostKey(key: TestKeyPair): void {
    const parsed = utils.parseKey(key.privateKey);
    if (parsed instanceof Error || Array.isArray(parsed)) throw new Error('the host key does not parse');
    for (const client of this.clients.values()) {
      client._protocol._hostKeys[parsed.type] = parsed;
      client._protocol.rekey();
    }
  }

  async stop(): Promise<void> {
    this.dropAll();
    await new Promise<void>(resolve => this.server.close(() => resolve()));
  }

  commandsOn(connection: number): string[] {
    return this.commands.filter(entry => entry.connection === connection).map(entry => entry.command);
  }
}
