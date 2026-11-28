import { chmodSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import type { NetworkInterfaceInfo } from 'node:os';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterEach, describe, expect, it, vi } from 'vitest';

import type { HostInterfaces } from '../src/matter/mdnsInterface.js';
import type { SharingOffer } from '../src/matter/sharingCodeSource.js';
import {
  listSharingOffers,
  readSharedDataset,
  runEpskc,
  stopEpskcHelpers,
  sharingScopeOf,
  type SharedDatasetDeps,
} from '../src/thread/sharedDatasetRead.js';

const CODE = '123456789';
type Run = SharedDatasetDeps['run'];
const DATASET = '0e080000000000010000000300000f35060004001fffe0';

const entry = (address: string, family: 'IPv4' | 'IPv6', cidr: string, internal = false): NetworkInterfaceInfo =>
  ({ address, family, cidr, internal, netmask: '', mac: '', scopeid: 0 }) as NetworkInterfaceInfo;

const host: HostInterfaces = {
  lo: [entry('127.0.0.1', 'IPv4', '127.0.0.1/8', true)],
  eth0: [
    entry('192.0.2.2', 'IPv4', '192.0.2.2/24'),
    entry('fd00::2', 'IPv6', 'fd00::2/64'),
    entry('fe80::2', 'IPv6', 'fe80::2/64'),
  ],
  docker0: [entry('172.17.0.1', 'IPv4', '172.17.0.1/16')],
};

const offer = (instance: string, addresses: string[], port = 49152): SharingOffer => ({ instance, port, addresses });

function setup(offers: SharingOffer[], run?: Run, interfaceName: string | null = 'eth0') {
  const runner = vi.fn<Run>(run ?? (async () => ({ kind: 'exited', exit: 0, stdout: `${DATASET}\n` })));
  const log = vi.fn();
  const discover = vi.fn(async () => offers);
  const deps: SharedDatasetDeps = {
    discover,
    scope: () => sharingScopeOf(host, interfaceName ?? undefined),
    run: runner,
    log,
  };
  return { deps, runner, log, discover };
}

const exited = (exit: number | null, stdout = ''): Run => async () => ({ kind: 'exited', exit, stdout });

describe('which hub addresses may be contacted', () => {
  it('refuses a hub whose only addresses lie outside the adapter\'s mDNS subnet, without contacting it', async () => {
    const { deps, runner } = setup([offer('Far Hub', ['10.9.9.9', '2001:db8::5', '172.17.0.5'])]);
    const result = await readSharedDataset(deps, { code: CODE });
    expect(result).toMatchObject({ success: false, errorCode: 'sharing-code-not-offered' });
    expect(runner).not.toHaveBeenCalled();
  });

  it('contacts the on-link address of a hub that also lists off-subnet ones', async () => {
    const { deps, runner } = setup([offer('Hub', ['10.9.9.9', '192.0.2.40'], 5684)]);
    await readSharedDataset(deps, { code: CODE });
    expect(runner).toHaveBeenCalledWith({ host: '192.0.2.40', port: 5684 }, CODE);
  });

  it('prefers IPv4, then a routable IPv6 on the subnet, and a link-local one only with a zone', async () => {
    const both = setup([offer('Hub', ['fe80::9', 'fd00::40', '192.0.2.40'])]);
    await readSharedDataset(both.deps, { code: CODE });
    expect(both.runner.mock.calls[0]![0].host).toBe('192.0.2.40');

    const v6 = setup([offer('Hub', ['fe80::9', 'fd00::40'])]);
    await readSharedDataset(v6.deps, { code: CODE });
    expect(v6.runner.mock.calls[0]![0].host).toBe('fd00::40');

    const linkLocal = setup([offer('Hub', ['fe80::9'])]);
    await readSharedDataset(linkLocal.deps, { code: CODE });
    expect(linkLocal.runner.mock.calls[0]![0].host).toBe('fe80::9%eth0');
  });

  it('refuses a link-local address when the adapter does not know which interface it arrived on', async () => {
    const { deps, runner } = setup([offer('Hub', ['fe80::9'])], undefined, null);
    expect(await readSharedDataset(deps, { code: CODE })).toMatchObject({ errorCode: 'sharing-code-not-offered' });
    expect(runner).not.toHaveBeenCalled();
  });

  it.each(['192.0.2.2', 'fd00::2', '127.0.0.1', '0.0.0.0', '::1', '::', '224.0.0.251', 'ff02::fb', '169.254.3.3', 'not-an-address'])(
    'never contacts %s',
    async address => {
      const { deps, runner } = setup([offer('Hub', [address])]);
      expect(await readSharedDataset(deps, { code: CODE })).toMatchObject({ errorCode: 'sharing-code-not-offered' });
      expect(runner).not.toHaveBeenCalled();
    },
  );

  it('ignores an address of another interface when mDNS is pinned to one', async () => {
    const { deps, runner } = setup([offer('Hub', ['172.17.0.9'])]);
    await readSharedDataset(deps, { code: CODE });
    expect(runner).not.toHaveBeenCalled();
  });

  it('accepts any external interface\'s subnet when mDNS is not pinned', async () => {
    const { deps, runner } = setup([offer('Hub', ['172.17.0.9'])], undefined, null);
    await readSharedDataset(deps, { code: CODE });
    expect(runner).toHaveBeenCalledOnce();
  });

  it('does not count a hub outside the subnet as a second hub that needs naming', async () => {
    const { deps, runner } = setup([offer('Near', ['192.0.2.40']), offer('Far', ['10.9.9.9'])]);
    expect(await readSharedDataset(deps, { code: CODE })).toMatchObject({ success: true });
    expect(runner).toHaveBeenCalledOnce();
  });
});

