import { SessionProtocol } from '@reeve-iot/workload-client';
import { describe, expect, it } from 'vitest';

import { serializeDataEnvelope } from '../src/session/dataEnvelopeJson.js';

const NODE_ID = 1311768467294899326n;

const text = (bytes: Uint8Array): string => new TextDecoder().decode(bytes);

const clientText = (envelope: ReturnType<typeof SessionProtocol.createData>): string =>
  text(SessionProtocol.serializeToUtf8Bytes(envelope));

describe('serializeDataEnvelope: parity with the session client', () => {
  it('keeps fixed wire frames byte-identical', () => {
    const frames = [
      [{ messageId: 'golden-1', type: 'data', payload: { value: 1 }, dataKind: 'state' },
        '{"messageId":"golden-1","type":"data","payload":{"value":1},"dataKind":"state"}'],
      [{ messageId: 'golden-2', type: 'data', payload: { id: 1311768467294899326n }, dataKind: 'matter' },
        '{"messageId":"golden-2","type":"data","payload":{"id":1311768467294899326},"dataKind":"matter"}'],
    ] as const;
    for (const [envelope, expected] of frames) {
      expect(text(serializeDataEnvelope(envelope))).toBe(expected);
    }
  });

  it('matches the client byte for byte on a payload with no 64-bit value', () => {
    const envelope = SessionProtocol.createData(
      {
        instanceId: 'matter-1',
        version: '0.1.0',
        status: 'Online',
        implementedKinds: ['matter.cluster.read', 'matter.cluster.write'],
        degradedReason: undefined,
      },
      'health',
    );

    expect(text(serializeDataEnvelope(envelope))).toBe(clientText(envelope));
  });

  it('drops undefined fields exactly where the client drops them', () => {
    const envelope = SessionProtocol.createData(
      {
        present: 1,
        absent: undefined,
        nested: { keep: 'yes', drop: undefined },
        list: [{ keep: true, drop: undefined }],
      },
      'matterKvRequest',
    );

    expect(text(serializeDataEnvelope(envelope))).toBe(clientText(envelope));
  });

  it('keeps null, which is a value and not an absence', () => {
    const envelope = SessionProtocol.createData({ value: null }, 'k');
    expect(text(serializeDataEnvelope(envelope))).toBe(clientText(envelope));
  });
});

describe('serializeDataEnvelope: the one place it and the client would disagree', () => {
  it('refuses a Date rather than emitting it as an empty object', () => {
    const envelope = SessionProtocol.createData({ timestamp: new Date(0) }, 'health');
    expect(() => serializeDataEnvelope(envelope)).toThrow(
      'payload.timestamp: a DATA payload may only carry plain objects; got Date',
    );
  });

  it('refuses one nested deep, and says where', () => {
    const envelope = SessionProtocol.createData({ metadata: { when: new Map() } }, 'health');
    expect(() => serializeDataEnvelope(envelope)).toThrow(
      'payload.metadata.when: a DATA payload may only carry plain objects; got Map',
    );
  });

  it('formats array-index paths exactly', () => {
    const envelope = SessionProtocol.createData({ items: [new Map()] }, 'health');
    expect(() => serializeDataEnvelope(envelope)).toThrow(
      'payload.items[0]: a DATA payload may only carry plain objects; got Map',
    );
  });

  it('formats a root-level path exactly', () => {
    const envelope = SessionProtocol.createData(new Date(0), 'health');
    expect(() => serializeDataEnvelope(envelope)).toThrow(
      'payload: a DATA payload may only carry plain objects; got Date',
    );
  });

  it('still accepts the byte strings the value contract does use', () => {
    const envelope = SessionProtocol.createData({ blob: new Uint8Array([0xde, 0xad]) }, 'k');
    expect(text(serializeDataEnvelope(envelope))).toContain('"blob":"dead"');
  });
});

describe('serializeDataEnvelope: the 64-bit id the client cannot carry', () => {
  it('emits a bigint as bare, exact digits', () => {
    const envelope = SessionProtocol.createData({ nodeId: NODE_ID, seq: 1n }, 'matterClusterSubscribeEvent');
    const wire = text(serializeDataEnvelope(envelope));

    expect(wire).toContain(`"nodeId":${NODE_ID}`);
    expect(wire).toContain('"seq":1');
    expect(wire).not.toContain('"nodeId":"');
    expect(wire).not.toContain('1311768467294899200');
  });

  it('documents what the client would have done with the same payload', () => {
    const envelope = SessionProtocol.createData({ nodeId: NODE_ID }, 'k');
    expect(() => clientText(envelope)).toThrow(/BigInt/i);

    const rawJSON = (JSON as unknown as { rawJSON(value: string): unknown }).rawJSON;
    const raw = SessionProtocol.createData({ nodeId: rawJSON(NODE_ID.toString()) }, 'k');
    expect(clientText(raw)).toContain('"nodeId":{"rawJSON":"1311768467294899326"}');
    expect(text(serializeDataEnvelope(SessionProtocol.createData({ nodeId: NODE_ID }, 'k')))).toContain(
      `"nodeId":${NODE_ID}`,
    );
  });
});
