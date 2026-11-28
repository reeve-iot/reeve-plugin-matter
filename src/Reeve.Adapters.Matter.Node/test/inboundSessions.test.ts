import { NetworkServer } from '@matter/main';
import { WebRtcTransportProviderClient } from '@matter/node/behaviors/web-rtc-transport-provider';
import { describe, expect, it } from 'vitest';

import { controllerNetworkConfig } from '../src/matter/controllerNode.js';
import {
  fabricExposesWebRtcProvider,
  inboundSessionVerdict,
  installInboundPostureReconciler,
  recallInboundSessions,
  rememberInboundSessions,
  watchForWebRtcProvider,
} from '../src/matter/inboundSessions.js';

describe('the controller accepts inbound sessions only when something in the fabric needs them', () => {
  it('asks for both directions when something does', () => {
    const resolved = NetworkServer.resolveTcpConfig(controllerNetworkConfig(5550, true).tcp);

    expect(resolved).toMatchObject({ incoming: true, outgoing: true });
  });
});

const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;
const CAMERA_AV_STREAM_MANAGEMENT = 0x0551;

const nodeWith = (...serverLists: number[][]) => ({
  endpoints: serverLists.map(serverList => ({ state: { descriptor: { serverList } } })),
});

describe('what counts as needing them', () => {
  it('counts a node that offers the WebRTC provider', () => {
    expect(fabricExposesWebRtcProvider([nodeWith([CAMERA_AV_STREAM_MANAGEMENT, WEB_RTC_TRANSPORT_PROVIDER])]))
      .toBe(true);
  });

  it('does not count a camera that offers no WebRTC at all', () => {
    expect(fabricExposesWebRtcProvider([nodeWith([CAMERA_AV_STREAM_MANAGEMENT])])).toBe(false);
  });

  it('looks past the first endpoint', () => {
    expect(fabricExposesWebRtcProvider([nodeWith([], [WEB_RTC_TRANSPORT_PROVIDER])])).toBe(true);
  });

  it('reports nothing for a node whose model has not loaded', () => {
    expect(fabricExposesWebRtcProvider([{}])).toBe(false);
  });

  it('reports nothing for an endpoint whose cluster list is not a list', () => {
    const malformed = [{ endpoints: [{ state: { descriptor: { serverList: 'not-a-list' } } }] }];
    expect(fabricExposesWebRtcProvider(malformed as never)).toBe(false);
  });

  it('looks past the first node in the fabric', () => {
    expect(fabricExposesWebRtcProvider([
      nodeWith([CAMERA_AV_STREAM_MANAGEMENT]),
      nodeWith([WEB_RTC_TRANSPORT_PROVIDER]),
    ])).toBe(true);
  });

  it('sees a camera that sits behind a bridge rather than directly on the node', () => {
    const bridge = { parts: [{ state: { descriptor: { serverList: [] } } }] };
    expect(fabricExposesWebRtcProvider([{ ...bridge, ...nodeWith([], [WEB_RTC_TRANSPORT_PROVIDER]) }])).toBe(true);
  });
});

describe('the verdict a running controller reaches about its own posture', () => {
  it('is settled when the posture already matches the fabric', () => {
    expect(inboundSessionVerdict({ accepting: true, fabricNeedsThem: true })).toBe('settled');
    expect(inboundSessionVerdict({ accepting: false, fabricNeedsThem: false })).toBe('settled');
  });

  it('is a restart when a camera arrived after the controller came up', () => {
    expect(inboundSessionVerdict({ accepting: false, fabricNeedsThem: true })).toBe('restart');
  });

  it('is a restart when the last camera left, so the listener closes again', () => {
    expect(inboundSessionVerdict({ accepting: true, fabricNeedsThem: false })).toBe('restart');
  });
});

