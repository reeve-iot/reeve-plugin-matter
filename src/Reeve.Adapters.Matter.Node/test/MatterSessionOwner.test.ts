import { describe, expect, it, vi } from 'vitest';

import { MATTER_COMMAND_KINDS, MatterCommandKind } from '../src/protocol/matterSessionFrames.js';
import { MatterSessionOwner, OwnerErrorCode } from '../src/session/MatterSessionOwner.js';

const signal = new AbortController().signal;

function command(commandKind: string, correlationId = 'c-1') {
  return { commandKind, correlationId };
}

describe('MatterSessionOwner', () => {
  it('answers EVERY known command kind rather than leaving any to time out', async () => {
    const owner = new MatterSessionOwner();
    for (const kind of MATTER_COMMAND_KINDS) {
      const response = await owner.handleCommand(command(kind), signal);
      expect(response.correlationId, kind).toBe('c-1');
      expect(response.success, kind).toBe(false);
      expect(response.errorCode, kind).toBe(OwnerErrorCode.NotImplemented);
      expect(response.durationMs, kind).toBeTypeOf('number');
    }
  });

  it('distinguishes a known-but-unimplemented op from an unrecognized one', async () => {
    const owner = new MatterSessionOwner();
    const known = await owner.handleCommand(command(MatterCommandKind.ClusterRead), signal);
    const unknown = await owner.handleCommand(command('matter.from.the.future'), signal);

    expect(known.errorCode).toBe(OwnerErrorCode.NotImplemented);
    expect(unknown.errorCode).toBe(OwnerErrorCode.UnknownCommandKind);
  });

  it('routes to a registered handler and reports it as a capability', async () => {
    const owner = new MatterSessionOwner();
    expect(owner.implementedKinds).toEqual([]);

    owner.register(MatterCommandKind.ClusterRead, cmd => ({
      correlationId: cmd.correlationId,
      success: true,
      payloadJson: '{"ok":true}',
    }));

    expect(owner.implementedKinds).toEqual([MatterCommandKind.ClusterRead]);
    const response = await owner.handleCommand(command(MatterCommandKind.ClusterRead), signal);
    expect(response.success).toBe(true);
    expect(response.payloadJson).toBe('{"ok":true}');
  });

  it('refuses to register a handler for a kind the twin does not declare', () => {
    const owner = new MatterSessionOwner();
    expect(() => owner.register('matter.typo.read', () => ({ correlationId: 'x', success: true }))).toThrowError(
      /unknown command kind/i,
    );
  });

  it('converts a throwing handler into an unsuccessful response, keeping the correlation id', async () => {
    const onHandlerFault = vi.fn();
    const owner = new MatterSessionOwner({ onHandlerFault });
    owner.register(MatterCommandKind.Commission, () => {
      throw new Error('device refused');
    });

    const response = await owner.handleCommand(command(MatterCommandKind.Commission, 'c-9'), signal);
    expect(response.correlationId).toBe('c-9');
    expect(response.success).toBe(false);
    expect(response.errorCode).toBe(OwnerErrorCode.HandlerFault);
    expect(response.errorMessage).toBe('device refused');
    expect(onHandlerFault).toHaveBeenCalledWith(MatterCommandKind.Commission, expect.any(Error));
  });

  it('does not leak a stack trace into the error message', async () => {
    const owner = new MatterSessionOwner();
    owner.register(MatterCommandKind.GetThreadDataset, () => {
      throw new Error('boom');
    });
    const response = await owner.handleCommand(command(MatterCommandKind.GetThreadDataset), signal);
    expect(response.errorMessage).toBe('boom');
    expect(response.errorMessage).not.toContain('at ');
  });

  it('awaits an async handler', async () => {
    const owner = new MatterSessionOwner();
    owner.register(MatterCommandKind.Discover, async cmd => {
      await Promise.resolve();
      return { correlationId: cmd.correlationId, success: true };
    });
    await expect(owner.handleCommand(command(MatterCommandKind.Discover), signal)).resolves.toMatchObject({
      success: true,
    });
  });

  it('builds an empty snapshot by default, and it is a real snapshot not a skipped one', async () => {
    const owner = new MatterSessionOwner();
    expect(await owner.buildSnapshot(signal)).toEqual({ devices: [], states: [] });
  });

  it('delegates snapshot building when supplied, and threads the signal through', async () => {
    const seen: AbortSignal[] = [];
    const owner = new MatterSessionOwner({
      buildSnapshot: s => {
        seen.push(s);
        return {
          devices: [{ externalId: 'node-1', vendor: 'Eve Systems' }],
          states: [{ externalId: 'node-1', telemetry: { batteryPercent: 100 } }],
        };
      },
    });

    expect(await owner.buildSnapshot(signal)).toEqual({
      devices: [{ externalId: 'node-1', vendor: 'Eve Systems' }],
      states: [{ externalId: 'node-1', telemetry: { batteryPercent: 100 } }],
    });
    expect(seen).toEqual([signal]);
  });

  it('awaits an async snapshot builder', async () => {
    const owner = new MatterSessionOwner({
      buildSnapshot: async () => {
        await Promise.resolve();
        return { devices: [{ externalId: 'n', vendor: 'v' }], states: [] };
      },
    });
    expect(await owner.buildSnapshot(signal)).toEqual({
      devices: [{ externalId: 'n', vendor: 'v' }],
      states: [],
    });
  });
});

