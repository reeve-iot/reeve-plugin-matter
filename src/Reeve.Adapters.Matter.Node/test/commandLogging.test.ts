import { describe, expect, it, vi } from 'vitest';

import { createCommandLogHooks } from '../src/commandLogging.js';
import { MatterSessionOwner } from '../src/session/MatterSessionOwner.js';
import { MatterCommandKind } from '../src/protocol/matterSessionFrames.js';

const command = {
  commandKind: MatterCommandKind.ClusterRead,
  correlationId: 'corr-1',
  payloadJson: JSON.stringify({ nodeId: 'node-7', endpointId: 3, passcode: '20202021' }),
};

describe('command logs', () => {
  it('emits command start and success at info and debug, but stays quiet at notice', async () => {
    for (const level of ['info', 'debug'] as const) {
      const write = vi.fn();
      const hooks = createCommandLogHooks(level, write);
      hooks.onCommand(command.commandKind, command.correlationId, command);
      hooks.onCommandCompleted(command.commandKind, command.correlationId, {
        success: true, errorCode: undefined, errorMessage: undefined, durationMs: 20,
      }, command);
      expect(write.mock.calls.map(call => call[1])).toEqual(['command received', 'command completed']);
    }
    const write = vi.fn();
    const hooks = createCommandLogHooks('notice', write);
    hooks.onCommand(command.commandKind, command.correlationId, command);
    hooks.onCommandCompleted(command.commandKind, command.correlationId, {
      success: true, errorCode: undefined, errorMessage: undefined, durationMs: 20,
    }, command);
    expect(write).not.toHaveBeenCalled();
  });

  it('preserves a bare 64-bit node id as a string', () => {
    const write = vi.fn();
    createCommandLogHooks('info', write).onCommandCompleted(command.commandKind, command.correlationId, {
      success: false, errorCode: 'rejected', errorMessage: undefined, durationMs: 1,
    }, { ...command, payloadJson: '{"nodeId":11529215046068469760}' });
    expect(write.mock.calls[0]?.[2]).toMatchObject({ nodeId: '11529215046068469760' });
  });

  it('converts a small numeric node id to a string', () => {
    const write = vi.fn();
    createCommandLogHooks('info', write).onCommand(command.commandKind, command.correlationId, {
      ...command,
      payloadJson: '{"nodeId":7}',
    });

    expect(write.mock.calls[0]?.[2]).toMatchObject({ nodeId: '7' });
  });

  it.each(['not json', '[1,2]'])('logs a command without identity for payload %s', payloadJson => {
    const write = vi.fn();
    const hooks = createCommandLogHooks('info', write);

    expect(() => hooks.onCommand(command.commandKind, command.correlationId, { ...command, payloadJson })).not.toThrow();
    expect(write).toHaveBeenCalledTimes(1);
    expect(write).toHaveBeenCalledWith('debug', 'command received', expect.not.objectContaining({
      nodeId: expect.anything(),
      endpointId: expect.anything(),
    }));
  });

  it('does not warn for a 4999 ms success at notice', () => {
    const write = vi.fn();
    createCommandLogHooks('notice', write).onCommandCompleted(command.commandKind, command.correlationId, {
      success: true, errorCode: undefined, errorMessage: undefined, durationMs: 4_999,
    }, command);
    expect(write).not.toHaveBeenCalled();
  });

  it('emits one contextual, redacted line when a command fails', async () => {
    const write = vi.fn();
    const owner = new MatterSessionOwner(createCommandLogHooks('notice', write));
    owner.register(command.commandKind, async cmd => ({
      correlationId: cmd.correlationId,
      success: false,
      errorCode: 'rejected',
      errorMessage: 'rejected pairing code 20202021',
    }));

    await owner.handleCommand(command, new AbortController().signal);

    expect(write).toHaveBeenCalledTimes(1);
    expect(write).toHaveBeenCalledWith('warn', 'command completed', expect.objectContaining({
      kind: command.commandKind,
      correlationId: command.correlationId,
      nodeId: 'node-7',
      endpointId: 3,
      error: 'rejected pairing code «redacted»',
    }));
    expect(JSON.stringify(write.mock.calls)).not.toContain('20202021');
  });

  it('warns when a successful command takes at least five seconds', () => {
    const write = vi.fn();
    const hooks = createCommandLogHooks('notice', write);
    hooks.onCommandCompleted(command.commandKind, command.correlationId, {
      success: true,
      errorCode: undefined,
      errorMessage: undefined,
      durationMs: 5_000,
    }, command);

    expect(write).toHaveBeenCalledWith('warn', 'command completed', expect.objectContaining({ durationMs: 5_000 }));
  });
});