describe('which hub is read', () => {
  it('answers not-offered without contacting anything when no hub offers a code', async () => {
    const { deps, runner } = setup([]);
    expect(await readSharedDataset(deps, { code: CODE })).toMatchObject({ success: false, errorCode: 'sharing-code-not-offered', offers: [] });
    expect(runner).not.toHaveBeenCalled();
  });

  it('refuses rather than guesses when several hubs offer a code and none is named, listing them', async () => {
    const { deps, runner } = setup([offer('Kitchen', ['192.0.2.40']), offer('Hall', ['192.0.2.41'])]);
    const result = await readSharedDataset(deps, { code: CODE });
    expect(result).toMatchObject({ success: false, errorCode: 'sharing-code-not-offered' });
    expect(result.offers.slice().sort()).toEqual(['Hall', 'Kitchen']);
    expect(runner).not.toHaveBeenCalled();
  });

  it('reads the named hub, matching its name regardless of case', async () => {
    const { deps, runner } = setup([offer('Kitchen', ['192.0.2.40'], 1001), offer('Hall', ['192.0.2.41'], 1002)]);
    await readSharedDataset(deps, { code: CODE, instance: 'hall' });
    expect(runner).toHaveBeenCalledWith({ host: '192.0.2.41', port: 1002 }, CODE);
  });

  it('refuses an instance no hub offers, and takes no address from the caller', async () => {
    const { deps, runner } = setup([offer('Kitchen', ['192.0.2.40'])]);
    expect(await readSharedDataset(deps, { code: CODE, instance: '192.0.2.99' })).toMatchObject({ errorCode: 'sharing-code-not-offered' });
    expect(runner).not.toHaveBeenCalled();
  });

  it('reads the only hub when no instance is named', async () => {
    const { deps, runner } = setup([offer('Kitchen', ['192.0.2.40'])]);
    expect(await readSharedDataset(deps, { code: CODE })).toMatchObject({ success: true, offers: ['Kitchen'] });
    expect(runner).toHaveBeenCalledOnce();
  });
});

describe('the code', () => {
  it.each(['12345678', '1234567890', 'abcdefghi', '', '1234 5678 x'])('is refused as malformed, with no network use, when it is %j', async code => {
    const { deps, runner, discover } = setup([offer('Hub', ['192.0.2.40'])]);
    expect(await readSharedDataset(deps, { code })).toMatchObject({ success: false, errorCode: 'sharing-code-malformed' });
    expect(runner).not.toHaveBeenCalled();
    expect(discover).not.toHaveBeenCalled();
  });

  it('is handed to the helper without spaces or dashes', async () => {
    const { deps, runner } = setup([offer('Hub', ['192.0.2.40'])]);
    await readSharedDataset(deps, { code: '123 456-789' });
    expect(runner.mock.calls[0]![1]).toBe(CODE);
  });
});

