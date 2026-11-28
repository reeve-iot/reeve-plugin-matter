import {
  createCipheriv,
  createDecipheriv,
  createHmac,
  createPrivateKey,
  createPublicKey,
  diffieHellman,
  generateKeyPairSync,
  createHash,
  type KeyObject,
} from 'node:crypto';

const PROTOCOL_NAME = 'Noise_NNpsk0_25519_ChaChaPoly_SHA256';
const KEY_LENGTH = 32;
const TAG_LENGTH = 16;
const DH_LENGTH = 32;

const PKCS8_X25519_PREFIX = Buffer.from('302e020100300506032b656e04220420', 'hex');
const SPKI_X25519_PREFIX = Buffer.from('302a300506032b656e032100', 'hex');

const rawPublicKey = (key: KeyObject): Uint8Array =>
  Uint8Array.from(key.export({ type: 'spki', format: 'der' }).subarray(SPKI_X25519_PREFIX.length));

const privateKeyFrom = (scalar: Uint8Array): KeyObject =>
  createPrivateKey({
    key: Buffer.concat([PKCS8_X25519_PREFIX, Buffer.from(scalar)]),
    format: 'der',
    type: 'pkcs8',
  });

const publicKeyFrom = (raw: Uint8Array): KeyObject =>
  createPublicKey({ key: Buffer.concat([SPKI_X25519_PREFIX, Buffer.from(raw)]), format: 'der', type: 'spki' });

const sha256 = (...parts: readonly Uint8Array[]): Uint8Array => {
  const hash = createHash('sha256');
  for (const part of parts) hash.update(part);
  return Uint8Array.from(hash.digest());
};

const hmac = (key: Uint8Array, data: Uint8Array): Uint8Array =>
  Uint8Array.from(createHmac('sha256', key).update(data).digest());

function hkdf(chainingKey: Uint8Array, input: Uint8Array, outputs: 2 | 3): Uint8Array[] {
  const temp = hmac(chainingKey, input);
  const first = hmac(temp, Uint8Array.of(1));
  const second = hmac(temp, Uint8Array.from([...first, 2]));
  if (outputs === 2) return [first, second];
  return [first, second, hmac(temp, Uint8Array.from([...second, 3]))];
}

export class CipherState {
  #nonce = 0n;

  constructor(private readonly key: Uint8Array) {}

  encrypt(plaintext: Uint8Array, associatedData: Uint8Array = new Uint8Array()): Uint8Array {
    const cipher = createCipheriv('chacha20-poly1305', this.key, this.#chachaNonce(), { authTagLength: TAG_LENGTH });
    cipher.setAAD(associatedData, { plaintextLength: plaintext.length });
    const body = Buffer.concat([cipher.update(plaintext), cipher.final()]);
    this.#nonce++;
    return Uint8Array.from(Buffer.concat([body, cipher.getAuthTag()]));
  }

  decrypt(ciphertext: Uint8Array, associatedData: Uint8Array = new Uint8Array()): Uint8Array {
    if (ciphertext.length < TAG_LENGTH) {
      throw new Error('a Noise message is shorter than its own authentication tag');
    }
    const body = ciphertext.subarray(0, ciphertext.length - TAG_LENGTH);
    const decipher = createDecipheriv('chacha20-poly1305', this.key, this.#chachaNonce(), {
      authTagLength: TAG_LENGTH,
    });
    decipher.setAuthTag(ciphertext.subarray(ciphertext.length - TAG_LENGTH));
    decipher.setAAD(associatedData, { plaintextLength: body.length });
    const plaintext = Buffer.concat([decipher.update(body), decipher.final()]);
    this.#nonce++;
    return Uint8Array.from(plaintext);
  }

  #chachaNonce(): Buffer {
    const nonce = Buffer.alloc(12);
    nonce.writeBigUInt64LE(this.#nonce, 4);
    return nonce;
  }
}

export interface NoiseInitiatorOptions {
  readonly psk: Uint8Array;
  readonly prologue: Uint8Array;
  readonly ephemeralPrivateKey?: Uint8Array;
}

export class NoiseInitiator {
  #chainingKey: Uint8Array;
  #hash: Uint8Array;
  #key: Uint8Array | undefined;
  #nonce = 0n;
  readonly #ephemeral: KeyObject;
  #wrote = false;

