import type { NetworkInterfaceInfo } from 'node:os';

import { describe, expect, it } from 'vitest';

import type { HostInterfaces } from '../src/matter/mdnsInterface.js';
import {
  REST_PROBE_TIMEOUT_MS,
  matchesBorderAgentId,
  probeRestUrl,
  probeScopeOf,
  probeUrls,
} from '../src/thread/borderRouterProbe.js';
import { BA_ID } from './support/meshcopServices.js';

type Call = { url: string; init: RequestInit };

function fakeFetch(answer: (url: string) => Response | Promise<Response> | Error) {
  const calls: Call[] = [];
  const doFetch = async (url: string, init: RequestInit): Promise<Response> => {
    calls.push({ url, init });
    const result = await answer(url);
    if (result instanceof Error) throw result;
    return result;
  };
  return { calls, doFetch };
}

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status });

const entry = (address: string, family: 'IPv4' | 'IPv6', cidr: string, internal = false): NetworkInterfaceInfo =>
  ({ address, family, cidr, internal, netmask: '', mac: '', scopeid: 0 }) as NetworkInterfaceInfo;

const host: HostInterfaces = {
  lo: [entry('127.0.0.1', 'IPv4', '127.0.0.1/8', true)],
  eth0: [entry('192.0.2.2', 'IPv4', '192.0.2.2/24'), entry('fd00::2', 'IPv6', 'fd00::2/64')],
  docker0: [entry('172.17.0.1', 'IPv4', '172.17.0.1/16')],
};
const scope = probeScopeOf(host, 'eth0');

describe('which addresses may be probed', () => {
  it('is IPv4 on the mDNS subnet first, then IPv6, never link-local, loopback, unspecified or multicast', () => {
    expect(
      probeUrls(['fd00::1', '192.0.2.5', 'fe80::1', '169.254.3.3', '127.0.0.1', '0.0.0.0', '::1', '::', 'ff02::1', '224.0.0.1', '192.0.2.9'], scope),
    ).toEqual(['http://192.0.2.5:8081', 'http://192.0.2.9:8081', 'http://[fd00::1]:8081']);
  });

  it('never asks this host about itself, on either family', () => {
    expect(probeUrls(['192.0.2.2', 'fd00::2', '172.17.0.1'], scope)).toEqual([]);
  });

  it('asks only an IPv4 address on the mDNS interface, not one a router claims on another network', () => {
    expect(probeUrls(['10.1.2.3', '172.17.0.7', '192.0.2.40'], scope)).toEqual(['http://192.0.2.40:8081']);
  });

  it('takes every external interface as on-link when mDNS is not pinned to one', () => {
    expect(probeUrls(['172.17.0.7', '10.1.2.3'], probeScopeOf(host, undefined))).toEqual(['http://172.17.0.7:8081']);
  });

  it('is bounded, so a router advertising many addresses is not a probe amplifier', () => {
    const many = Array.from({ length: 8 }, (_, i) => `192.0.2.${i + 10}`);
    expect(probeUrls(many, scope).length).toBeLessThanOrEqual(3);
  });
});

describe('the ba-id match rule', () => {
  it('accepts the JSON string equal to the TXT id, in either case', () => {
    expect(matchesBorderAgentId(JSON.stringify(BA_ID), BA_ID)).toBe(true);
    expect(matchesBorderAgentId(JSON.stringify(BA_ID.toUpperCase()), BA_ID)).toBe(true);
  });

  it.each([
    ['another id', JSON.stringify('ff'.repeat(16))],
    ['a bare number', '12'],
    ['an object', JSON.stringify({ id: BA_ID })],
    ['not JSON', BA_ID],
    ['empty', ''],
  ])('refuses %s', (_name, body) => {
    expect(matchesBorderAgentId(body, BA_ID)).toBe(false);
  });
});

describe('probing a router for its REST URL', () => {
  const router = { borderAgentId: BA_ID, addresses: ['192.0.2.5', 'fd00::1'] };
  const probe = (r: Parameters<typeof probeRestUrl>[0], doFetch: Parameters<typeof probeRestUrl>[2]) => probeRestUrl(r, scope, doFetch);

  it('offers the URL whose ba-id equals the TXT id, asking only GET /node/ba-id on port 8081', async () => {
    const { calls, doFetch } = fakeFetch(() => json(BA_ID));
    expect(await probe(router, doFetch)).toBe('http://192.0.2.5:8081');
    expect(calls).toHaveLength(1);
    expect(calls[0]!.url).toBe('http://192.0.2.5:8081/node/ba-id');
    expect(calls[0]!.init.method).toBe('GET');
    expect(calls[0]!.init.signal).toBeInstanceOf(AbortSignal);
    expect(REST_PROBE_TIMEOUT_MS).toBe(2_000);
  });

  it('never follows a redirect to some other host', async () => {
    const { calls, doFetch } = fakeFetch(() => json(BA_ID));
    await probe(router, doFetch);
    expect(calls[0]!.init.redirect).toBe('error');
  });

  it('brackets an IPv6 literal', async () => {
    const { doFetch } = fakeFetch(url => (url.includes('[fd00::1]') ? json(BA_ID) : new Error('refused')));
    expect(await probe({ ...router, addresses: ['fd00::1'] }, doFetch)).toBe('http://[fd00::1]:8081');
  });

  it('records nothing when another service answers on 8081 with another id', async () => {
    const { calls, doFetch } = fakeFetch(() => json('ff'.repeat(16)));
    expect(await probe(router, doFetch)).toBeUndefined();
    expect(calls.map(c => c.url)).toEqual([
      'http://192.0.2.5:8081/node/ba-id',
      'http://[fd00::1]:8081/node/ba-id',
    ]);
  });

  it('moves on from an address that refuses, times out or answers an error', async () => {
    const { doFetch } = fakeFetch(url => (url.includes('192.0.2') ? new Error('timeout') : json(BA_ID)));
    expect(await probe(router, doFetch)).toBe('http://[fd00::1]:8081');
    const error = fakeFetch(() => json(BA_ID, 500));
    expect(await probe(router, error.doFetch)).toBeUndefined();
  });

  it('releases the connection of an answer it will not read', async () => {
    let cancelled = false;
    const body = new ReadableStream({ pull: c => c.enqueue(new TextEncoder().encode('x')), cancel: () => void (cancelled = true) });
    const { doFetch } = fakeFetch(() => new Response(body, { status: 503 }));
    expect(await probe({ ...router, addresses: ['192.0.2.5'] }, doFetch)).toBeUndefined();
    expect(cancelled).toBe(true);
  });

  it('does not probe at all when the router advertised no id to verify against', async () => {
    const { calls, doFetch } = fakeFetch(() => json(BA_ID));
    expect(await probe({ addresses: ['192.0.2.5'] }, doFetch)).toBeUndefined();
    expect(calls).toHaveLength(0);
  });

  it('gives up on an answer that does not end, rather than buffering it', async () => {
    const endless = new Response(new ReadableStream({ pull: c => c.enqueue(new TextEncoder().encode('x'.repeat(1024))) }));
    const { doFetch } = fakeFetch(() => endless);
    expect(await probe({ ...router, addresses: ['192.0.2.5'] }, doFetch)).toBeUndefined();
  });
});
