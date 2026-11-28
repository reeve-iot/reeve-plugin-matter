import { createHash, timingSafeEqual } from 'node:crypto';

const PIN = /^SHA256:([A-Za-z0-9+/]{43})$/;

export function parseHostKeyPin(raw: string): string | undefined {
  const match = PIN.exec(raw.trim());
  if (match === null) return undefined;
  return Buffer.from(match[1]!, 'base64').toString('base64').replace(/=+$/, '') === match[1] ? `SHA256:${match[1]}` : undefined;
}

export const fingerprintOf = (hostKey: Buffer): string =>
  `SHA256:${createHash('sha256').update(hostKey).digest('base64').replace(/=+$/, '')}`;

export function hostKeyMatchesPin(pin: string, hostKey: Buffer): boolean {
  const parsed = parseHostKeyPin(pin);
  if (parsed === undefined) return false;
  const expected = Buffer.from(parsed.slice('SHA256:'.length), 'base64');
  return timingSafeEqual(expected, createHash('sha256').update(hostKey).digest());
}
