import { describe, expect, it } from 'vitest';

import { fingerprintOf, hostKeyMatchesPin, parseHostKeyPin } from '../src/thread/sshHostKey.js';
import { generateKeyPair } from './support/sshKeys.js';

const ed25519 = generateKeyPair('ed25519');
const other = generateKeyPair('ed25519');

describe('the host-key pin', () => {
  it('accepts exactly what ssh-keygen -lf prints for a key', () => {
    expect(parseHostKeyPin(ed25519.fingerprint)).toBe(ed25519.fingerprint);
    expect(parseHostKeyPin(`  ${ed25519.fingerprint}\n`)).toBe(ed25519.fingerprint);
  });

  it.each([
    ['an empty value', ''],
    ['no algorithm prefix', ed25519.fingerprint.slice('SHA256:'.length)],
    ['an MD5 fingerprint', 'MD5:de:ad:be:ef:de:ad:be:ef:de:ad:be:ef:de:ad:be:ef'],
    ['a lower-case prefix', ed25519.fingerprint.replace('SHA256', 'sha256')],
    ['a digest that is too short', ed25519.fingerprint.slice(0, -2)],
    ['a digest that is too long', `${ed25519.fingerprint}A`],
    ['a padded digest', `${ed25519.fingerprint}=`],
    ['the whole ssh-keygen line', `256 ${ed25519.fingerprint} root@router (ED25519)`],
    ['a public key instead of a fingerprint', 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA'],
    ['characters outside base64', `SHA256:${'!'.repeat(43)}`],
    ['a digest that is not canonical base64', `SHA256:${'A'.repeat(42)}B`],
  ])('refuses %s', (_what, raw) => {
    expect(parseHostKeyPin(raw)).toBeUndefined();
  });
});

describe('verifying the key a server presents', () => {
  it('accepts the pinned key and refuses any other', () => {
    expect(hostKeyMatchesPin(ed25519.fingerprint, ed25519.publicBlob)).toBe(true);
    expect(hostKeyMatchesPin(ed25519.fingerprint, other.publicBlob)).toBe(false);
  });

  it('refuses a key of another type that shares no bytes with the pin, and an empty key', () => {
    expect(hostKeyMatchesPin(ed25519.fingerprint, generateKeyPair('ecdsa').publicBlob)).toBe(false);
    expect(hostKeyMatchesPin(ed25519.fingerprint, Buffer.alloc(0))).toBe(false);
  });

  it('refuses everything when the pin itself is not a fingerprint', () => {
    expect(hostKeyMatchesPin('', ed25519.publicBlob)).toBe(false);
    expect(hostKeyMatchesPin('SHA256:short', ed25519.publicBlob)).toBe(false);
  });

  it('computes the fingerprint ssh-keygen prints', () => {
    expect(fingerprintOf(ed25519.publicBlob)).toBe(ed25519.fingerprint);
  });
});
