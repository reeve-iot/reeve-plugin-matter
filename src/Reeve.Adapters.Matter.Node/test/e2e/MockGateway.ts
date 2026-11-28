import { createServer, type Server } from 'node:http';
import { AddressInfo } from 'node:net';
import { gunzipSync } from 'node:zlib';

import {
  SessionProtocol,
  type AdapterCommand,
  type AdapterCommandResponse,
  type AdapterHealthMessage,
  type SessionEnvelope,
  type SnapshotPayload,
} from '@reeve-iot/workload-client';
import { WebSocketServer, type WebSocket } from 'ws';

import {
  MatterDataKind,
  MatterReverseCommandKind,
  type MatterKvRequest,
  type MatterKvResponse,
} from '../../src/protocol/matterSessionFrames.js';

export interface Connection {
  readonly socket: WebSocket;
  readonly authorization: string | undefined;
  readonly url: string | undefined;
}

export class MockKvBackend {
  answer = true;
  readonly requests: MatterKvRequest[] = [];

  private storeBytes: Uint8Array | undefined;
  private generation = 0;
  private writerId = '00000000-0000-0000-0000-000000000000';
  failNextWith: string | undefined;

  overwriteAs(writerId: string, bytes: Uint8Array): void {
    this.storeBytes = bytes;
    this.writerId = writerId;
    this.generation += 1;
  }

  get currentGeneration(): number {
    return this.generation;
  }

  get storedBytes(): Uint8Array | undefined {
    return this.storeBytes;
  }

  get storedText(): string {
    return this.storeBytes === undefined ? '' : gunzipSync(this.storeBytes).toString('utf8');
  }

  receive(request: MatterKvRequest): void {
    this.requests.push(request);
  }

  handle(request: MatterKvRequest): MatterKvResponse {
    if (this.failNextWith !== undefined) {
      const errorCode = this.failNextWith;
      this.failNextWith = undefined;
      return {
        requestId: request.requestId,
        success: false,
        generation: this.generation,
        writerId: this.writerId,
        errorCode,
        errorMessage: `forced ${errorCode}`,
      };
    }

    if (request.op === 'load') {
      return {
        requestId: request.requestId,
        success: true,
        generation: this.generation,
        writerId: this.writerId,
        ...(this.storeBytes === undefined
          ? {}
          : { store: Buffer.from(this.storeBytes).toString('base64') }),
      };
    }

    if (request.op === 'save' || request.op === 'check') {
      if (request.expectedGeneration !== this.generation) {
        return {
          requestId: request.requestId,
          success: false,
          generation: this.generation,
          writerId: this.writerId,
          errorCode: 'generation_conflict',
          errorMessage: `expected ${request.expectedGeneration}, holding ${this.generation}`,
        };
      }
      if (request.op === 'check') {
        return { requestId: request.requestId, success: true, generation: this.generation, writerId: this.writerId };
      }
      this.storeBytes =
        request.store === undefined ? undefined : new Uint8Array(Buffer.from(request.store, 'base64'));
      this.generation += 1;
      this.writerId = request.writerId;
      return {
        requestId: request.requestId,
        success: true,
        generation: this.generation,
        writerId: this.writerId,
      };
    }

    return {
      requestId: request.requestId,
      success: false,
      generation: this.generation,
      errorCode: 'malformed_request',
      errorMessage: `unknown op ${request.op}`,
    };
  }
}

export class MockGateway {
  private readonly http: Server;
  private readonly wss: WebSocketServer;

  readonly frames: SessionEnvelope[] = [];
  readonly connections: Connection[] = [];

  answerHello = true;
  heartbeatSeconds = 30;
  readonly kv = new MockKvBackend();

  private constructor(http: Server, wss: WebSocketServer) {
    this.http = http;
    this.wss = wss;
  }

