import { describe, expect, it } from 'vitest';

import { PROBE_REFRESH_MS, createBorderRouterBrowser, type MeshcopSource } from '../src/thread/borderRouterBrowser.js';
import { MAX_BORDER_ROUTERS, type MeshcopService } from '../src/thread/meshcop.js';
import { service } from './support/meshcopServices.js';

function harness(initial: MeshcopService[] = [service()]) {
  let services = initial;
  let clock = 1_000_000;
  const probed: string[] = [];
  let urlFor: (xa: string, addresses: readonly string[]) => string | undefined = (_xa, addresses) => `http://${addresses[0]}:8081`;
  let closed = 0;
  const source: MeshcopSource = { services: () => services, close: () => void closed++ };
  const browser = createBorderRouterBrowser({
    source,
    now: () => clock,
    log: () => undefined,
    probe: async router => {
      probed.push(router.addresses.join(','));
      return urlFor('', router.addresses);
    },
  });
  const settle = () => new Promise(resolve => setTimeout(resolve, 0));
  return {
    browser,
    probed,
    settle,
    set: (next: MeshcopService[]) => (services = next),
    advance: (ms: number) => (clock += ms),
    answer: (fn: typeof urlFor) => (urlFor = fn),
    closed: () => closed,
  };
}

describe('the border router list', () => {
  it('lists what the source sees, bounded, and nothing else', () => {
    const many = Array.from({ length: MAX_BORDER_ROUTERS + 5 }, (_, i) => service({ xa: (i + 1).toString(16).padStart(16, '0') }));
    const h = harness(many);
    expect(h.browser.snapshot()).toHaveLength(MAX_BORDER_ROUTERS);
  });

  it('keeps the configured mesh in the list when a flood of other routers would fill it', () => {
    const flood = Array.from({ length: MAX_BORDER_ROUTERS + 5 }, (_, i) => service({ xa: (i + 1).toString(16).padStart(16, '0'), xp: '0000000000000bad' }));
    const real = service({ xa: 'ffffffffffffff01', xp: '1111111122222222' });
    const list = harness([...flood, real]).browser.snapshot('1111111122222222');
    expect(list).toHaveLength(MAX_BORDER_ROUTERS);
    expect(list.map(r => r.extendedAddress)).toContain('ffffffffffffff01');
  });

  it('is empty, not absent, when nothing is advertised', () => {
    expect(harness([]).browser.snapshot()).toEqual([]);
  });

  it('skips a record without xa or xp', () => {
    expect(harness([service({ omit: ['xp'] })]).browser.snapshot()).toEqual([]);
  });
});

describe('the REST probe, once per router', () => {
  it('shows the router at once and its verified URL from the next heartbeat on', async () => {
    const h = harness();
    expect(h.browser.snapshot()[0]).not.toHaveProperty('restUrl');
    await h.settle();
    expect(h.browser.snapshot()[0]?.restUrl).toBe('http://192.0.2.20:8081');
  });

  it('does not ask again while the router and its addresses are unchanged', async () => {
    const h = harness();
    h.browser.snapshot();
    await h.settle();
    h.advance(PROBE_REFRESH_MS - 1);
    h.browser.snapshot();
    await h.settle();
    expect(h.probed).toHaveLength(1);
  });

  it('asks again after the refresh interval', async () => {
    const h = harness();
    h.browser.snapshot();
    await h.settle();
    h.advance(PROBE_REFRESH_MS);
    h.browser.snapshot();
    await h.settle();
    expect(h.probed).toHaveLength(2);
  });

  it('asks again when the addresses change, and forgets the URL the old address earned', async () => {
    const h = harness();
    h.browser.snapshot();
    await h.settle();
    h.answer(() => undefined);
    h.set([service({ addresses: ['192.0.2.99'] })]);
    expect(h.browser.snapshot()[0]).not.toHaveProperty('restUrl');
    await h.settle();
    expect(h.probed).toEqual(['192.0.2.20', '192.0.2.99']);
    expect(h.browser.snapshot()[0]).not.toHaveProperty('restUrl');
  });

  it('remembers a failure for the interval too, so a hub with no REST is not asked every heartbeat', async () => {
    const h = harness();
    h.answer(() => undefined);
    for (let i = 0; i < 5; i++) {
      h.browser.snapshot();
      await h.settle();
    }
    expect(h.probed).toHaveLength(1);
  });

  it('probes every router that is due, one after another', async () => {
    const h = harness([service({ xa: '0000000000000001' }), service({ xa: '0000000000000002', addresses: ['192.0.2.21'] })]);
    h.browser.snapshot();
    h.browser.snapshot();
    await h.settle();
    expect(h.probed.sort()).toEqual(['192.0.2.20', '192.0.2.21']);
  });

  it('never overlaps probes however often it is asked', async () => {
    let started = 0;
    const source: MeshcopSource = { services: () => [service()], close: () => undefined };
    const browser = createBorderRouterBrowser({
      source,
      log: () => undefined,
      probe: () => {
        started++;
        return new Promise<string | undefined>(() => undefined);
      },
    });
    browser.snapshot();
    browser.snapshot();
    browser.snapshot();
    expect(started).toBe(1);
  });

  it('does not ask again when only the order of the addresses changed', async () => {
    const h = harness([service({ addresses: ['192.0.2.20', '192.0.2.21'] })]);
    h.browser.snapshot();
    await h.settle();
    h.set([service({ addresses: ['192.0.2.21', '192.0.2.20'] })]);
    h.browser.snapshot();
    await h.settle();
    expect(h.probed).toHaveLength(1);
    expect(h.browser.snapshot()[0]?.restUrl).toBeDefined();
  });

  it('forgets a router that left, so the cache stays as small as the list', async () => {
    const h = harness();
    h.browser.snapshot();
    await h.settle();
    h.set([]);
    h.browser.snapshot();
    h.set([service()]);
    h.browser.snapshot();
    await h.settle();
    expect(h.probed).toHaveLength(2);
  });

  it('stops probing once closed, and closes its source', async () => {
    const h = harness();
    h.browser.close();
    h.browser.snapshot();
    await h.settle();
    expect(h.probed).toHaveLength(0);
    expect(h.closed()).toBe(1);
  });

  it('closes its source once, however often it is stopped', () => {
    const h = harness();
    h.browser.close();
    h.browser.close();
    expect(h.closed()).toBe(1);
  });
});