describe('MatterSessionOwner completion reporting', () => {
  it('reports completion for a successful handler', async () => {
    const onCommandCompleted = vi.fn();
    const owner = new MatterSessionOwner({ onCommandCompleted });
    owner.register(MatterCommandKind.Discover, cmd => ({ correlationId: cmd.correlationId, success: true }));

    await owner.handleCommand(command(MatterCommandKind.Discover, 'c-ok'), signal);

    expect(onCommandCompleted).toHaveBeenCalledTimes(1);
    expect(onCommandCompleted).toHaveBeenCalledWith(
      MatterCommandKind.Discover,
      'c-ok',
      expect.objectContaining({ success: true, durationMs: expect.any(Number) }),
      command(MatterCommandKind.Discover, 'c-ok'),
    );
  });

  it('reports completion for a handler that answers unsuccessfully', async () => {
    const onCommandCompleted = vi.fn();
    const owner = new MatterSessionOwner({ onCommandCompleted });
    owner.register(MatterCommandKind.ClusterRead, cmd => ({
      correlationId: cmd.correlationId,
      success: false,
      errorCode: 'read_failed',
      errorMessage: 'the controller has not hydrated',
    }));

    await owner.handleCommand(command(MatterCommandKind.ClusterRead, 'c-bad'), signal);

    expect(onCommandCompleted).toHaveBeenCalledWith(MatterCommandKind.ClusterRead, 'c-bad', {
      success: false,
      errorCode: 'read_failed',
      errorMessage: 'the controller has not hydrated',
      durationMs: expect.any(Number),
    }, command(MatterCommandKind.ClusterRead, 'c-bad'));
  });

  it('reports completion when the handler throws, and when no handler is registered', async () => {
    const onCommandCompleted = vi.fn();
    const owner = new MatterSessionOwner({ onCommandCompleted });
    owner.register(MatterCommandKind.Decommission, () => {
      throw new Error('device refused');
    });

    await owner.handleCommand(command(MatterCommandKind.Decommission, 'c-throw'), signal);
    await owner.handleCommand(command(MatterCommandKind.FabricReset, 'c-missing'), signal);
    await owner.handleCommand(command('matter.from.the.future', 'c-unknown'), signal);

    expect(onCommandCompleted.mock.calls.map(([kind, correlationId, outcome]) => [kind, correlationId, outcome.errorCode])).toEqual([
      [MatterCommandKind.Decommission, 'c-throw', OwnerErrorCode.HandlerFault],
      [MatterCommandKind.FabricReset, 'c-missing', OwnerErrorCode.NotImplemented],
      ['matter.from.the.future', 'c-unknown', OwnerErrorCode.UnknownCommandKind],
    ]);
  });

  it('redacts credentials out of the reported failure text, but not out of the response', async () => {
    const onCommandCompleted = vi.fn();
    const owner = new MatterSessionOwner({ onCommandCompleted });
    owner.register(MatterCommandKind.Commission, () => {
      throw new Error('rejected pairing code 34970112332');
    });

    const response = await owner.handleCommand(command(MatterCommandKind.Commission), signal);

    expect(response.errorMessage).toBe('rejected pairing code 34970112332');
    expect(onCommandCompleted.mock.calls[0][2].errorMessage).toBe('rejected pairing code «redacted»');
  });
});