  static async start(): Promise<MockGateway> {
    const http = createServer();
    const wss = new WebSocketServer({ server: http });
    const gateway = new MockGateway(http, wss);

    wss.on('connection', (socket, request) => {
      const connection: Connection = {
        socket,
        authorization: request.headers.authorization,
        url: request.url,
      };
      gateway.connections.push(connection);

      socket.on('message', raw => {
        const parsed = SessionProtocol.parseBytes(new Uint8Array(raw as Buffer));
        if (!parsed.isSuccess) {
          throw new Error(`gateway could not parse a frame: ${parsed.error}`);
        }
        gateway.frames.push(parsed.envelope);

        if (parsed.envelope.type === 'hello' && gateway.answerHello) {
          gateway.send(
            socket,
            SessionProtocol.createHelloAck({
              protocol: { version: '1', minSupported: '1' },
              heartbeatSeconds: gateway.heartbeatSeconds,
              sessionId: 's-1',
            }),
          );
        }

        if (parsed.envelope.type === 'data' && parsed.envelope.dataKind === MatterDataKind.KvRequest) {
          const request = parsed.envelope.payload as MatterKvRequest;
          gateway.kv.receive(request);
          if (gateway.kv.answer) {
            const response = gateway.kv.handle(request);
            gateway.send(
              socket,
              SessionProtocol.createCommand({
                commandKind: MatterReverseCommandKind.KvResponse,
                correlationId: response.requestId,
                payloadJson: JSON.stringify(response),
              }),
            );
          }
        }
      });
    });

    await new Promise<void>(resolve => http.listen(0, '127.0.0.1', resolve));
    return gateway;
  }

  get port(): number {
    return (this.http.address() as AddressInfo).port;
  }

  url(instanceId: string): string {
    return `ws://127.0.0.1:${this.port}/ws/workloads/${instanceId}`;
  }

  get latest(): WebSocket | undefined {
    return this.connections.at(-1)?.socket;
  }

  private send(socket: WebSocket, envelope: SessionEnvelope): void {
    socket.send(SessionProtocol.serialize(envelope));
  }

  sendCommand(command: AdapterCommand): void {
    const socket = this.latest;
    if (socket === undefined) throw new Error('no connection to send a command on');
    this.send(socket, SessionProtocol.createCommand(command));
  }

  sendReauth(reason: string): void {
    this.send(this.latest!, SessionProtocol.createReauth({ reason }));
  }

  sendClose(reason: string): void {
    this.send(this.latest!, SessionProtocol.createClose({ reason }));
  }

  dropLatest(): void {
    this.latest?.terminate();
  }

  framesOfType(type: string): SessionEnvelope[] {
    return this.frames.filter(f => f.type === type);
  }

  get snapshots(): SnapshotPayload[] {
    return this.framesOfType('snapshot').map(f => f.payload as SnapshotPayload);
  }

  get healths(): AdapterHealthMessage[] {
    return this.frames
      .filter(f => f.type === 'data' && f.dataKind === 'health')
      .map(f => f.payload as AdapterHealthMessage);
  }

  get commandResponses(): AdapterCommandResponse[] {
    return this.framesOfType('commandResponse').map(f => f.payload as AdapterCommandResponse);
  }

  customData(dataKind: string): SessionEnvelope[] {
    return this.frames.filter(f => f.type === 'data' && f.dataKind === dataKind);
  }

  async waitFor(description: string, predicate: () => boolean, timeoutMs = 5000): Promise<void> {
    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      if (predicate()) return;
      await new Promise(resolve => setTimeout(resolve, 10));
    }
    throw new Error(
      `timed out waiting for ${description}. Frames seen: ${this.frames
        .map(f => `${f.type}${f.dataKind ? `(${f.dataKind})` : ''}`)
        .join(', ')}`,
    );
  }

  async stop(): Promise<void> {
    for (const { socket } of this.connections) socket.terminate();
    await new Promise<void>(resolve => this.wss.close(() => resolve()));
    await new Promise<void>(resolve => this.http.close(() => resolve()));
  }
}
