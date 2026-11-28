import { NoiseInitiator, type CipherState } from './noise.js';

export interface ApiFrame {
  readonly type: number;
  readonly payload: Uint8Array;
}

export interface ApiPeer {
  readonly name: string;
  readonly macAddress: string;
}

export class EsphomeProtocolError extends Error {}

export class EsphomeHandshakeRejected extends EsphomeProtocolError {}

export interface ApiTransport {
  readonly ready: boolean;
  start(): void;
  receive(chunk: Uint8Array): readonly ApiFrame[];
  send(type: number, payload: Uint8Array): void;
  onReady(listener: (peer: ApiPeer) => void): void;
}

class Incoming {
  #buffer = new Uint8Array(0);

  append(chunk: Uint8Array): void {
    const next = new Uint8Array(this.#buffer.length + chunk.length);
    next.set(this.#buffer);
    next.set(chunk, this.#buffer.length);
    this.#buffer = next;
  }

  get length(): number {
    return this.#buffer.length;
  }

  at(index: number): number {
    return this.#buffer[index]!;
  }

  slice(from: number, to: number): Uint8Array {
    return this.#buffer.slice(from, to);
  }

  consume(count: number): void {
    this.#buffer = this.#buffer.slice(count);
  }
}

const MAX_PAYLOAD_BYTES = 0xffff;

export interface PlaintextTransportOptions {
  readonly write: (bytes: Uint8Array) => void;
}

export class PlaintextTransport implements ApiTransport {
  readonly #incoming = new Incoming();
  readonly #write: (bytes: Uint8Array) => void;
  #ready = false;
  #onReady: ((peer: ApiPeer) => void) | undefined;

  constructor(options: PlaintextTransportOptions) {
    this.#write = options.write;
  }

  get ready(): boolean {
    return this.#ready;
  }

  start(): void {
    this.#ready = true;
    this.#onReady?.({ name: '', macAddress: '' });
  }

  onReady(listener: (peer: ApiPeer) => void): void {
    this.#onReady = listener;
  }

  send(type: number, payload: Uint8Array): void {
    this.#write(Uint8Array.from([0x00, ...bareVarint(payload.length), ...bareVarint(type), ...payload]));
  }

  receive(chunk: Uint8Array): readonly ApiFrame[] {
    this.#incoming.append(chunk);
    const frames: ApiFrame[] = [];
    for (;;) {
      if (this.#incoming.length < 3) return frames;
      if (this.#incoming.at(0) !== 0x00) {
        throw new EsphomeProtocolError(
          `an ESPHome plaintext frame started with 0x${this.#incoming.at(0).toString(16)} rather than 0x00 — ` +
            'the device is probably configured with api encryption while this adapter was given no key',
        );
      }
      const declared = readBareVarint(this.#incoming, 1);
      if (declared === undefined) return frames;
      const message = readBareVarint(this.#incoming, declared.end);
      if (message === undefined) return frames;
      const length = declared.value;
      if (length > MAX_PAYLOAD_BYTES) {
        throw new EsphomeProtocolError(
          `an ESPHome plaintext frame claims a ${length}-byte payload, past the ${MAX_PAYLOAD_BYTES}-byte maximum`,
        );
      }
      const start = message.end;
      if (this.#incoming.length < start + length) return frames;
      frames.push({ type: message.value, payload: this.#incoming.slice(start, start + length) });
      this.#incoming.consume(start + length);
    }
  }
}

export interface NoiseTransportOptions {
  readonly psk: Uint8Array;
  readonly write: (bytes: Uint8Array) => void;
  readonly ephemeralPrivateKey?: Uint8Array;
}

const NOISE_INDICATOR = 0x01;
const PROLOGUE_INIT = 'NoiseAPIInit';

type NoiseStage = 'idle' | 'serverHello' | 'handshake' | 'ready';

export class NoiseTransport implements ApiTransport {
  readonly #incoming = new Incoming();
  readonly #write: (bytes: Uint8Array) => void;
  readonly #psk: Uint8Array;
  readonly #ephemeralPrivateKey: Uint8Array | undefined;
  #noise: NoiseInitiator | undefined;
  #send: CipherState | undefined;
  #receive: CipherState | undefined;
  #stage: NoiseStage = 'idle';
  #onReady: ((peer: ApiPeer) => void) | undefined;
  #peer: ApiPeer = { name: '', macAddress: '' };

  constructor(options: NoiseTransportOptions) {
    this.#write = options.write;
    this.#psk = options.psk;
    this.#ephemeralPrivateKey = options.ephemeralPrivateKey;
  }

  get ready(): boolean {
    return this.#stage === 'ready';
  }

  onReady(listener: (peer: ApiPeer) => void): void {
    this.#onReady = listener;
  }

  start(): void {
    if (this.#stage !== 'idle') throw new EsphomeProtocolError('this ESPHome transport has already started');
    this.#noise = new NoiseInitiator({
      psk: this.#psk,
      prologue: Uint8Array.from([...new TextEncoder().encode(PROLOGUE_INIT), 0x00, 0x00]),
      ...(this.#ephemeralPrivateKey === undefined ? {} : { ephemeralPrivateKey: this.#ephemeralPrivateKey }),
    });
    this.#stage = 'serverHello';
    this.#writeFrame(new Uint8Array());
  }

  send(type: number, payload: Uint8Array): void {
    const cipher = this.#send;
    if (cipher === undefined) throw new EsphomeProtocolError('the ESPHome handshake has not finished');
    const message = new Uint8Array(4 + payload.length);
    new DataView(message.buffer).setUint16(0, type, false);
    new DataView(message.buffer).setUint16(2, payload.length, false);
    message.set(payload, 4);
    this.#writeFrame(cipher.encrypt(message));
  }

  receive(chunk: Uint8Array): readonly ApiFrame[] {
    this.#incoming.append(chunk);
    const frames: ApiFrame[] = [];
    for (;;) {
      if (this.#incoming.length < 3) return frames;
      if (this.#incoming.at(0) !== NOISE_INDICATOR) {
        throw new EsphomeProtocolError(
          `an ESPHome Noise frame started with 0x${this.#incoming.at(0).toString(16)} rather than 0x01 — ` +
            'the device is probably configured without api encryption while this adapter was given a key',
        );
      }
      const length = (this.#incoming.at(1) << 8) | this.#incoming.at(2);
      if (this.#incoming.length < 3 + length) return frames;
      const body = this.#incoming.slice(3, 3 + length);
      this.#incoming.consume(3 + length);
      const frame = this.#handle(body);
      if (frame !== undefined) frames.push(frame);
    }
  }

  #handle(body: Uint8Array): ApiFrame | undefined {
    switch (this.#stage) {
      case 'serverHello':
        this.#serverHello(body);
        return undefined;
      case 'handshake':
        this.#handshake(body);
        return undefined;
      case 'ready':
        return this.#data(body);
      default:
        throw new EsphomeProtocolError('an ESPHome frame arrived before the transport was started');
    }
  }

  #serverHello(body: Uint8Array): void {
    if (body.length < 1) throw new EsphomeProtocolError('the ESPHome device sent an empty server hello');
    if (body[0] !== 0x01) {
      throw new EsphomeProtocolError(
        `the ESPHome device chose API protocol ${body[0]}, which this adapter does not speak`,
      );
    }
    const [name, rest] = cString(body.subarray(1));
    const [macAddress] = cString(rest);
    const noise = this.#noise!;
    this.#peer = { name, macAddress };
    this.#stage = 'handshake';
    this.#writeFrame(Uint8Array.from([0x00, ...noise.writeMessage(new Uint8Array())]));
  }

  #handshake(body: Uint8Array): void {
    if (body.length < 1) throw new EsphomeProtocolError('the ESPHome device sent an empty handshake message');
    if (body[0] !== 0x00) {
      const reason = new TextDecoder().decode(body.subarray(1)).replace(/\0+$/, '');
      throw new EsphomeHandshakeRejected(
        `the ESPHome device refused the api encryption handshake: ${reason || 'no reason given'}`,
      );
    }
    const noise = this.#noise!;
    noise.readMessage(body.subarray(1));
    const split = noise.split();
    this.#send = split.send;
    this.#receive = split.receive;
    this.#stage = 'ready';
    this.#onReady?.(this.#peer);
  }

  #data(body: Uint8Array): ApiFrame {
    const plaintext = this.#receive!.decrypt(body);
    if (plaintext.length < 4) throw new EsphomeProtocolError('an ESPHome message is shorter than its own header');
    const view = new DataView(plaintext.buffer, plaintext.byteOffset, plaintext.byteLength);
    const type = view.getUint16(0, false);
    const length = view.getUint16(2, false);
    if (length > plaintext.length - 4) {
      throw new EsphomeProtocolError('an ESPHome message claims more payload than its frame carries');
    }
    return { type, payload: plaintext.subarray(4, 4 + length) };
  }

  #writeFrame(body: Uint8Array): void {
    this.#write(Uint8Array.from([NOISE_INDICATOR, (body.length >> 8) & 0xff, body.length & 0xff, ...body]));
  }
}

function readBareVarint(
  incoming: Incoming,
  from: number,
): { readonly value: number; readonly end: number } | undefined {
  let value = 0;
  let shift = 0;
  for (let at = from; at < incoming.length; at++) {
    const byte = incoming.at(at);
    value += (byte & 0x7f) * 2 ** shift;
    if ((byte & 0x80) === 0) return { value, end: at + 1 };
    shift += 7;
    if (shift > 63) {
      throw new EsphomeProtocolError('an ESPHome plaintext frame header carries a varint longer than 64 bits');
    }
  }
  return undefined;
}

function bareVarint(value: number): number[] {
  const bytes: number[] = [];
  let rest = value;
  while (rest > 0x7f) {
    bytes.push((rest & 0x7f) | 0x80);
    rest >>>= 7;
  }
  bytes.push(rest);
  return bytes;
}

function cString(data: Uint8Array): [string, Uint8Array] {
  const end = data.indexOf(0);
  if (end < 0) return [new TextDecoder().decode(data), new Uint8Array()];
  return [new TextDecoder().decode(data.subarray(0, end)), data.subarray(end + 1)];
}
