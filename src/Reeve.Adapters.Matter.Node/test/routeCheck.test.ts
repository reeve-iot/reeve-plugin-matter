import { describe, expect, it } from 'vitest';
import { diagnoseRoutes, type RouteInterface, type RouteMesh } from '../src/thread/routeCheck.js';

const iface = (acceptRa: number, forwarding: number, maxPlen: number): RouteInterface => ({
  name: 'eth0', acceptRa, forwarding, acceptRaRtInfoMaxPlen: maxPlen, acceptRaRtrPref: null,
});
const mesh: RouteMesh = { extendedPanId: '0011223344556677', networkName: 'home', prefix: 'fd000000000000000000000000000000/64', routerAddresses: ['fe800000000000000000000000000001'] };
const route = (prefix: string, plen: number, gateway: string, device = 'eth0'): string =>
  `${prefix} ${plen.toString(16).padStart(2, '0')} ${'0'.repeat(32)} 00 ${gateway} 00000000 00 00000000 00000001 ${device}`;
const gw = mesh.routerAddresses[0]!;

describe('diagnoseRoutes', () => {
  it.each([[0, 0], [1, 0], [1, 1], [2, 0], [2, 1]] as const)(
    'keeps route verdict independent of accept_ra=%i forwarding=%i', (ra, forwarding) => {
      const result = diagnoseRoutes([iface(ra, forwarding, 0)], route('fd000000000000000000000000000000', 64, gw), [mesh]);
      expect(result.meshes[0]!.routed).toBe(true);
      expect(result.interfaces[0]).toMatchObject({ acceptRa: ra, forwarding, acceptRaRtInfoMaxPlen: 0 });
    },
  );
  it('requires a non-default covering route and excludes rejected routes', () => {
    expect(diagnoseRoutes([iface(2, 0, 64)], '', [mesh]).meshes[0]!.routed).toBe(false);
    expect(diagnoseRoutes([iface(2, 0, 64)], route('00000000000000000000000000000000', 0, gw), [mesh]).meshes[0]!.routed).toBe(false);
    expect(diagnoseRoutes([iface(2, 0, 64)], route('fd000000000000000000000000000000', 0x30, gw), [mesh]).meshes[0]!.routed).toBe(true);
    const rejected = route('fd000000000000000000000000000000', 64, gw).replace('00000001 eth0', '00000201 eth0');
    expect(diagnoseRoutes([iface(2, 0, 64)], rejected, [mesh]).meshes[0]!.routed).toBe(false);
  });
  it('counts a route on any interface and keeps sysctls as separate diagnostics', () => {
    const observed = { ...iface(1, 0, 0), name: 'net1' };
    const other = { ...iface(2, 1, 64), name: 'eth0' };
    const result = diagnoseRoutes([observed, other], route('fd000000000000000000000000000000', 64, gw, 'eth0'), [mesh]);
    expect(result.meshes[0]!.routed).toBe(true);
    expect(result.interfaces.map(value => value.name)).toEqual(['net1', 'eth0']);
  });
  it('checks each mesh independently and reports absence and unknown prefixes', () => {
    const second = { ...mesh, extendedPanId: '8899aabbccddeeff', prefix: 'fd010000000000000000000000000000/64', routerAddresses: ['fe800000000000000000000000000002'] };
    const result = diagnoseRoutes([iface(2, 0, 64)], route('fd000000000000000000000000000000', 64, gw), [mesh, second]);
    expect(result.meshes.map(m => m.routed)).toEqual([true, false]);
    const unknown = diagnoseRoutes([iface(2, 0, 64)], route('fd000000000000000000000000000000', 64, gw), [{ ...mesh, prefix: 'unknown' }]).meshes[0]!;
    expect(unknown.routed).toBeNull();
    expect(unknown.reason).toContain('OMR prefix unknown');
    expect(diagnoseRoutes([iface(2, 0, 64)], null, [mesh]).meshes[0]!.routed).toBeNull();
  });
});
