import { createHash, timingSafeEqual } from 'node:crypto';

const PIN = /^SHA256:([A-Za-z0-9+/]{43})$/;

/** Drops base64 padding in one pass; a `/=+$/` replace is quadratic on a long run of `=`. */
function unpadded(base64: string): string {
  let end = base64.length;
  while (end > 0 && base64.codePointAt(end - 1) === 0x3d) end--;
  return base64.slice(0, end);
}

export function parseHostKeyPin(raw: string): string | undefined {
  const match = PIN.exec(raw.trim());
  if (match === null) return undefined;
  return unpadded(Buffer.from(match[1]!, 'base64').toString('base64')) === match[1] ? `SHA256:${match[1]}` : undefined;
}

export const fingerprintOf = (hostKey: Buffer): string =>
  `SHA256:${unpadded(createHash('sha256').update(hostKey).digest('base64'))}`;

export function hostKeyMatchesPin(pin: string, hostKey: Buffer): boolean {
  const parsed = parseHostKeyPin(pin);
  if (parsed === undefined) return false;
  const expected = Buffer.from(parsed.slice('SHA256:'.length), 'base64');
  return timingSafeEqual(expected, createHash('sha256').update(hostKey).digest());
}
