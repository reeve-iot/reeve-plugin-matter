import type { BorderRouterClient, BorderRouterNodeState, BorderRouterTransport } from './borderRouterClient.js';
import { DEFAULT_TIMEOUT_MS, fail, getOverNode, type RestGet } from './borderRouterTransport.js';

export const REST_TRANSPORT: BorderRouterTransport = 'rest';
const HEX = /^[0-9a-fA-F]+$/;
const XP = /^[0-9a-fA-F]{16}$/;

export function createRestBorderRouterClient(
  baseUrl: URL,
  options: { readonly timeoutMs?: number } = {},
): BorderRouterClient {
  const timeoutMs = options.timeoutMs ?? DEFAULT_TIMEOUT_MS;
  const root = rootOf(baseUrl);

  return restClientOver(REST_TRANSPORT, (path, accept) =>
    getOverNode(new URL(path, root), { headers: { Accept: accept }, timeoutMs }));
}

export function restClientOver(transport: BorderRouterTransport, get: RestGet): BorderRouterClient {
  return {
    transport,

    async activeDataset() {
      const answer = await get('node/dataset/active', 'text/plain');
      if (!answer.ok) return answer;
      if (answer.value.status === 204) return { ok: true, value: undefined };
      const hex = answer.value.body.trim();
      return answer.value.status === 200 && HEX.test(hex) ? { ok: true, value: hex } : fail('unexpected-response');
    },

    async nodeState() {
      const answer = await get('node', 'application/json');
      if (!answer.ok) return answer;
      const node = answer.value.status === 200 ? parseNode(answer.value.body) : undefined;
      return node === undefined ? fail('unexpected-response') : { ok: true, value: node };
    },

    async borderAgentId() {
      const answer = await get('node/ba-id', 'application/json');
      if (!answer.ok) return answer;
      const id = answer.value.status === 200 ? parseJson(answer.value.body) : undefined;
      return typeof id === 'string' && HEX.test(id) ? { ok: true, value: id.toLowerCase() } : fail('unexpected-response');
    },
  };
}

export function rootOf(baseUrl: URL): string {
  const base = new URL(baseUrl.href);
  base.search = '';
  base.hash = '';
  return base.href.endsWith('/') ? base.href : `${base.href}/`;
}

function parseJson(body: string): unknown {
  try {
    return JSON.parse(body);
  } catch {
    return undefined;
  }
}

function parseNode(body: string): BorderRouterNodeState | undefined {
  const json = parseJson(body);
  if (typeof json !== 'object' || json === null) return undefined;
  const record = json as Record<string, unknown>;
  const pick = (...keys: string[]): unknown => keys.map(key => record[key]).find(value => value !== undefined);

  const role = pick('state', 'State');
  if (typeof role !== 'string' || role === '') return undefined;
  const networkName = pick('networkName', 'NetworkName');
  const routers = pick('routerCount', 'NumOfRouter');
  const baId = pick('baId', 'BaId');
  const xp = pick('extPanId', 'ExtPanId');
  return {
    role: role.toLowerCase(),
    ...(typeof networkName === 'string' && networkName !== '' ? { networkName } : {}),
    ...(typeof routers === 'number' && Number.isInteger(routers) ? { routerCount: routers } : {}),
    ...(typeof baId === 'string' && HEX.test(baId) ? { borderAgentId: baId.toLowerCase() } : {}),
    ...(typeof xp === 'string' && XP.test(xp) ? { extendedPanId: xp.toLowerCase() } : {}),
  };
}