describe('the mark that survives the restart', () => {
  const openStorage = async () => {
    const { StorageManager, MemoryStorageDriver } = await import('@matter/general');
    const storage = new StorageManager(new MemoryStorageDriver());
    await storage.initialize();
    return storage;
  };

  const committed = () => Promise.resolve();

  it('reads back what was written', async () => {
    const storage = await openStorage();

    expect(await rememberInboundSessions(storage, true, committed, () => {})).toBe(true);
    expect(await recallInboundSessions(storage, () => {})).toBe(true);
  });

  it('reads false when nothing was ever written', async () => {
    expect(await recallInboundSessions(await openStorage(), () => {})).toBe(false);
  });

  it('fails closed when the mark cannot be read at all', async () => {
    const unreadable = {
      createContext: () => {
        throw new Error('storage is gone');
      },
    } as unknown as Parameters<typeof recallInboundSessions>[0];

    expect(await recallInboundSessions(unreadable, () => {})).toBe(false);
  });

  it('forgets again, so the listener closes when the last camera leaves', async () => {
    const storage = await openStorage();
    await rememberInboundSessions(storage, true, committed, () => {});

    await rememberInboundSessions(storage, false, committed, () => {});

    expect(await recallInboundSessions(storage, () => {})).toBe(false);
  });

  it('waits for the commit before calling the write durable', async () => {
    const storage = await openStorage();
    let commits = 0;

    await rememberInboundSessions(storage, true, async () => {
      commits += 1;
    }, () => {});

    expect(commits).toBe(1);
  });

  it('reports a write whose commit could not land', async () => {
    const storage = await openStorage();

    const durable = await rememberInboundSessions(
      storage,
      true,
      () => Promise.reject(new Error('the plugin is gone')),
      () => {},
    );

    expect(durable).toBe(false);
  });

  it('reports a write the store refused outright', async () => {
    const storage = await openStorage();
    const unwritable = {
      ...storage,
      createContext: () => ({ set: () => Promise.reject(new Error('storage is gone')) }),
    } as unknown as Parameters<typeof rememberInboundSessions>[0];

    expect(await rememberInboundSessions(unwritable, true, committed, () => {})).toBe(false);
  });
});

const CLIENT = WebRtcTransportProviderClient;
const noop = () => undefined;

const fakePeers = () => {
  const nodes: unknown[] = [];
  const listeners: ((endpoint: unknown) => void)[] = [];
  return {
    nodes,
    [Symbol.iterator]: () => nodes[Symbol.iterator](),
    clusterInstalled: () => ({
      on: (l: (endpoint: unknown) => void) => void listeners.push(l),
      off: (l: (endpoint: unknown) => void) => {
        const at = listeners.indexOf(l);
        if (at >= 0) listeners.splice(at, 1);
      },
    }),
    hydrate: (node: unknown) => {
      nodes.push(node);
      for (const l of [...listeners]) l(node);
    },
    reemit: () => {
      for (const l of [...listeners]) l(nodes[nodes.length - 1]);
    },
  };
};

describe('a peer that gains the provider after start-up still opens the listener', () => {
  it('reports the camera that arrives after the scan', () => {
    const peers = fakePeers();
    let found = 0;

    watchForWebRtcProvider(peers as never, CLIENT, noop, () => { found += 1; });
    expect(found).toBe(0);
    peers.hydrate(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));

    expect(found).toBe(1);
  });

  it('reports every emission, leaving the de-duplication to the caller', () => {
    const peers = fakePeers();
    let found = 0;

    watchForWebRtcProvider(peers as never, CLIENT, noop, () => { found += 1; });
    peers.hydrate(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));
    peers.reemit();
    peers.reemit();

    expect(found).toBe(3);
  });

  it('leaves the already-loaded fabric to the caller, which has already scanned it', () => {
    const peers = fakePeers();
    peers.nodes.push(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));
    let found = 0;

    watchForWebRtcProvider(peers as never, CLIENT, noop, () => { found += 1; });

    expect(found).toBe(0);
  });

  it('stays quiet for a fabric that gains something which is not a camera', () => {
    const peers = fakePeers();
    let found = 0;

    watchForWebRtcProvider(peers as never, CLIENT, noop, () => { found += 1; });
    peers.hydrate(nodeWith([CAMERA_AV_STREAM_MANAGEMENT]));

    expect(found).toBe(0);
  });

  it('sees the camera standing behind a peer whose model cannot be read', () => {
    const peers = fakePeers();
    let found = 0;
    const warnings: string[] = [];
    const unreadable = {
      endpoints: [{ get state(): never { throw new Error('Datasource not yet initialized'); } }],
    };

    watchForWebRtcProvider(peers as never, CLIENT, (_l, m) => void warnings.push(m), () => { found += 1; });
    peers.hydrate(unreadable);
    expect(found).toBe(0);
    peers.hydrate(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));

    expect(found).toBe(1);
    expect(warnings).not.toHaveLength(0);
  });

  it('stops reporting once disposed', () => {
    const peers = fakePeers();
    let found = 0;

    const dispose = watchForWebRtcProvider(peers as never, CLIENT, noop, () => { found += 1; });
    dispose();
    peers.hydrate(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));

    expect(found).toBe(0);
  });
});

