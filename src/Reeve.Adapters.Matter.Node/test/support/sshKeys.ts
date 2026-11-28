import { createHash } from 'node:crypto';

import { utils } from 'ssh2';

export interface TestKeyPair {
  readonly privateKey: string;
  readonly publicBlob: Buffer;
  readonly fingerprint: string;
}

export function generateKeyPair(type: 'ed25519' | 'ecdsa' | 'rsa' = 'ed25519', passphrase?: string): TestKeyPair {
  const options = {
    ...(type === 'rsa' ? { bits: 2048 } : type === 'ecdsa' ? { bits: 256 } : {}),
    ...(passphrase === undefined ? {} : { passphrase, cipher: 'aes256-cbc' }),
  };
  for (let attempt = 0; attempt < 20; attempt++) {
    const pair = utils.generateKeyPairSync(type as 'ed25519', options as never);
    const parsed = utils.parseKey(pair.private, passphrase);
    if (parsed instanceof Error || Array.isArray(parsed)) continue;
    const publicBlob = parsed.getPublicSSH();
    return { privateKey: pair.private, publicBlob, fingerprint: fingerprintOf(publicBlob) };
  }
  throw new Error('ssh2 produced no parsable key in 20 attempts');
}

export function fingerprintOf(blob: Buffer): string {
  return `SHA256:${createHash('sha256').update(blob).digest('base64').replace(/=+$/, '')}`;
}

export const flattenKey = (pem: string): string => pem.trim().replace(/\r?\n/g, ' ');
