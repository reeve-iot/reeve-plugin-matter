import { createHash, timingSafeEqual } from 'node:crypto';

export const MIN_PROXY_TOKEN_LENGTH = 32;

export class BleProxyTokenError extends Error {}

export function requireProxyToken(raw: string | undefined, source: string): string {
  const token = raw?.trim();
  if (token === undefined || token.length === 0) {
    throw new BleProxyTokenError(
      `${source} is required: the BLE proxy carries control of a radio and will not run unauthenticated`,
    );
  }
  if (token.length < MIN_PROXY_TOKEN_LENGTH) {
    throw new BleProxyTokenError(
      `${source} must be at least ${MIN_PROXY_TOKEN_LENGTH} characters — a shorter one is guessable ` +
        `from the same network faster than it would be noticed`,
    );
  }
  return token;
}

export function proxyTokenMatches(presented: string | undefined, expected: string): boolean {
  const digest = (value: string): Buffer => createHash('sha256').update(value, 'utf8').digest();
  return timingSafeEqual(digest(presented ?? ''), digest(expected));
}

export function tokenFromAuthorization(header: string | undefined): string | undefined {
  if (header === undefined) return undefined;
  const match = /^Bearer (.+)$/.exec(header.trim());
  return match?.[1]?.trim();
}
