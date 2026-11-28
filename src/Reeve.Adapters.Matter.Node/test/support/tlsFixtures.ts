import { readFileSync } from 'node:fs';

export const tlsFixture = (name: string): string => readFileSync(new URL(`../fixtures/tls/${name}`, import.meta.url), 'utf8');
export const CA_PEM = tlsFixture('ca.pem');
export const OTHER_CA_PEM = tlsFixture('other-ca.pem');
export const flatten = (pem: string): string => pem.replace(/\r?\n/g, '');
