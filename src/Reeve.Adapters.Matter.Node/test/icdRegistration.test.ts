import { describe, expect, it } from 'vitest';
import { IcdClient } from '@matter/main';
import { IcdManagementClient } from '@matter/main/behaviors/icd-management';
import { BasicInformationClient } from '@matter/main/behaviors/basic-information';

import { MatterController } from '../src/matter/MatterController.js';

const SPEC_1_4_0 = 0x01040000;
const SPEC_1_3_0 = 0x01030000;

const OPERATING_MODE_SIT = 0;
const OPERATING_MODE_LIT = 1;

class FakeObservable<T> {
  readonly listeners = new Set<(value: T) => void>();
  on(listener: (value: T) => void): void {
    this.listeners.add(listener);
  }
  off(listener: (value: T) => void): void {
    this.listeners.delete(listener);
  }
  emit(value: T): void {
    for (const listener of [...this.listeners]) listener(value);
  }
}

interface PeerOptions {
  readonly operatingMode?: number;
  readonly longIdleTimeSupport?: boolean;
  readonly checkInProtocolSupport?: boolean;
  readonly specificationVersion?: number;
  readonly registered?: boolean;
  readonly stateUnreadable?: boolean;
}

function peer(nodeId: bigint, options: PeerOptions = {}) {
  const checkedIn = new FakeObservable<{ counter: number }>();
  return {
    peerAddress: { nodeId },
    behaviors: { has: () => true },
    eventsOf: () => ({ checkedIn }),
    checkedIn,
    maybeStateOf(type: unknown) {
      if (options.stateUnreadable === true) throw new Error('behaviour is not initialised');
      if (type === IcdManagementClient) return { operatingMode: options.operatingMode };
      if (type === BasicInformationClient) return { specificationVersion: options.specificationVersion };
      if (type === IcdClient) return { key: options.registered === true ? new Uint8Array(16) : undefined };
      return undefined;
    },
    maybeFeaturesOf(type: unknown) {
      if (options.stateUnreadable === true) throw new Error('behaviour is not initialised');
      if (type === IcdManagementClient) {
        return {
          longIdleTimeSupport: options.longIdleTimeSupport === true,
          checkInProtocolSupport: options.checkInProtocolSupport === true,
        };
      }
      return undefined;
    },
  };
}

interface Line {
  level: string;
  message: string;
  fields?: Record<string, unknown>;
}

function watch(peers: ReturnType<typeof peer>[]): { lines: Line[]; stop: () => void } {
  const lines: Line[] = [];
  const node = { peers: Object.assign(peers, { clusterInstalled: () => new FakeObservable<unknown>() }) };
  const controller = new MatterController({
    node: node as never,
    log: (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) }),
  });
  const stop = controller.watchIcdCheckIns(() => undefined);
  return { lines, stop };
}

const icdLine = (lines: Line[]): Line => {
  const found = lines.filter(l => l.message.startsWith('ICD peer'));
  expect(found).toHaveLength(1);
  return found[0]!;
};

describe('ICD registration is reported per peer', () => {
  it('warns when a LIT peer has no registration, and says events are being lost', () => {
    const { lines, stop } = watch([peer(7n, { operatingMode: OPERATING_MODE_LIT, registered: false })]);
    const line = icdLine(lines);

    expect(line.level).toBe('warn');
    expect(line.message).toContain('events are being lost');
    expect(line.fields).toMatchObject({ nodeId: '7', operatingMode: 'LIT', registered: false });
    stop();
  });

  it('reports a registered LIT peer at info', () => {
    const { lines, stop } = watch([
      peer(8n, {
        operatingMode: OPERATING_MODE_LIT,
        longIdleTimeSupport: true,
        checkInProtocolSupport: true,
        specificationVersion: SPEC_1_4_0,
        registered: true,
      }),
    ]);
    const line = icdLine(lines);

    expect(line.level).toBe('info');
    expect(line.fields).toMatchObject({
      operatingMode: 'LIT',
      longIdleTimeSupport: true,
      checkInProtocolSupport: true,
      specificationVersion: '0x01040000',
      litSupported: true,
      registered: true,
    });
    stop();
  });

  it('separates the two halves of the gate for a LIT device that declares an older specification', () => {
    const { lines, stop } = watch([
      peer(9n, {
        operatingMode: OPERATING_MODE_LIT,
        longIdleTimeSupport: true,
        checkInProtocolSupport: true,
        specificationVersion: SPEC_1_3_0,
        registered: false,
      }),
    ]);
    const line = icdLine(lines);

    expect(line.level).toBe('warn');
    expect(line.fields).toMatchObject({
      operatingMode: 'LIT',
      longIdleTimeSupport: true,
      specificationVersion: '0x01030000',
      litSupported: false,
    });
    stop();
  });

  it('does not warn about a SIT peer, whose silence between polls is by design', () => {
    const { lines, stop } = watch([
      peer(10n, { operatingMode: OPERATING_MODE_SIT, specificationVersion: SPEC_1_4_0, registered: false }),
    ]);
    const line = icdLine(lines);

    expect(line.level).toBe('info');
    expect(line.fields).toMatchObject({ operatingMode: 'SIT', litSupported: false });
    stop();
  });

  it('reports an unknown operating mode as unknown rather than guessing SIT', () => {
    const { lines, stop } = watch([peer(11n, { registered: false })]);

    expect(icdLine(lines).fields).toMatchObject({ operatingMode: 'unknown', specificationVersion: 'unknown' });
    stop();
  });

  it('never costs a check-in when the peer state cannot be read', () => {
    const unreadable = peer(12n, { stateUnreadable: true });
    const lines: Line[] = [];
    const node = { peers: Object.assign([unreadable], { clusterInstalled: () => new FakeObservable<unknown>() }) };
    const controller = new MatterController({
      node: node as never,
      log: (level, message, fields) => lines.push({ level, message, ...(fields ? { fields } : {}) }),
    });

    const seen: unknown[] = [];
    const stop = controller.watchIcdCheckIns(checkIn => seen.push(checkIn));
    unreadable.checkedIn.emit({ counter: 3 });

    expect(seen).toEqual([{ nodeId: 12n, icdCounter: 3 }]);
    expect(lines.some(l => l.level === 'warn' && l.message.includes('ICD registration state'))).toBe(true);
    stop();
  });
});
