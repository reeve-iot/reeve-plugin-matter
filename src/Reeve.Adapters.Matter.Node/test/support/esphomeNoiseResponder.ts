import {
  createCipheriv,
  createDecipheriv,
  createHash,
  createHmac,
  createPublicKey,
  diffieHellman,
  generateKeyPairSync,
  type KeyObject,
} from 'node:crypto';

const PROTOCOL_NAME = 'Noise_NNpsk0_25519_ChaChaPoly_SHA256';
const SPKI_PREFIX = Buffer.from('302a300506032b656e032100', 'hex');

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
  return outputs === 2 ? [first, second] : [first, second, hmac(temp, Uint8Array.from([...second, 3]))];
}

const nonceFor = (counter: bigint): Buffer => {
  const nonce = Buffer.alloc(12);
  nonce.writeBigUInt64LE(counter, 4);
  return nonce;
};

export class ResponderCipher {
  #nonce = 0n;
  constructor(private readonly key: Uint8Array) {}

  encrypt(plaintext: Uint8Array): Uint8Array {
    const cipher = createCipheriv('chacha20-poly1305', this.key, nonceFor(this.#nonce++), { authTagLength: 16 });
    cipher.setAAD(new Uint8Array(), { plaintextLength: plaintext.length });
    return Uint8Array.from(Buffer.concat([cipher.update(plaintext), cipher.final(), cipher.getAuthTag()]));
  }

  decrypt(ciphertext: Uint8Array): Uint8Array {
    const body = ciphertext.subarray(0, ciphertext.length - 16);
    const decipher = createDecipheriv('chacha20-poly1305', this.key, nonceFor(this.#nonce++), { authTagLength: 16 });
    decipher.setAuthTag(ciphertext.subarray(ciphertext.length - 16));
    decipher.setAAD(new Uint8Array(), { plaintextLength: body.length });
    return Uint8Array.from(Buffer.concat([decipher.update(body), decipher.final()]));
  }
}

export class NoiseResponder {
  #chainingKey: Uint8Array;
  #hash: Uint8Array;
  #key: Uint8Array | undefined;
  #nonce = 0n;
  readonly #ephemeral: KeyObject = generateKeyPairSync('x25519').privateKey;
  #peerEphemeral: Uint8Array | undefined;

  constructor(options: { psk: Uint8Array; prologue: Uint8Array }) {
    this.#hash = sha256(Buffer.from(PROTOCOL_NAME, 'utf8'));
    this.#chainingKey = this.#hash;
    this.#mixHash(options.prologue);
    this.#mixKeyAndHash(options.psk);
  }

  readMessage(message: Uint8Array): Uint8Array {
    this.#peerEphemeral = message.subarray(0, 32);
    this.#mixHash(this.#peerEphemeral);
    this.#mixKey(this.#peerEphemeral);
    return this.#decryptAndHash(message.subarray(32));
  }

  writeMessage(payload: Uint8Array): Uint8Array {
    const ephemeral = Uint8Array.from(
      createPublicKey(this.#ephemeral).export({ type: 'spki', format: 'der' }).subarray(SPKI_PREFIX.length),
    );
    this.#mixHash(ephemeral);
    this.#mixKey(ephemeral);
    this.#mixKey(
      Uint8Array.from(
        diffieHellman({
          privateKey: this.#ephemeral,
          publicKey: createPublicKey({
            key: Buffer.concat([SPKI_PREFIX, Buffer.from(this.#peerEphemeral!)]),
            format: 'der',
            type: 'spki',
          }),
        }),
      ),
    );
    return Uint8Array.from([...ephemeral, ...this.#encryptAndHash(payload)]);
  }

  split(): { readonly receive: ResponderCipher; readonly send: ResponderCipher } {
    const [first, second] = hkdf(this.#chainingKey, new Uint8Array(), 2);
    return { receive: new ResponderCipher(first!), send: new ResponderCipher(second!) };
  }

  #mixHash(data: Uint8Array): void {
    this.#hash = sha256(this.#hash, data);
  }
  #mixKey(input: Uint8Array): void {
    const [chainingKey, key] = hkdf(this.#chainingKey, input, 2);
    this.#chainingKey = chainingKey!;
    this.#key = key!.subarray(0, 32);
    this.#nonce = 0n;
  }
  #mixKeyAndHash(input: Uint8Array): void {
    const [chainingKey, temp, key] = hkdf(this.#chainingKey, input, 3);
    this.#chainingKey = chainingKey!;
    this.#mixHash(temp!);
    this.#key = key!.subarray(0, 32);
    this.#nonce = 0n;
  }
  #encryptAndHash(plaintext: Uint8Array): Uint8Array {
    const cipher = createCipheriv('chacha20-poly1305', this.#key!, nonceFor(this.#nonce++), { authTagLength: 16 });
    cipher.setAAD(this.#hash, { plaintextLength: plaintext.length });
    const ciphertext = Uint8Array.from(Buffer.concat([cipher.update(plaintext), cipher.final(), cipher.getAuthTag()]));
    this.#mixHash(ciphertext);
    return ciphertext;
  }
  #decryptAndHash(ciphertext: Uint8Array): Uint8Array {
    const body = ciphertext.subarray(0, ciphertext.length - 16);
    const decipher = createDecipheriv('chacha20-poly1305', this.#key!, nonceFor(this.#nonce++), { authTagLength: 16 });
    decipher.setAuthTag(ciphertext.subarray(ciphertext.length - 16));
    decipher.setAAD(this.#hash, { plaintextLength: body.length });
    const plaintext = Uint8Array.from(Buffer.concat([decipher.update(body), decipher.final()]));
    this.#mixHash(ciphertext);
    return plaintext;
  }
}
