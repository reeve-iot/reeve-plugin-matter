import type { MeshcopService } from '../../src/thread/meshcop.js';

export type EditableService = MeshcopService & { readonly txt: Map<string, Uint8Array> };

export const XA = 'aabbccddeeff0011';
export const XP = 'dead00beef00cafe';
export const BA_ID = '00112233445566778899aabbccddeeff';

const hex = (text: string): Uint8Array => Uint8Array.from(Buffer.from(text, 'hex'));
const utf8 = (text: string): Uint8Array => Uint8Array.from(Buffer.from(text, 'utf8'));

export const sbWithRole = (role: number): Uint8Array => {
  const value = (role << 9) | 0x0a0;
  return Uint8Array.from([(value >>> 24) & 0xff, (value >>> 16) & 0xff, (value >>> 8) & 0xff, value & 0xff]);
};

export function service(overrides: {
  instance?: string;
  xa?: string;
  xp?: string;
  id?: string;
  role?: number;
  nn?: string;
  vn?: string;
  mn?: string;
  tv?: string;
  pt?: string | null;
  at?: boolean;
  addresses?: readonly string[];
  extra?: ReadonlyArray<[string, Uint8Array]>;
  omit?: readonly string[];
} = {}): EditableService {
  const txt = new Map<string, Uint8Array>([
    ['xa', hex(overrides.xa ?? XA)],
    ['xp', hex(overrides.xp ?? XP)],
    ['id', hex(overrides.id ?? BA_ID)],
    ['sb', sbWithRole(overrides.role ?? 2)],
    ['nn', utf8(overrides.nn ?? 'HomeMesh')],
    ['vn', utf8(overrides.vn ?? 'Acme')],
    ['mn', utf8(overrides.mn ?? 'Hub1')],
    ['tv', utf8(overrides.tv ?? '1.4.0')],
  ]);
  if (overrides.pt !== null) txt.set('pt', hex(overrides.pt ?? '01020304'));
  if (overrides.at ?? true) txt.set('at', hex('0000000000000001'));
  for (const [key, value] of overrides.extra ?? []) txt.set(key, value);
  for (const key of overrides.omit ?? []) txt.delete(key);
  return { instance: overrides.instance ?? 'Acme Hub', txt, addresses: overrides.addresses ?? ['192.0.2.20'] };
}
