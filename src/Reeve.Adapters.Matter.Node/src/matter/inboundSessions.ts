import type { StorageManager } from '@matter/general';
import type { ClusterBehavior } from '@matter/node';

import type { LogSink } from './environment.js';

const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;

interface ModelledNode {
  readonly endpoints?: Iterable<{ readonly state?: Record<string, unknown> }>;
}

export function fabricExposesWebRtcProvider(nodes: Iterable<ModelledNode>, log?: LogSink): boolean {
  for (const node of nodes) {
    try {
      if (node.endpoints === undefined) continue;
      for (const part of node.endpoints) {
        const descriptor = part.state?.['descriptor'] as { serverList?: readonly number[] } | undefined;
        const serverList = descriptor?.serverList;
        if (!Array.isArray(serverList)) continue;
        if (serverList.some(entry => Number(entry) === WEB_RTC_TRANSPORT_PROVIDER)) return true;
      }
    } catch (error) {
      log?.('warn', 'could not read a peer while looking for a camera', { error: String(error) });
    }
  }
  return false;
}

interface ClusterArrivals {
  on(listener: (endpoint: unknown) => void): void;
  off(listener: (endpoint: unknown) => void): void;
}
interface WatchablePeers extends Iterable<ModelledNode> {
  clusterInstalled(client: ClusterBehavior.Type): ClusterArrivals;
}

export function watchForWebRtcProvider(
  peers: WatchablePeers,
  client: ClusterBehavior.Type,
  log: LogSink,
  onFound: () => void,
): () => void {
  const arrivals = peers.clusterInstalled(client);
  const listener = (): void => {
    if (!fabricExposesWebRtcProvider(peers, log)) return;
    onFound();
  };
  arrivals.on(listener);
  return () => arrivals.off(listener);
}

export type InboundSessionVerdict = 'settled' | 'restart';

export function inboundSessionVerdict(state: {
  readonly accepting: boolean;
  readonly fabricNeedsThem: boolean;
}): InboundSessionVerdict {
  return state.accepting === state.fabricNeedsThem ? 'settled' : 'restart';
}

const CONTEXT = 'reeve-inbound-sessions';
const KEY = 'accepting';

export async function recallInboundSessions(storage: StorageManager, log: LogSink): Promise<boolean> {
  try {
    return (await storage.createContext(CONTEXT).get<boolean>(KEY, false)) === true;
  } catch (error) {
    log('warn', 'could not read whether this fabric needs inbound sessions; assuming it does not', {
      error: String(error),
    });
    return false;
  }
}

export async function rememberInboundSessions(
  storage: StorageManager,
  accepting: boolean,
  commit: () => Promise<void>,
  log: LogSink,
): Promise<boolean> {
  try {
    await storage.createContext(CONTEXT).set(KEY, accepting);
    await commit();
    return true;
  } catch (error) {
    log('error', 'could not record whether this fabric needs inbound sessions', { error: String(error) });
    return false;
  }
}

export interface InboundPostureReconciler {
  fabricChanged(): Promise<void>;
  dispose(): void;
}

export async function installInboundPostureReconciler(deps: {
  readonly peers: WatchablePeers;
  readonly client: ClusterBehavior.Type;
  readonly accepting: boolean;
  readonly remember: (accepting: boolean) => Promise<boolean>;
  readonly onChanged: (accepting: boolean) => void;
  readonly log: LogSink;
}): Promise<InboundPostureReconciler> {
  let changeStarted = false;

  const reconcile = async (allowDowngrade: boolean): Promise<void> => {
    if (changeStarted) return;
    const fabricNeedsThem = fabricExposesWebRtcProvider(deps.peers, deps.log);
    if (inboundSessionVerdict({ accepting: deps.accepting, fabricNeedsThem }) === 'settled') return;
    if (!fabricNeedsThem && !allowDowngrade) return;
    changeStarted = true;
    if (!(await deps.remember(fabricNeedsThem))) {
      changeStarted = false;
      return;
    }
    deps.onChanged(fabricNeedsThem);
  };

  await reconcile(false);
  const dispose = watchForWebRtcProvider(deps.peers, deps.client, deps.log, () => void reconcile(false));

  return { fabricChanged: () => reconcile(true), dispose };
}
