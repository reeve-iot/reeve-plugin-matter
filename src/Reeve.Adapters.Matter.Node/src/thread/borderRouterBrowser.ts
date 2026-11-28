import { boundBorderRouters, parseMeshcopService, type BorderRouterPayload, type MeshcopService } from './meshcop.js';
import { probeRestUrl, type ProbeScope } from './borderRouterProbe.js';

export const PROBE_REFRESH_MS = 10 * 60_000;

export interface MeshcopSource {
  services(): readonly MeshcopService[];
  close(): void;
}

export interface BorderRouterBrowser {
  snapshot(configuredExtendedPanId?: string): BorderRouterPayload[];
  close(): void;
}

export interface BorderRouterBrowserDeps {
  readonly source: MeshcopSource;
  readonly log: (level: 'info' | 'warn', message: string, fields?: Record<string, unknown>) => void;
  readonly now?: () => number;
  readonly probeScope?: () => ProbeScope;
  readonly probe?: (router: BorderRouterPayload) => Promise<string | undefined>;
}

interface Verdict {
  readonly signature: string;
  readonly at: number;
  readonly restUrl?: string;
}

const signatureOf = (router: BorderRouterPayload): string => `${router.borderAgentId ?? ''}|${[...router.addresses].sort().join(',')}`;

export function createBorderRouterBrowser(deps: BorderRouterBrowserDeps): BorderRouterBrowser {
  const now = deps.now ?? Date.now;
  const noScope: ProbeScope = { own: new Set(), onLink: [] };
  const probe = deps.probe ?? (router => probeRestUrl(router, (deps.probeScope ?? (() => noScope))()));
  const verdicts = new Map<string, Verdict>();
  let probing = false;
  let closed = false;

  const isDue = (router: BorderRouterPayload): boolean => {
    const verdict = verdicts.get(router.extendedAddress);
    return verdict === undefined || verdict.signature !== signatureOf(router) || now() - verdict.at >= PROBE_REFRESH_MS;
  };

  async function probeDue(routers: readonly BorderRouterPayload[]): Promise<void> {
    probing = true;
    try {
      for (const router of routers) {
        if (closed) return;
        const signature = signatureOf(router);
        let restUrl: string | undefined;
        try {
          restUrl = await probe(router);
        } catch (error) {
          deps.log('warn', 'border router REST probe faulted', { error: String(error) });
        }
        verdicts.set(router.extendedAddress, { signature, at: now(), ...(restUrl === undefined ? {} : { restUrl }) });
      }
    } finally {
      probing = false;
    }
  }

  return {
    snapshot(configuredExtendedPanId) {
      const routers = boundBorderRouters(
        deps.source.services().flatMap(service => parseMeshcopService(service) ?? []),
        configuredExtendedPanId,
      );
      const present = new Set(routers.map(router => router.extendedAddress));
      for (const key of verdicts.keys()) if (!present.has(key)) verdicts.delete(key);

      if (!probing && !closed) {
        const due = routers.filter(isDue);
        if (due.length > 0) void probeDue(due);
      }
      return routers.map(router => {
        const verdict = verdicts.get(router.extendedAddress);
        return verdict?.signature === signatureOf(router) && verdict.restUrl !== undefined
          ? { ...router, restUrl: verdict.restUrl }
          : router;
      });
    },

    close() {
      if (closed) return;
      closed = true;
      deps.source.close();
    },
  };
}