const flush = () => new Promise<void>(resolve => setImmediate(resolve));

describe('bringing the recorded posture back into agreement with the fabric', () => {
  const install = (over: {
    accepting: boolean;
    peers: ReturnType<typeof fakePeers>;
    remember?: (accepting: boolean) => Promise<boolean>;
  }) => {
    const changes: boolean[] = [];
    const written: boolean[] = [];
    const remember = over.remember ?? (async () => true);
    return {
      changes,
      written,
      installed: installInboundPostureReconciler({
        peers: over.peers as never,
        client: CLIENT,
        accepting: over.accepting,
        remember: async accepting => {
          written.push(accepting);
          return remember(accepting);
        },
        onChanged: accepting => void changes.push(accepting),
        log: noop,
      }),
    };
  };

  it('opens the listener for a camera the fabric already held when the controller came up', async () => {
    const peers = fakePeers();
    peers.nodes.push(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));
    const run = install({ accepting: false, peers });

    await run.installed;

    expect(run.written).toEqual([true]);
    expect(run.changes).toEqual([true]);
  });

  it('leaves an open listener alone at start-up, however empty the fabric reads', async () => {
    const peers = fakePeers();
    const run = install({ accepting: true, peers });

    await run.installed;

    expect(run.written).toEqual([]);
    expect(run.changes).toEqual([]);
  });

  it('opens the listener for a camera that arrives after the start-up scan', async () => {
    const peers = fakePeers();
    const run = install({ accepting: false, peers });
    await run.installed;
    expect(run.changes).toEqual([]);

    peers.hydrate(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));
    await flush();

    expect(run.changes).toEqual([true]);
  });

  it('closes the listener once the fabric it was opened for no longer holds a camera', async () => {
    const peers = fakePeers();
    const run = install({ accepting: true, peers });
    const reconciler = await run.installed;

    await reconciler.fabricChanged();

    expect(run.written).toEqual([false]);
    expect(run.changes).toEqual([false]);
  });

  it('changes the posture once, however many arrivals report the same camera', async () => {
    const peers = fakePeers();
    const run = install({ accepting: false, peers });
    await run.installed;

    peers.hydrate(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));
    peers.reemit();
    peers.reemit();
    await flush();

    expect(run.changes).toEqual([true]);
  });

  it('reaches the same verdict again after a write that did not land', async () => {
    const peers = fakePeers();
    let attempt = 0;
    const run = install({
      accepting: false,
      peers,
      remember: async () => (attempt += 1) > 1,
    });
    await run.installed;

    peers.hydrate(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));
    await flush();
    expect(run.changes).toEqual([]);
    peers.reemit();
    await flush();

    expect(run.written).toEqual([true, true]);
    expect(run.changes).toEqual([true]);
  });

  it('stops reconciling once disposed', async () => {
    const peers = fakePeers();
    const run = install({ accepting: false, peers });
    const reconciler = await run.installed;

    reconciler.dispose();
    peers.hydrate(nodeWith([WEB_RTC_TRANSPORT_PROVIDER]));
    await flush();

    expect(run.changes).toEqual([]);
  });
});
