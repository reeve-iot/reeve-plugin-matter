import { describe, expect, it } from 'vitest';

import {
  BLE_PROXY_PROTOCOL_VERSION,
  decodeProxyFrame,
  encodeProxyFrame,
  normalizeBleUuid,
  type ProxyFrame,
} from '../src/ble/proxyProtocol.js';

const roundTrip = (frame: ProxyFrame): ProxyFrame => decodeProxyFrame(encodeProxyFrame(frame));

const MATTER_SERVICE = 'fff6';
const C1 = '18ee2ef5-263d-4559-959f-4f9c429f9d11';
const ADDRESS = 'aa:bb:cc:dd:ee:ff';

describe('BLE proxy frames survive the wire', () => {
  it('round-trips every request the central ever sends', () => {
    const requests: ProxyFrame[] = [
      { kind: 'request', requestId: 0, op: 'hello', protocolVersion: BLE_PROXY_PROTOCOL_VERSION },
      { kind: 'request', requestId: 1, op: 'scan.start' },
      { kind: 'request', requestId: 2, op: 'scan.stop' },
      { kind: 'request', requestId: 3, op: 'connect', peripheral: ADDRESS },
      { kind: 'request', requestId: 4, op: 'disconnect', peripheral: ADDRESS },
      { kind: 'request', requestId: 5, op: 'discover', peripheral: ADDRESS, service: MATTER_SERVICE },
      { kind: 'request', requestId: 6, op: 'read', peripheral: ADDRESS, service: MATTER_SERVICE, characteristic: C1 },
      {
        kind: 'request',
        requestId: 7,
        op: 'write',
        peripheral: ADDRESS,
        service: MATTER_SERVICE,
        characteristic: C1,
        data: new Uint8Array([0x65, 0x6c, 0x04]),
        withResponse: false,
      },
      { kind: 'request', requestId: 8, op: 'subscribe', peripheral: ADDRESS, service: MATTER_SERVICE, characteristic: C1 },
      { kind: 'request', requestId: 9, op: 'unsubscribe', peripheral: ADDRESS, service: MATTER_SERVICE, characteristic: C1 },
    ];

    for (const request of requests) {
      expect(roundTrip(request)).toEqual(request);
    }
  });

  it('round-trips every reply and event the radio side ever sends', () => {
    const answers: ProxyFrame[] = [
      { kind: 'reply', requestId: 0, result: { protocolVersion: BLE_PROXY_PROTOCOL_VERSION, radioState: 'poweredOn' } },
      { kind: 'reply', requestId: 3, result: { attMtu: 247 } },
      { kind: 'reply', requestId: 5, result: { characteristics: [C1] } },
      { kind: 'reply', requestId: 6, result: { data: new Uint8Array([1, 2, 3]) } },
      { kind: 'reply', requestId: 1, result: {} },
      { kind: 'error', requestId: 3, message: 'peripheral went away', reason: 'disconnected' },
      { kind: 'event', event: 'discovered', peripheral: ADDRESS, serviceData: new Uint8Array(8) },
      {
        kind: 'event',
        event: 'notify',
        peripheral: ADDRESS,
        service: MATTER_SERVICE,
        characteristic: C1,
        data: new Uint8Array([9, 9]),
      },
      { kind: 'event', event: 'peripheralDisconnected', peripheral: ADDRESS, reason: '0x3e' },
      { kind: 'event', event: 'radioState', state: 'poweredOn' },
    ];

    for (const answer of answers) {
      expect(roundTrip(answer)).toEqual(answer);
    }
  });

  it('carries binary payloads byte-exact, including the high half of every byte', () => {
    const every = new Uint8Array(256);
    for (let index = 0; index < 256; index++) every[index] = index;

    const decoded = roundTrip({
      kind: 'request',
      requestId: 1,
      op: 'write',
      peripheral: ADDRESS,
      service: MATTER_SERVICE,
      characteristic: C1,
      data: every,
      withResponse: false,
    });

    expect(decoded).toMatchObject({ op: 'write', data: every });
  });

  it('encodes payloads as base64 text, so a capture is readable and a proxy can be written in anything', () => {
    const wire = JSON.parse(
      encodeProxyFrame({ kind: 'event', event: 'discovered', peripheral: ADDRESS, serviceData: new Uint8Array([0, 255]) }),
    );
    expect(wire).toEqual({ event: 'discovered', peripheral: ADDRESS, serviceData: 'AP8=' });
  });
});

