import { describe, expect, it } from 'vitest';
import { utils } from 'ssh2';

import { createKeySupplier, readPrivateKey } from '../src/thread/sshCredentials.js';
import { flattenKey, generateKeyPair } from './support/sshKeys.js';

const ed25519 = generateKeyPair('ed25519');
const rsa = generateKeyPair('rsa');

function sameKey(left: string, right: string): boolean {
  const a = utils.parseKey(left);
  const b = utils.parseKey(right);
  return !(a instanceof Error) && !(b instanceof Error) && !Array.isArray(a) && !Array.isArray(b)
    && a.getPublicSSH().equals(b.getPublicSSH()) && a.getPrivatePEM() === b.getPrivatePEM();
}

describe('reading the private key parameter', () => {
  it('accepts a key as it was generated', () => {
    const read = readPrivateKey(ed25519.privateKey);
    expect(read.ok && sameKey(read.pem, ed25519.privateKey)).toBe(true);
  });

  it.each([
    ['spaces for line breaks', flattenKey(ed25519.privateKey)],
    ['no separators at all', ed25519.privateKey.trim().replace(/\n/g, '')],
    ['Windows line breaks and padding', `\r\n  ${ed25519.privateKey.replace(/\n/g, '\r\n')}  `],
    ['literal \\n sequences from an env file', ed25519.privateKey.trim().replace(/\n/g, '\\n')],
  ])('rebuilds a key pasted with %s', (_what, raw) => {
    const read = readPrivateKey(raw);
    expect(read.ok && sameKey(createKeySupplier(read.pem)().privateKey, ed25519.privateKey)).toBe(true);
  });

  it('rebuilds a flattened RSA key too', () => {
    const read = readPrivateKey(flattenKey(rsa.privateKey));
    expect(read.ok && sameKey(read.pem, rsa.privateKey)).toBe(true);
  });

  it.each([
    ['an empty value', '', /not a private key/],
    ['text that is no key', 'not a key', /not a private key/],
    ['a public key', 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA root@x', /not a private key/],
    ['a block with no body', '-----BEGIN OPENSSH PRIVATE KEY----- -----END OPENSSH PRIVATE KEY-----', /not a private key/],
    ['a block whose body is not a key', '-----BEGIN OPENSSH PRIVATE KEY-----\nAAAA\n-----END OPENSSH PRIVATE KEY-----', /not a private key/],
    ['a key cut short', ed25519.privateKey.slice(0, ed25519.privateKey.length - 90), /not a private key/],
    ['an encrypted OpenSSH key', generateKeyPair('ed25519', 'secret').privateKey, /encrypted/],
    ['a flattened encrypted OpenSSH key', flattenKey(generateKeyPair('ed25519', 'secret').privateKey), /encrypted/],
    ['a legacy encrypted PEM key', [
      '-----BEGIN RSA PRIVATE KEY-----', 'Proc-Type: 4,ENCRYPTED', 'DEK-Info: AES-128-CBC,00112233445566778899AABBCCDDEEFF', '',
      'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA', '-----END RSA PRIVATE KEY-----',
    ].join(' '), /encrypted/],
    ['an encrypted PKCS#8 key', '-----BEGIN ENCRYPTED PRIVATE KEY-----\nAAAA\n-----END ENCRYPTED PRIVATE KEY-----', /encrypted/],
  ])('refuses %s', (_what, raw, reason) => {
    const read = readPrivateKey(raw);
    expect(read.ok).toBe(false);
    if (!read.ok) expect(read.reason).toMatch(reason);
  });

  it('never quotes the key in a refusal', () => {
    const read = readPrivateKey(`${flattenKey(ed25519.privateKey).slice(0, -40)}`);
    expect(read.ok).toBe(false);
    if (!read.ok) expect(read.reason).not.toContain(ed25519.privateKey.split('\n')[1]!.slice(0, 20));
  });
});

describe('the credential supplier', () => {
  it('returns a new object on each call, so a certificate can be added to it later', () => {
    const supply = createKeySupplier(ed25519.privateKey);
    const first = supply();
    const second = supply();
    expect(first).toEqual(second);
    expect(first).not.toBe(second);
  });
});