  constructor(options: NoiseInitiatorOptions) {
    if (options.psk.length !== KEY_LENGTH) {
      throw new Error(`a Noise pre-shared key is 32 bytes; this one is ${options.psk.length}`);
    }
    this.#hash = sha256(Buffer.from(PROTOCOL_NAME, 'utf8'));
    this.#chainingKey = this.#hash;
    this.#mixHash(options.prologue);
    this.#mixKeyAndHash(options.psk);
    this.#ephemeral =
      options.ephemeralPrivateKey === undefined
        ? generateKeyPairSync('x25519').privateKey
        : privateKeyFrom(options.ephemeralPrivateKey);
  }

  get handshakeHash(): Uint8Array {
    return this.#hash;
  }

  writeMessage(payload: Uint8Array): Uint8Array {
    if (this.#wrote) throw new Error('this Noise handshake has already written its message');
    this.#wrote = true;
    const ephemeral = rawPublicKey(createPublicKey(this.#ephemeral));
    this.#mixHash(ephemeral);
    this.#mixKey(ephemeral);
    return Uint8Array.from([...ephemeral, ...this.#encryptAndHash(payload)]);
  }

  readMessage(message: Uint8Array): Uint8Array {
    if (!this.#wrote) throw new Error('this Noise handshake has not written its message yet');
    if (message.length < DH_LENGTH) throw new Error('a Noise handshake answer is missing its ephemeral key');
    const peerEphemeral = message.subarray(0, DH_LENGTH);
    this.#mixHash(peerEphemeral);
    this.#mixKey(peerEphemeral);
    this.#mixKey(
      Uint8Array.from(diffieHellman({ privateKey: this.#ephemeral, publicKey: publicKeyFrom(peerEphemeral) })),
    );
    return this.#decryptAndHash(message.subarray(DH_LENGTH));
  }

  split(): { readonly send: CipherState; readonly receive: CipherState } {
    const [first, second] = hkdf(this.#chainingKey, new Uint8Array(), 2);
    return { send: new CipherState(first!), receive: new CipherState(second!) };
  }

  #mixHash(data: Uint8Array): void {
    this.#hash = sha256(this.#hash, data);
  }

  #mixKey(input: Uint8Array): void {
    const [chainingKey, key] = hkdf(this.#chainingKey, input, 2);
    this.#chainingKey = chainingKey!;
    this.#key = key!.subarray(0, KEY_LENGTH);
    this.#nonce = 0n;
  }

  #mixKeyAndHash(input: Uint8Array): void {
    const [chainingKey, temp, key] = hkdf(this.#chainingKey, input, 3);
    this.#chainingKey = chainingKey!;
    this.#mixHash(temp!);
    this.#key = key!.subarray(0, KEY_LENGTH);
    this.#nonce = 0n;
  }

  #encryptAndHash(plaintext: Uint8Array): Uint8Array {
    const key = this.#key;
    if (key === undefined) throw new Error('a Noise handshake tried to encrypt before it had a key');
    const cipher = createCipheriv('chacha20-poly1305', key, this.#chachaNonce(), { authTagLength: TAG_LENGTH });
    cipher.setAAD(this.#hash, { plaintextLength: plaintext.length });
    const ciphertext = Uint8Array.from(
      Buffer.concat([cipher.update(plaintext), cipher.final(), cipher.getAuthTag()]),
    );
    this.#nonce++;
    this.#mixHash(ciphertext);
    return ciphertext;
  }

  #decryptAndHash(ciphertext: Uint8Array): Uint8Array {
    const key = this.#key;
    if (key === undefined) throw new Error('a Noise handshake tried to decrypt before it had a key');
    if (ciphertext.length < TAG_LENGTH) throw new Error('a Noise handshake answer is shorter than its own tag');
    const body = ciphertext.subarray(0, ciphertext.length - TAG_LENGTH);
    const decipher = createDecipheriv('chacha20-poly1305', key, this.#chachaNonce(), { authTagLength: TAG_LENGTH });
    decipher.setAuthTag(ciphertext.subarray(ciphertext.length - TAG_LENGTH));
    decipher.setAAD(this.#hash, { plaintextLength: body.length });
    const plaintext = Uint8Array.from(Buffer.concat([decipher.update(body), decipher.final()]));
    this.#nonce++;
    this.#mixHash(ciphertext);
    return plaintext;
  }

  #chachaNonce(): Buffer {
    const nonce = Buffer.alloc(12);
    nonce.writeBigUInt64LE(this.#nonce, 4);
    return nonce;
  }
}

export function decodeNoisePsk(base64Key: string): Uint8Array {
  const decoded = Buffer.from(base64Key, 'base64');
  if (decoded.length !== KEY_LENGTH) {
    throw new Error(
      `an ESPHome API encryption key is base64 of exactly 32 bytes; this one decodes to ${decoded.length}`,
    );
  }
  return Uint8Array.from(decoded);
}
