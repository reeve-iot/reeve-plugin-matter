import { readFileSync } from 'node:fs';

export interface RouteInterface {
  readonly name: string;
  readonly acceptRa: number | null;
  readonly forwarding: number | null;
  readonly acceptRaRtInfoMaxPlen: number | null;
  readonly acceptRaRtrPref?: number | null;
}

export interface RouteMesh {
  readonly extendedPanId: string;
  readonly networkName?: string;
  readonly prefix: string;
  readonly omrPrefixStatus?: 'missing' | 'malformed' | 'present';
  readonly routerAddresses: readonly string[];
}

export interface MeshRouteResult extends RouteMesh {
  readonly routed: boolean | null;
  readonly reason: string;
}

export interface RouteDiagnostic {
  readonly interfaces: readonly RouteInterface[];
  readonly meshes: readonly MeshRouteResult[];
}

export function readRouteDiagnostic(
  selectedInterface: string | undefined,
  availableInterfaces: readonly string[],
  meshes: readonly RouteMesh[],
): RouteDiagnostic {
  const names = selectedInterface === undefined ? availableInterfaces : [selectedInterface];
  const values = names.map(name => {
    const read = (key: string): number | null => {
      try {
        const parsed = Number.parseInt(readFileSync(`/proc/sys/net/ipv6/conf/${name}/${key}`, 'utf8').trim(), 10);
        return Number.isFinite(parsed) ? parsed : null;
      } catch { return null; }
    };
    return { name, acceptRa: read('accept_ra'), forwarding: read('forwarding'), acceptRaRtInfoMaxPlen: read('accept_ra_rt_info_max_plen'), acceptRaRtrPref: read('accept_ra_rtr_pref') };
  });
  let table: string | null;
  try { table = readFileSync('/proc/net/ipv6_route', 'utf8'); } catch { table = null; }
  return diagnoseRoutes(values, table, meshes);
}

interface ParsedRoute {
  readonly destination: bigint;
  readonly prefixLength: number;
  readonly gateway: bigint;
  readonly interfaceName: string;
  readonly flags: number;
}

const hexAddress = (address: string): bigint | undefined => {
  const compact = address.replaceAll(':', '').toLowerCase();
  return /^[0-9a-f]{32}$/.test(compact) ? BigInt(`0x${compact}`) : undefined;
};

function parseRoutes(table: string): ParsedRoute[] {
  const routes: ParsedRoute[] = [];
  for (const line of table.split(/\r?\n/)) {
    const fields = line.trim().split(/\s+/);
    if (fields.length < 10) continue;
    const destination = hexAddress(fields[0]!);
    const gateway = hexAddress(fields[4]!);
    const prefixLength = Number.parseInt(fields[1]!, 16);
    const flags = Number.parseInt(fields[8]!, 16);
    if (destination !== undefined && gateway !== undefined && prefixLength >= 0 && prefixLength <= 128
      && Number.isFinite(flags) && (flags & 0x200) === 0)
      routes.push({ destination, gateway, prefixLength, interfaceName: fields[9]!, flags });
  }
  return routes;
}

function covers(route: ParsedRoute, address: bigint, prefixLength: number): boolean {
  if (route.prefixLength > prefixLength) return false;
  const shift = BigInt(128 - route.prefixLength);
  return (route.destination >> shift) === (address >> shift);
}

export function diagnoseRoutes(
  interfaces: readonly RouteInterface[],
  routeTable: string | null,
  meshes: readonly RouteMesh[],
): RouteDiagnostic {
  let routes: ParsedRoute[];
  let routeTableUnavailable = routeTable === null;
  try { routes = routeTableUnavailable ? [] : parseRoutes(routeTable!); }
  catch { routes = []; routeTableUnavailable = true; }
  const results = meshes.map(mesh => {
    const { omrPrefixStatus, ...reportedMesh } = mesh;
    const [prefixAddress, prefixBits] = mesh.prefix.split('/');
    const meshAddress = prefixAddress === undefined || mesh.prefix === 'unknown' ? undefined : hexAddress(prefixAddress);
    const meshPrefixLength = prefixBits === undefined ? 64 : Number.parseInt(prefixBits, 10);
    const matchingRoute = meshAddress !== undefined && routes.some(route =>
      route.prefixLength > 0 && route.prefixLength <= meshPrefixLength &&
      covers(route, meshAddress, meshPrefixLength));
    const routed = routeTableUnavailable || meshAddress === undefined ? null : matchingRoute;
    return {
      ...reportedMesh,
      routed,
      reason: routed === null
        ? meshAddress === undefined ? `OMR prefix ${omrPrefixStatus ?? 'unknown'}` : 'IPv6 route table unavailable'
        : routed ? 'Route to the mesh prefix is present' : 'No route covers the OMR prefix',
    };
  });
  return { interfaces, meshes: results };
}
