import { describe, expect, it } from 'vitest';

import { NoiseInitiator } from '../src/esphome/noise.js';

const hex = (value: string): Uint8Array => Uint8Array.from(Buffer.from(value, 'hex'));
const toHex = (value: Uint8Array): string => Buffer.from(value).toString('hex');

const VECTOR = {
  prologue: '4a6f686e2047616c74',
  psk: '54686973206973206d7920417573747269616e20706572737065637469766521',
  initEphemeral: '893e28b9dc6ca8d611ab664754b8ceb7bac5117349a4439a6b0569da977c464a',
  handshakeHash: 'f4d03dc34495c95729ea6de9e1b59004b59733102488b3e24bc441e0be208eaf',
  messages: [
    {
      payload: '4c756477696720766f6e204d69736573',
      ciphertext:
        'ca35def5ae56cec33dc2036731ab14896bc4c75dbb07a61f879f8e3afa4c794479b962b8aff8485742ac32f905ba45369e2465fb59e138a93d67a0d1266b6a54',
    },
    {
      payload: '4d757272617920526f746862617264',
      ciphertext:
        '95ebc60d2b1fa672c1f46a8aa265ef51bfe38e7ccb39ec5be34069f144808843d6062704d5a9c422a8e834423f8c1feada7e8d0d910a1a2cd030fb584221e3',
    },
    { payload: '462e20412e20486179656b', ciphertext: 'e632c3763d7669067383433197a3baddf146e9e70ad4b4e9e59e0f' },
    { payload: '4361726c204d656e676572', ciphertext: '64c6bee32ea91c8474bb4c21d7a700109ad45af77b29764ba5eb1e' },
    {
      payload: '4a65616e2d426170746973746520536179',
      ciphertext: 'e2fa0bed0603b62d3ccac2ecabbf3fe33f3e86514909b323361626266cb2471cc8',
    },
    {
      payload: '457567656e2042f6686d20766f6e2042617765726b',
      ciphertext: '0c01dc9cec1fe4ddd692e8dd32188aa351088dc91183639a53b57aa4692b5ebdef8b8ca111',
    },
  ],
} as const;

const initiatorFromVector = (): NoiseInitiator =>
  new NoiseInitiator({
    psk: hex(VECTOR.psk),
    prologue: hex(VECTOR.prologue),
    ephemeralPrivateKey: hex(VECTOR.initEphemeral),
  });

describe('Noise_NNpsk0_25519_ChaChaPoly_SHA256', () => {
  it('reproduces the reference vector byte for byte, handshake and transport', () => {
    const initiator = initiatorFromVector();

    expect(toHex(initiator.writeMessage(hex(VECTOR.messages[0].payload)))).toBe(VECTOR.messages[0].ciphertext);
    expect(toHex(initiator.readMessage(hex(VECTOR.messages[1].ciphertext)))).toBe(VECTOR.messages[1].payload);

    expect(toHex(initiator.handshakeHash)).toBe(VECTOR.handshakeHash);

    const { send, receive } = initiator.split();
    expect(toHex(send.encrypt(hex(VECTOR.messages[2].payload)))).toBe(VECTOR.messages[2].ciphertext);
    expect(toHex(receive.decrypt(hex(VECTOR.messages[3].ciphertext)))).toBe(VECTOR.messages[3].payload);
    expect(toHex(send.encrypt(hex(VECTOR.messages[4].payload)))).toBe(VECTOR.messages[4].ciphertext);
    expect(toHex(receive.decrypt(hex(VECTOR.messages[5].ciphertext)))).toBe(VECTOR.messages[5].payload);
  });

  it('refuses the peer entirely when the pre-shared key is wrong', () => {
    const wrong = new NoiseInitiator({
      psk: hex(VECTOR.psk.replace(/^54/, '55')),
      prologue: hex(VECTOR.prologue),
      ephemeralPrivateKey: hex(VECTOR.initEphemeral),
    });
    wrong.writeMessage(hex(VECTOR.messages[0].payload));

    expect(() => wrong.readMessage(hex(VECTOR.messages[1].ciphertext))).toThrow();
  });

  it('refuses a pre-shared key that is not 32 bytes, by name', () => {
    expect(() => new NoiseInitiator({ psk: new Uint8Array(16), prologue: new Uint8Array() })).toThrow(/32 bytes/);
  });

  it('refuses a ciphertext that was tampered with', () => {
    const initiator = initiatorFromVector();
    initiator.writeMessage(hex(VECTOR.messages[0].payload));
    initiator.readMessage(hex(VECTOR.messages[1].ciphertext));
    const { receive } = initiator.split();

    const tampered = hex(VECTOR.messages[3].ciphertext);
    tampered[0] ^= 0x01;
    expect(() => receive.decrypt(tampered)).toThrow();
  });

  it('makes a fresh ephemeral when it is not given one', () => {
    const options = { psk: hex(VECTOR.psk), prologue: hex(VECTOR.prologue) };
    const first = new NoiseInitiator(options).writeMessage(new Uint8Array());
    const second = new NoiseInitiator(options).writeMessage(new Uint8Array());

    expect(toHex(first)).not.toBe(toHex(second));
  });
});
