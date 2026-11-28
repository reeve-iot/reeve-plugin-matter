import { SessionProtocol } from '@reeve-iot/workload-client';
import { describe, expect, it } from 'vitest';

import { REEVE_ADMIN_NODE_ID } from '../src/matter/controllerNode.js';
import {
  MATTER_COMMAND_KINDS,
  MATTER_CONTROL_COMMAND_KINDS,
  MATTER_DATA_KINDS,
  MATTER_KV_OPS,
  MATTER_REVERSE_COMMAND_KINDS,
  MatterCommandKind,
  MatterControlCommandKind,
  MatterKvErrorCode,
  isFastLane,
} from '../src/protocol/matterSessionFrames.js';
import { CANCEL_COMMAND_REQUEST_KEYS, LongCommandDispatcher } from '../src/session/LongCommandDispatcher.js';
import { MatterSessionOwner } from '../src/session/MatterSessionOwner.js';
import { SHARING_CODE_OUTCOMES } from '../src/thread/sharedDatasetRead.js';
import { ThreadNetworkErrorCode } from '../src/thread/threadSource.js';
import { expectRequestKeysRead, wireFixture } from './support/wireFixtures.js';

const kinds = wireFixture('protocol-kinds') as Record<string, string[]>;
const sorted = (values: Iterable<string>): string[] => [...values].sort();

describe('the Matter wire vocabulary the C# constants are tested against', () => {
  it('serves the fixture command kinds in their order', () => {
    expect([...MATTER_COMMAND_KINDS]).toEqual(kinds['commandKinds']);
  });

  it('sends the fixture data kinds', () => {
    expect(sorted(MATTER_DATA_KINDS)).toEqual(sorted(kinds['dataKinds']!));
  });

  it('partitions the fast lane as the fixture does, and treats an unknown kind as long-lane rather than throwing', () => {
    for (const kind of MATTER_COMMAND_KINDS) {
      expect(isFastLane(kind), `fast-lane disagreement for ${kind}`).toBe(kinds['fastLaneKinds']!.includes(kind));
    }
    expect(isFastLane('matter.something.from.the.future')).toBe(false);
    expect(isFastLane('')).toBe(false);
  });

  it('keeps the reverse and control kinds as the fixture has them, outside the op list', () => {
    expect(sorted(MATTER_REVERSE_COMMAND_KINDS)).toEqual(sorted(kinds['reverseCommandKinds']!));
    expect(sorted(MATTER_CONTROL_COMMAND_KINDS)).toEqual(sorted(kinds['controlCommandKinds']!));
    for (const kind of [...MATTER_REVERSE_COMMAND_KINDS, ...MATTER_CONTROL_COMMAND_KINDS]) {
      expect(MATTER_COMMAND_KINDS as readonly string[], `${kind} must not be an op`).not.toContain(kind);
    }
  });

  it('uses the fixture storage ops and error codes', () => {
    expect(sorted(MATTER_KV_OPS)).toEqual(sorted(kinds['kvOps']!));
    expect(sorted(Object.values(MatterKvErrorCode))).toEqual(sorted(kinds['kvErrorCodes']!));
  });

  it('refuses with the fixture error codes', () => {
    expect(sorted(SHARING_CODE_OUTCOMES)).toEqual(sorted(kinds['sharedDatasetErrorCodes']!));
    expect(sorted(Object.values(ThreadNetworkErrorCode))).toEqual(sorted(kinds['threadNetworkErrorCodes']!));
  });

  it('holds the controller fabric to the node id the plugin grants access to', () => {
    expect(REEVE_ADMIN_NODE_ID).toBe(BigInt((wireFixture('controller-node') as { controllerNodeId: string }).controllerNodeId));
  });

  it('is sent only keys the dispatcher reads, and every key it reads', () => {
    expectRequestKeysRead([wireFixture('command-requests')['cancelCommand']], CANCEL_COMMAND_REQUEST_KEYS);
  });

  it('stops the target a C# cancel request names', async () => {
    const cancel = wireFixture('command-requests')['cancelCommand'] as { correlationId: string; targetCorrelationId: string };
    const owner = new MatterSessionOwner();
    let stopped = false;
    owner.register(MatterCommandKind.Commission, (_command, signal) => {
      signal.addEventListener('abort', () => (stopped = true), { once: true });
      return new Promise(() => {});
    });
    const wire = { sendEnvelope: () => Promise.resolve() };
    const dispatcher = new LongCommandDispatcher(owner);
    const frame = (kind: string, correlationId: string, payload: unknown) =>
      SessionProtocol.createCommand({ commandKind: kind, correlationId, payloadJson: JSON.stringify(payload) });

    dispatcher.intercept(frame(MatterCommandKind.Commission, cancel.targetCorrelationId, { correlationId: cancel.targetCorrelationId }), wire);
    await new Promise<void>(resolve => setImmediate(resolve));
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, cancel.correlationId, cancel), wire);

    expect(stopped).toBe(true);
  });
});
