import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

import { parseMeshcopService } from '../src/thread/meshcop.js';
import { toThreadStatusPayload, type ThreadHeartbeat } from '../src/thread/threadHeartbeat.js';
import { service } from './support/meshcopServices.js';

const fixture = (name: string): unknown =>
  JSON.parse(readFileSync(fileURLToPath(new URL(`../../../tests/fixtures/thread-status/${name}.json`, import.meta.url)), 'utf8'));

const ROUTER = { ...parseMeshcopService(service({ extra: [['omr', Uint8Array.from([64, 0xfd, 0, 0, 0, 0, 0, 0, 0])]] }))!, restUrl: 'http://192.0.2.20:8081' };

const FULL: ThreadHeartbeat = {
  source: 'border-router',
  transport: 'rest',
  isOnline: false,
  networkName: 'reeve-thread',
  role: 'detached',
  routerCount: 2,
  childCount: 1,
  otbrVersion: 'v2026.08.0',
  error: 'border router is detached',
  errorReason: 'untrusted',
  borderRouters: [ROUTER],
  configuredExtendedPanId: 'dead00beef00cafe',
  configuredBorderAgentId: '00112233445566778899aabbccddeeff',
  routeDiagnostic: {
    interfaces: [{ name: 'net1', acceptRa: 1, forwarding: 0, acceptRaRtInfoMaxPlen: 64, acceptRaRtrPref: 0 }],
    meshes: [{ extendedPanId: '0011223344556677', networkName: 'Home', prefix: 'fd12:3456:789a:bcde::/64',
      routerAddresses: ['fe80::1'], routed: true, reason: 'Route to the mesh prefix is present' }],
  },
};
const TS = '2026-09-30T09:00:00.000Z';

describe('the matterThreadStatus payload the C# record is tested against', () => {
  it('serializes a heartbeat carrying every field to the full fixture', () => {
    expect(JSON.parse(JSON.stringify(toThreadStatusPayload(FULL, TS)))).toEqual(fixture('full'));
  });

  it('omits what the source cannot know rather than sending nulls, as the minimal fixture', () => {
    const payload = toThreadStatusPayload({ source: 'none', isOnline: false }, TS);

    expect(payload).toEqual({ isOnline: false, source: 'none', timestamp: TS });
    expect(JSON.parse(JSON.stringify(payload))).toEqual(fixture('minimal'));
  });
});
