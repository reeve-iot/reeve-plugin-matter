import { describe, expect, it } from 'vitest';

import { createReadPayloadCapture } from '../src/matter/readPayloadCapture.js';

const ON_OFF = 0x0006;
const ON_OFF_ON_OFF = 0x0000;

describe('readPayloadCapture', () => {
  it('captures nothing when it is off, which is how it ships', () => {
    const capture = createReadPayloadCapture({ enabled: false });

    expect(capture.offer(ON_OFF, ON_OFF_ON_OFF, true, true)).toBeUndefined();
  });

  it('captures the raw matter.js value AND the normalised one, because the pair is the fixture', () => {
    const capture = createReadPayloadCapture({ enabled: true });

    const fields = capture.offer(ON_OFF, ON_OFF_ON_OFF, { onOff: true }, { '0': true });

    expect(fields).toBeDefined();
    expect(fields!['clusterId']).toBe(ON_OFF);
    expect(fields!['attributeId']).toBe(ON_OFF_ON_OFF);
    expect(fields!['raw']).toBe('{"onOff":true}');
    expect(fields!['normalised']).toBe('{"0":true}');
  });

  it('captures a null value rather than reading it as nothing to capture', () => {
    const capture = createReadPayloadCapture({ enabled: true });

    const fields = capture.offer(ON_OFF, 0x4001, null, null);

    expect(fields).toBeDefined();
    expect(fields!['raw']).toBe('null');
  });

  it('captures each cluster/attribute once, which is what bounds it', () => {
    const capture = createReadPayloadCapture({ enabled: true });

    expect(capture.offer(ON_OFF, ON_OFF_ON_OFF, true, true)).toBeDefined();
    expect(capture.offer(ON_OFF, ON_OFF_ON_OFF, true, true)).toBeUndefined();
    expect(capture.offer(ON_OFF, ON_OFF_ON_OFF, false, false)).toBeUndefined();

    expect(capture.offer(ON_OFF, 0x4001, 0, 0)).toBeDefined();
  });

  it('never captures a cluster that can carry credential material, flag or no flag', () => {
    const capture = createReadPayloadCapture({ enabled: true });

    expect(capture.offer(0x003e, 0, ['cert'], ['cert'])).toBeUndefined();
    expect(capture.offer(0x0031, 1, ['ssid'], ['ssid'])).toBeUndefined();
    expect(capture.offer(0x0046, 3, ['client'], ['client'])).toBeUndefined();
    expect(capture.offer(ON_OFF, ON_OFF_ON_OFF, true, true)).toBeDefined();
  });

  it('stops at its ceiling, so an enabled capture cannot grow without bound', () => {
    const capture = createReadPayloadCapture({ enabled: true, limit: 2 });

    expect(capture.offer(ON_OFF, 0, true, true)).toBeDefined();
    expect(capture.offer(ON_OFF, 1, true, true)).toBeDefined();
    expect(capture.offer(ON_OFF, 2, true, true)).toBeUndefined();
  });

  it('elides a long value rather than writing it out', () => {
    const capture = createReadPayloadCapture({ enabled: true });

    const fields = capture.offer(ON_OFF, 0, 'x'.repeat(4000), 'x'.repeat(4000));

    expect(fields!['raw']).toMatch(/^<elided, \d+ chars>$/);
  });

  it('keeps a uint64 distinguishable from a number, which the bigint hazard turns on', () => {
    const capture = createReadPayloadCapture({ enabled: true });

    const fields = capture.offer(0x001f, 0, [{ subject: 0x1122334455667788n }], [{ '1': 0x1122334455667788n }]);

    expect(fields!['raw']).toBe('[{"subject":"1234605616436508552n"}]');
  });

  it('renders an unrenderable value instead of throwing on the read path', () => {
    const capture = createReadPayloadCapture({ enabled: true });
    const cyclic: Record<string, unknown> = {};
    cyclic['self'] = cyclic;

    const fields = capture.offer(ON_OFF, 0, cyclic, cyclic);

    expect(fields!['raw']).toMatch(/^<unrenderable: /);
  });
});