describe('what the helper\'s outcome means', () => {
  it.each([
    [2, 'sharing-code-malformed'],
    [3, 'sharing-code-rejected'],
    [4, 'sharing-code-not-offered'],
    [5, 'sharing-code-consumed'],
    [6, 'sharing-code-consumed'],
    [7, 'sharing-code-timeout'],
    [8, 'sharing-code-no-answer'],
    [1, 'sharing-code-timeout'],
    [137, 'sharing-code-timeout'],
    [null, 'sharing-code-timeout'],
  ] as const)('exit %s is %s', async (exit, errorCode) => {
    const { deps } = setup([offer('Hub', ['192.0.2.40'])], exited(exit));
    expect(await readSharedDataset(deps, { code: CODE })).toMatchObject({ success: false, errorCode });
  });

  it('returns the dataset hex on exit 0', async () => {
    const { deps } = setup([offer('Hub', ['192.0.2.40'])]);
    expect(await readSharedDataset(deps, { code: CODE })).toEqual({ success: true, dataset: DATASET, offers: ['Hub'] });
  });

  it.each(['', 'not hex', '0e08x', 'abc', `${DATASET}\n${DATASET}`])('treats exit 0 with the output %j as an unexpected answer', async stdout => {
    const { deps } = setup([offer('Hub', ['192.0.2.40'])], exited(0, stdout));
    expect(await readSharedDataset(deps, { code: CODE })).toMatchObject({ success: false, errorCode: 'sharing-code-timeout' });
  });

  it('treats a helper that could not be started as nothing offered, since no session began', async () => {
    const { deps } = setup([offer('Hub', ['192.0.2.40'])], async () => ({ kind: 'not-started' }));
    expect(await readSharedDataset(deps, { code: CODE })).toMatchObject({ errorCode: 'sharing-code-not-offered' });
  });

  it.each([2, 3, 4, 5, 6, 7, 8, null])('never retries: exit %s runs the helper exactly once', async exit => {
    const { deps, runner, discover } = setup([offer('Hub', ['192.0.2.40'])], exited(exit));
    await readSharedDataset(deps, { code: CODE });
    expect(runner).toHaveBeenCalledTimes(1);
    expect(discover).toHaveBeenCalledTimes(1);
  });
});

describe('keeping the code and the dataset out of every output', () => {
  const leaks = (value: unknown, secrets: string[]) => {
    const text = JSON.stringify(value);
    return secrets.filter(secret => text.includes(secret));
  };

  it.each([0, 2, 3, 4, 5, 6, 7, 8, null])('leaves neither in the result or the log for exit %s', async exit => {
    const { deps, log } = setup([offer('Hub', ['192.0.2.40'])], exited(exit, exit === 0 ? DATASET : `garbage ${CODE}`));
    const result = await readSharedDataset(deps, { code: CODE });
    expect(leaks(log.mock.calls, [CODE, DATASET])).toEqual([]);
    expect(leaks({ ...result, dataset: undefined }, [CODE, DATASET])).toEqual([]);
  });

  it('survives a runner that throws with the code in its message, and says nothing of it', async () => {
    const { deps, log } = setup([offer('Hub', ['192.0.2.40'])], async () => { throw new Error(`boom ${CODE}`); });
    const result = await readSharedDataset(deps, { code: CODE });
    expect(result).toMatchObject({ success: false, errorCode: 'sharing-code-timeout' });
    expect(leaks([result, log.mock.calls], [CODE])).toEqual([]);
  });

  it('survives a discovery that throws with the code in its message', async () => {
    const { deps, log, runner } = setup([]);
    (deps as { discover: SharedDatasetDeps['discover'] }).discover = async () => { throw new Error(`boom ${CODE}`); };
    const result = await readSharedDataset(deps, { code: CODE });
    expect(result).toMatchObject({ errorCode: 'sharing-code-not-offered' });
    expect(runner).not.toHaveBeenCalled();
    expect(leaks([result, log.mock.calls], [CODE])).toEqual([]);
  });
});

