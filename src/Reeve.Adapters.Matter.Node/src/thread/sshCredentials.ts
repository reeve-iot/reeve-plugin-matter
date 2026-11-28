import { loadSsh2 } from './ssh2Module.js';

export interface SshCredential {
  readonly privateKey: string;
}

export type SshCredentialSupplier = () => SshCredential;

export type PrivateKeyRead = { readonly ok: true; readonly pem: string } | { readonly ok: false; readonly reason: string };

const BLOCK = /-----BEGIN ([A-Z0-9 ]+)-----([\s\S]*?)-----END \1-----/;
const BASE64 = /^[A-Za-z0-9+/]+={0,2}$/;
const NOT_A_KEY = 'threadBorderRouterSshPrivateKey is not a private key';
const ENCRYPTED = 'threadBorderRouterSshPrivateKey is an encrypted key; use an unencrypted dedicated key';

export function readPrivateKey(raw: string): PrivateKeyRead {
  const block = BLOCK.exec(raw.replace(/\\r|\\n/g, '\n'));
  if (block === null) return { ok: false, reason: NOT_A_KEY };
  const [, label, inner] = block as unknown as [string, string, string];
  if (label.includes('ENCRYPTED') || /Proc-Type:/.test(inner)) return { ok: false, reason: ENCRYPTED };

  const body = inner.replace(/\s+/g, '');
  if (!BASE64.test(body)) return { ok: false, reason: NOT_A_KEY };
  const pem = `-----BEGIN ${label}-----\n${body.match(/.{1,70}/g)!.join('\n')}\n-----END ${label}-----\n`;

  const parsed = loadSsh2().utils.parseKey(pem);
  if (parsed instanceof Error) {
    return { ok: false, reason: /encrypted/i.test(parsed.message) ? ENCRYPTED : NOT_A_KEY };
  }
  const key = Array.isArray(parsed) ? parsed[0] : parsed;
  return key !== undefined && key.isPrivateKey() ? { ok: true, pem } : { ok: false, reason: NOT_A_KEY };
}

export function createKeySupplier(pem: string): SshCredentialSupplier {
  return () => ({ privateKey: pem });
}
