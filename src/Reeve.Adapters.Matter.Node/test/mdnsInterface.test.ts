import type { NetworkInterfaceInfo } from 'node:os';
import { describe, expect, it } from 'vitest';

import { ConfigError } from '../src/config.js';
import { resolveMdnsInterface, type HostInterfaces } from '../src/matter/mdnsInterface.js';

function v4(address: string, internal = false): NetworkInterfaceInfo {
  return { address, netmask: '255.255.255.0', family: 'IPv4', mac: '00:00:00:00:00:00', internal, cidr: null };
}

function v6(address: string, internal = false): NetworkInterfaceInfo {
  return { address, netmask: 'ffff:ffff:ffff:ffff::', family: 'IPv6', mac: '00:00:00:00:00:00', internal, cidr: null, scopeid: 0 };
}

const host: HostInterfaces = {
  lo: [v4('127.0.0.1', true), v6('::1', true)],
  eth0: [v4('192.0.2.10'), v6('fe80::1')],
  'eth0.10': [v4('198.51.100.5'), v6('fd00:30::5'), v6('fe80::30')],
  docker0: [v4('172.17.0.1')],
};

const hostLister = (): HostInterfaces => host;
const untouchable = (): HostInterfaces => {
  throw new Error('the host interfaces were consulted');
};

describe('resolveMdnsInterface', () => {
  it('picks the interface holding an IPv4 address inside the subnet', () => {
    const resolved = resolveMdnsInterface({ kind: 'subnet', subnet: '198.51.100.0/24' }, hostLister);
    expect(resolved.interface).toBe('eth0.10');
  });

  it('picks the interface holding an IPv6 address inside the subnet', () => {
    expect(resolveMdnsInterface({ kind: 'subnet', subnet: 'fd00:30::/64' }, hostLister).interface).toBe('eth0.10');
  });

  it('accepts host bits in the network part, as the backbone subnet did', () => {
    expect(resolveMdnsInterface({ kind: 'subnet', subnet: '198.51.100.77/24' }, hostLister).interface).toBe('eth0.10');
  });

  it('never matches an address of the other family', () => {
    const lister = (): HostInterfaces => ({ eth0: [v4('192.0.2.10')] });
    expect(() => resolveMdnsInterface({ kind: 'subnet', subnet: '::/0' }, lister)).toThrowError(ConfigError);
  });

  it('never picks loopback', () => {
    expect(() => resolveMdnsInterface({ kind: 'subnet', subnet: '127.0.0.0/8' }, hostLister)).toThrowError(ConfigError);
    expect(() => resolveMdnsInterface({ kind: 'subnet', subnet: '::1/128' }, hostLister)).toThrowError(ConfigError);
  });

  it('takes the first matching interface in the order the host lists them', () => {
    const twoMatches: HostInterfaces = { lo: [v4('127.0.0.1', true)], eth1: [v4('10.0.0.2')], eth0: [v4('10.0.0.1')] };
    expect(resolveMdnsInterface({ kind: 'subnet', subnet: '10.0.0.0/8' }, () => twoMatches).interface).toBe('eth1');
    expect(resolveMdnsInterface({ kind: 'subnet', subnet: '0.0.0.0/0' }, hostLister).interface).toBe('eth0');
  });

  it('refuses a subnet no interface is on, naming the subnet and the interfaces seen', () => {
    let error: unknown;
    try {
      resolveMdnsInterface({ kind: 'subnet', subnet: '10.9.0.0/16' }, hostLister);
    } catch (caught) {
      error = caught;
    }
    expect(error).toBeInstanceOf(ConfigError);
    const message = (error as Error).message;
    expect(message).toContain('10.9.0.0/16');
    for (const name of ['eth0', 'eth0.10', 'docker0']) expect(message).toContain(name);
    expect(message).not.toContain('lo,');
  });

  it('refuses a subnet that is not a CIDR', () => {
    for (const subnet of [
      '198.51.100.0', '198.51.100.0/33', 'fd00::/129', 'not-a-subnet/24', '198.51.100.0/24/1',
      '198.51.100.0/x', '198.51.100.000/24', 'fe80::%eth0/64', 'fe80::1%2/64',
    ]) {
      expect(() => resolveMdnsInterface({ kind: 'subnet', subnet: subnet }, hostLister), subnet).toThrowError(ConfigError);
    }
  });

  it('uses a named interface without consulting the host', () => {
    expect(resolveMdnsInterface({ kind: 'interface', interface: 'eth9' }, untouchable)).toEqual({ interface: 'eth9' });
  });

  it('leaves mDNS on every interface, silently and without consulting the host, when neither is set', () => {
    expect(resolveMdnsInterface({ kind: 'all' }, untouchable)).toEqual({});
  });
});
