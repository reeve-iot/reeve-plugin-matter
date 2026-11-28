import { describe, expect, it } from 'vitest';

import {
  MIN_PROXY_TOKEN_LENGTH,
  proxyTokenMatches,
  requireProxyToken,
  tokenFromAuthorization,
} from '../src/ble/proxyAuth.js';

const GOOD = 'a'.repeat(MIN_PROXY_TOKEN_LENGTH);

describe('the BLE proxy token is mandatory', () => {
  it('refuses to run without one', () => {
    expect(() => requireProxyToken(undefined, 'MATTER_BLE_PROXY_TOKEN')).toThrow(/required/);
    expect(() => requireProxyToken('', 'MATTER_BLE_PROXY_TOKEN')).toThrow(/required/);
  });

  it('refuses a whitespace-only value, which is what a half-finished config produces', () => {
    expect(() => requireProxyToken('   \n', 'MATTER_BLE_PROXY_TOKEN')).toThrow(/required/);
  });

  it('refuses one short enough to guess from the same network', () => {
    expect(() => requireProxyToken('a'.repeat(MIN_PROXY_TOKEN_LENGTH - 1), 'MATTER_BLE_PROXY_TOKEN')).toThrow(
      /at least/,
    );
  });

  it('accepts a good one, trimmed', () => {
    expect(requireProxyToken(` ${GOOD} `, 'MATTER_BLE_PROXY_TOKEN')).toBe(GOOD);
  });

  it('never puts the token in the message it throws', () => {
    const secret = `${GOOD}-secret-suffix`;
    try {
      requireProxyToken(secret.slice(0, 4), 'MATTER_BLE_PROXY_TOKEN');
      expect.unreachable('a short token must be refused');
    } catch (error) {
      expect(String(error)).not.toContain(secret.slice(0, 4));
    }
  });
});

describe('comparing tokens', () => {
  it('accepts the right one and refuses everything else', () => {
    expect(proxyTokenMatches(GOOD, GOOD)).toBe(true);
    expect(proxyTokenMatches(`${GOOD}x`, GOOD)).toBe(false);
    expect(proxyTokenMatches(GOOD.slice(0, -1), GOOD)).toBe(false);
    expect(proxyTokenMatches('', GOOD)).toBe(false);
  });

  it('handles a missing token without throwing, since that is the commonest presentation', () => {
    expect(proxyTokenMatches(undefined, GOOD)).toBe(false);
    expect(() => proxyTokenMatches('x', GOOD)).not.toThrow();
  });
});

describe('reading the Authorization header', () => {
  it('takes the bearer value', () => {
    expect(tokenFromAuthorization(`Bearer ${GOOD}`)).toBe(GOOD);
    expect(tokenFromAuthorization(`  Bearer ${GOOD}  `)).toBe(GOOD);
  });

  it('refuses a scheme it does not know rather than treating the whole header as a token', () => {
    expect(tokenFromAuthorization(`Basic ${GOOD}`)).toBeUndefined();
    expect(tokenFromAuthorization(GOOD)).toBeUndefined();
    expect(tokenFromAuthorization(undefined)).toBeUndefined();
    expect(tokenFromAuthorization('Bearer ')).toBeUndefined();
  });
});
