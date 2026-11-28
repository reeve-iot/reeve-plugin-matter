import { describe, expect, it } from 'vitest';

import {
  EsphomeHandshakeRejected,
  EsphomeProtocolError,
  NoiseTransport,
  PlaintextTransport,
  type ApiFrame,
} from '../src/esphome/frames.js';
import { NoiseResponder } from './support/esphomeNoiseResponder.js';

const toHex = (value: Uint8Array): string => Buffer.from(value).toString('hex');
const PSK = Uint8Array.from(Buffer.alloc(32, 7));

function plaintextRig() {
  const written: Uint8Array[] = [];
  const transport = new PlaintextTransport({ write: bytes => written.push(bytes) });
  transport.start();
  return { transport, written };
}

describe('the plaintext framing', () => {
  it('writes indicator, length, type, payload — in that order', () => {
    const { transport, written } = plaintextRig();
    transport.send(42, Uint8Array.from([1, 2, 3]));

    expect(toHex(written[0]!)).toBe('00032a010203');
  });

  it('reads a frame back out of the bytes', () => {
    const { transport } = plaintextRig();
    expect(transport.receive(Uint8Array.from([0x00, 0x03, 0x2a, 1, 2, 3]))).toEqual([
      { type: 42, payload: Uint8Array.from([1, 2, 3]) },
    ]);
  });

  it('waits for the rest of a frame that arrived in pieces', () => {
    const { transport } = plaintextRig();
    expect(transport.receive(Uint8Array.from([0x00, 0x03]))).toEqual([]);
    expect(transport.receive(Uint8Array.from([0x2a, 1]))).toEqual([]);
    expect(transport.receive(Uint8Array.from([2, 3]))).toEqual([{ type: 42, payload: Uint8Array.from([1, 2, 3]) }]);
  });

  it('gives back two frames that arrived in one chunk', () => {
    const { transport } = plaintextRig();
    const frames = transport.receive(Uint8Array.from([0x00, 0x01, 0x07, 9, 0x00, 0x00, 0x08]));

    expect(frames).toEqual([
      { type: 7, payload: Uint8Array.from([9]) },
      { type: 8, payload: Uint8Array.from([]) },
    ]);
  });

  it('buffers a frame right up to the largest one the protocol can carry', () => {
    const { transport } = plaintextRig();
    expect(transport.receive(Uint8Array.from([0x00, 0xff, 0xff, 0x03, 0x2a]))).toEqual([]);
  });

  it('refuses a length no ESPHome message can have, rather than buffering on it', () => {
    const { transport } = plaintextRig();
    expect(() => transport.receive(Uint8Array.from([0x00, 0x80, 0x80, 0x80, 0x01, 0x2a]))).toThrow(/payload/);
  });

  it('refuses a header varint that cannot end, rather than waiting for a byte that can never help', () => {
    const { transport } = plaintextRig();
    expect(() => transport.receive(Uint8Array.from([0x00, ...new Array<number>(10).fill(0xff)]))).toThrow(
      /64 bits/,
    );
  });

  it('names the mismatch when the device turns out to be encrypted', () => {
    const { transport } = plaintextRig();
    expect(() => transport.receive(Uint8Array.from([0x01, 0x00, 0x20]))).toThrow(/api encryption/);
  });
});

function noiseRig(options: { psk?: Uint8Array; responderPsk?: Uint8Array } = {}) {
  const psk = options.psk ?? PSK;
  const toDevice: Uint8Array[] = [];
  const transport = new NoiseTransport({ psk, write: bytes => toDevice.push(bytes) });
  const frames: ApiFrame[] = [];
  let peerName = '';
  transport.onReady(peer => (peerName = peer.name));

  const frameBody = (bytes: Uint8Array): Uint8Array => bytes.subarray(3);
  const wrap = (body: Uint8Array): Uint8Array =>
    Uint8Array.from([0x01, (body.length >> 8) & 0xff, body.length & 0xff, ...body]);

  transport.start();
  const clientHello = toDevice.shift()!;
  const responder = new NoiseResponder({
    psk: options.responderPsk ?? psk,
    prologue: Uint8Array.from([...new TextEncoder().encode('NoiseAPIInit'), ...clientHello.subarray(1, 3)]),
  });

  frames.push(
    ...transport.receive(
      wrap(Uint8Array.from([0x01, ...new TextEncoder().encode('esphome-proxy'), 0, ...new TextEncoder().encode('02:00:00:00:00:01'), 0])),
    ),
  );

  return { transport, toDevice, responder, frames, wrap, frameBody, clientHello, peer: () => peerName };
}

describe('the Noise handshake, against a responder written separately', () => {
  it('opens with an empty client hello, which is what the prologue is built from', () => {
    const rig = noiseRig();
    expect(toHex(rig.clientHello)).toBe('010000');
  });

  it('completes, and then carries a message each way', () => {
    const rig = noiseRig();

    const handshake = rig.frameBody(rig.toDevice.shift()!);
    expect(handshake[0]).toBe(0x00);
    rig.responder.readMessage(handshake.subarray(1));
    const answer = rig.responder.writeMessage(new Uint8Array());
    rig.transport.receive(rig.wrap(Uint8Array.from([0x00, ...answer])));

    expect(rig.transport.ready).toBe(true);
    expect(rig.peer()).toBe('esphome-proxy');

    const device = rig.responder.split();
    rig.transport.send(66, Uint8Array.from([0x08, 0x01]));
    const seen = device.receive.decrypt(rig.frameBody(rig.toDevice.shift()!));
    expect(toHex(seen)).toBe('004200020801');

    const inbound = device.send.encrypt(Uint8Array.from([0x00, 0x5d, 0x00, 0x01, 0x09]));
    expect(rig.transport.receive(rig.wrap(inbound))).toEqual([{ type: 93, payload: Uint8Array.from([9]) }]);
  });

  it('reports the firmware’s own words when the key is wrong', () => {
    const rig = noiseRig();
    rig.toDevice.shift();
    const reason = new TextEncoder().encode('Handshake MAC failure');

    expect(() => rig.transport.receive(rig.wrap(Uint8Array.from([0x01, ...reason])))).toThrow(
      EsphomeHandshakeRejected,
    );
  });

  it('refuses to carry a message before the handshake has finished', () => {
    const rig = noiseRig();
    expect(() => rig.transport.send(7, new Uint8Array())).toThrow(/handshake has not finished/);
  });

  it('names the mismatch when the device turns out not to be encrypted', () => {
    const transport = new NoiseTransport({ psk: PSK, write: () => undefined });
    transport.start();
    expect(() => transport.receive(Uint8Array.from([0x00, 0x03, 0x2a]))).toThrow(EsphomeProtocolError);
  });

  it('refuses an API protocol it does not speak', () => {
    const transport = new NoiseTransport({ psk: PSK, write: () => undefined });
    transport.start();
    expect(() => transport.receive(Uint8Array.from([0x01, 0x00, 0x01, 0x02]))).toThrow(/protocol 2/);
  });
});
