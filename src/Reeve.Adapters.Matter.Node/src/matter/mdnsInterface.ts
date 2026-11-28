import { networkInterfaces, type NetworkInterfaceInfo } from 'node:os';

import { ConfigError } from '../config.js';
import { parseCidr, type Cidr } from './cidr.js';
import type { MdnsScopeSetting } from '../config.js';

export type HostInterfaces = NodeJS.Dict<NetworkInterfaceInfo[]>;

export interface ResolvedMdnsInterface {
  readonly interface?: string;
}

function match(cidr: Cidr, interfaces: HostInterfaces): { readonly name?: string; readonly seen: readonly string[] } {
  const seen: string[] = [];
  for (const [name, addresses] of Object.entries(interfaces)) {
    const external = (addresses ?? []).filter(a => !a.internal);
    if (external.length === 0) continue;
    seen.push(name);
    if (external.some(a => a.family === cidr.family && cidr.contains(a.address))) return { name, seen };
  }
  return { seen };
}

export function resolveMdnsInterface(scope: MdnsScopeSetting, listInterfaces: () => HostInterfaces): ResolvedMdnsInterface {
  switch (scope.kind) {
    case 'all': return {};
    case 'interface': return { interface: scope.interface };
    case 'subnet': {
      const cidr = parseCidr(scope.subnet);
      if ('refused' in cidr) throw new ConfigError(`Matter__MdnsNetworkSubnet: ${cidr.refused}`);
      const found = match(cidr, listInterfaces());
      if (found.name === undefined) {
        throw new ConfigError(`no interface has an address in mDNS subnet ${scope.subnet} (seen: ${found.seen.join(', ') || 'none'}); set MATTER_MDNS_SCOPE=interface with Matter__MdnsNetworkInterface, or correct the subnet`);
      }
      return { interface: found.name };
    }
  }
}

export function hostInterfaces(): HostInterfaces {
  return networkInterfaces();
}