describe('running the helper', () => {
  const dirs: string[] = [];
  afterEach(() => { for (const dir of dirs.splice(0)) rmSync(dir, { recursive: true, force: true }); });

  function fakeHelper(body: string) {
    const dir = mkdtempSync(join(tmpdir(), 'epskc-'));
    dirs.push(dir);
    const executable = join(dir, 'helper');
    writeFileSync(executable, `#!/bin/sh\nprintf '%s\\n' "$@" > "${dir}/argv"\n/usr/bin/env > "${dir}/env"\n${body}\n`);
    chmodSync(executable, 0o755);
    return { executable, read: (name: string) => readFileSync(join(dir, name), 'utf8') };
  }

  it('sends the code on stdin only, never in an argument or the environment', async () => {
    const helper = fakeHelper(`/bin/cat > "${'$'}0.stdin"\necho ${DATASET}`);
    const run = await runEpskc({ host: '192.0.2.40', port: 5684 }, CODE, { executable: helper.executable });
    expect(run).toEqual({ kind: 'exited', exit: 0, stdout: `${DATASET}\n` });
    expect(helper.read('helper.stdin')).toBe(`${CODE}\n`);
    expect(helper.read('argv').trim().split('\n')).toEqual(['192.0.2.40', '5684']);
    expect(helper.read('env')).not.toContain(CODE);
  });

  it('reports the helper\'s exit code and never its stderr', async () => {
    const helper = fakeHelper(`/bin/cat >/dev/null\necho "oops ${CODE}" >&2\nexit 3`);
    expect(await runEpskc({ host: '192.0.2.40', port: 1 }, CODE, { executable: helper.executable }))
      .toEqual({ kind: 'exited', exit: 3, stdout: '' });
  });

  it('reports a helper that is not there as not started', async () => {
    expect(await runEpskc({ host: '192.0.2.40', port: 1 }, CODE, { executable: '/nonexistent/reeve-epskc' }))
      .toEqual({ kind: 'not-started' });
  });

  it('kills a helper that outlives its deadline, reporting no exit code', async () => {
    const helper = fakeHelper('exec /bin/sleep 30');
    expect(await runEpskc({ host: '192.0.2.40', port: 1 }, CODE, { executable: helper.executable, timeoutMs: 200 }))
      .toEqual({ kind: 'exited', exit: null, stdout: '' });
  });

  it('kills a helper that floods stdout, without keeping what it wrote', async () => {
    const helper = fakeHelper('/bin/cat >/dev/null\nexec /usr/bin/yes aaaaaaaaaaaaaaaa');
    const run = await runEpskc({ host: '192.0.2.40', port: 1 }, CODE, { executable: helper.executable });
    expect(run).toEqual({ kind: 'exited', exit: null, stdout: '' });
  });

  it('kills a helper when the request is aborted, as a lost session does', async () => {
    const helper = fakeHelper('exec /bin/sleep 30');
    const abort = new AbortController();
    const run = runEpskc({ host: '192.0.2.40', port: 1 }, CODE, { executable: helper.executable, signal: abort.signal });
    setTimeout(() => abort.abort(), 100);
    expect(await run).toEqual({ kind: 'exited', exit: null, stdout: '' });
  });

  it('does not start a helper for a request that was already aborted', async () => {
    const helper = fakeHelper('exec /bin/sleep 30');
    const abort = new AbortController();
    abort.abort();
    expect(await runEpskc({ host: '192.0.2.40', port: 1 }, CODE, { executable: helper.executable, signal: abort.signal }))
      .toEqual({ kind: 'exited', exit: null, stdout: '' });
  });

  it('kills every helper in flight when the adapter stops', async () => {
    const helper = fakeHelper('exec /bin/sleep 30');
    const runs = [1, 2].map(port => runEpskc({ host: '192.0.2.40', port }, CODE, { executable: helper.executable }));
    setTimeout(() => stopEpskcHelpers(), 100);
    expect(await Promise.all(runs)).toEqual([
      { kind: 'exited', exit: null, stdout: '' },
      { kind: 'exited', exit: null, stdout: '' },
    ]);
  });

  it('survives a helper that exits without reading stdin', async () => {
    const helper = fakeHelper('exit 4');
    expect(await runEpskc({ host: '192.0.2.40', port: 1 }, CODE, { executable: helper.executable }))
      .toMatchObject({ kind: 'exited', exit: 4 });
  });
});

describe('listing the hubs that offer a code', () => {
  it('lists only hubs on the adapter\'s subnet, by instance name with their mesh, and runs no helper', async () => {
    const { deps, runner, discover } = setup([
      { ...offer('Hall Hub', ['192.0.2.40']), networkName: 'Nest', extendedPanId: '0102030405060708' },
      offer('Far Hub', ['10.9.9.9']),
      offer('Bare Hub', ['192.0.2.41']),
    ]);
    expect(await listSharingOffers(deps)).toEqual([
      { instanceName: 'Bare Hub' },
      { instanceName: 'Hall Hub', networkName: 'Nest', extendedPanId: '0102030405060708' },
    ]);
    expect(discover).toHaveBeenCalledOnce();
    expect(runner).not.toHaveBeenCalled();
  });

  it('answers an empty list, never a throw, when discovery fails', async () => {
    const { deps, log } = setup([]);
    deps.discover = async () => { throw new Error('socket closed'); };
    expect(await listSharingOffers(deps)).toEqual([]);
    expect(log).toHaveBeenCalledWith('warn', expect.any(String));
  });
});
