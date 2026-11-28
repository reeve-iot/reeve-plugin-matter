import { BlockList, isIP } from 'node:net';

export interface Cidr {
  readonly family: 'IPv4' | 'IPv6';
  contains(address: string): boolean;
}

export function parseCidr(text: string): Cidr | { readonly refused: string } {
  const [network = '', prefixText, ...rest] = text.split('/');
  const version = isIP(network);
  if (rest.length > 0 || prefixText === undefined || !/^\d{1,3}$/.test(prefixText) || version === 0 || network.includes('%')) {
    return { refused: `"${text}" is not an IPv4 or IPv6 CIDR such as 198.51.100.0/24` };
  }
  const type = version === 4 ? 'ipv4' : 'ipv6';
  const prefix = Number(prefixText);
  if (prefix > (version === 4 ? 32 : 128)) {
    return { refused: `"${text}" has a prefix longer than the address` };
  }
  const block = new BlockList();
  block.addSubnet(network, prefix, type);
  return { family: version === 4 ? 'IPv4' : 'IPv6', contains: address => block.check(address, type) };
}