describe('BLE proxy frames from an untrusted far side', () => {
  const refuses = (wire: unknown, because: string) => {
    expect(() => decodeProxyFrame(typeof wire === 'string' ? wire : JSON.stringify(wire)), because).toThrow();
  };

  it('refuses anything that is not an object', () => {
    refuses('null', 'null is valid JSON and is not a frame');
    refuses('7', 'a bare number is not a frame');
    refuses('[]', 'an array is not a frame');
    refuses('not json at all', 'a parse failure must not escape as a SyntaxError from somewhere else');
  });

  it('refuses an op it does not know', () => {
    refuses({ requestId: 1, op: 'reboot' }, 'unknown op');
    refuses({ requestId: 1, op: 'scan.pause' }, 'plausible but unknown op');
  });

  it('refuses a frame that is neither request, reply, error nor event', () => {
    refuses({ requestId: 1 }, 'a request id alone says nothing');
    refuses({ hello: true }, 'no discriminator at all');
  });

  it('refuses a request id that is not a whole non-negative number', () => {
    refuses({ requestId: -1, op: 'scan.start' }, 'negative');
    refuses({ requestId: 1.5, op: 'scan.start' }, 'fractional');
    refuses({ requestId: 'one', op: 'scan.start' }, 'string');
    refuses({ op: 'scan.start' }, 'missing');
  });

  it('refuses an op that arrives without the fields it needs', () => {
    refuses({ requestId: 1, op: 'connect' }, 'connect with no peripheral');
    refuses({ requestId: 1, op: 'read', peripheral: ADDRESS }, 'read with no service or characteristic');
    refuses(
      { requestId: 1, op: 'write', peripheral: ADDRESS, service: MATTER_SERVICE, characteristic: C1 },
      'write with no data',
    );
  });

  it('refuses base64 that is not base64', () => {
    refuses(
      { requestId: 1, op: 'write', peripheral: ADDRESS, service: MATTER_SERVICE, characteristic: C1, data: 'not!b64', withResponse: false },
      'invalid base64 must be a refusal, not a silently truncated buffer',
    );
  });

  it('refuses a radio state it has no meaning for', () => {
    refuses({ event: 'radioState', state: 'warming up' }, 'unknown state');
    refuses({ requestId: 0, result: { protocolVersion: 1, radioState: 'warming up' } }, 'unknown state in hello');
  });

  it('refuses a reply carrying two results at once', () => {
    refuses({ requestId: 1, result: { attMtu: 247, data: 'AA==' } }, 'two results');
  });

  it('refuses an event name it does not know', () => {
    refuses({ event: 'peripheralExploded', peripheral: ADDRESS }, 'unknown event');
  });
});

describe('UUID spelling, which nothing agrees on', () => {
  it('brings matter.js’s spelling and noble’s to the same string', () => {
    expect(normalizeBleUuid('18EE2EF5-263D-4559-959F-4F9C429F9D11')).toBe(
      normalizeBleUuid('18ee2ef5263d4559959f4f9c429f9d11'),
    );
  });

  it('expands the short forms of a SIG-assigned UUID to the one they abbreviate', () => {
    expect(normalizeBleUuid('fff6')).toBe(normalizeBleUuid('0000fff6-0000-1000-8000-00805f9b34fb'));
    expect(normalizeBleUuid('0000FFF6')).toBe(normalizeBleUuid('fff6'));
  });

  it('leaves a 128-bit UUID that is not SIG-based alone apart from spelling', () => {
    expect(normalizeBleUuid('64630238-8772-45F2-B87D-748A83218F04')).toBe('64630238877245f2b87d748a83218f04');
  });

  it('is idempotent, so normalising an already-normalised UUID is safe on both ends', () => {
    const once = normalizeBleUuid('fff6');
    expect(normalizeBleUuid(once)).toBe(once);
  });
});
