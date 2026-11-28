import { SessionProtocol, type AdapterCommandResponse, type SessionEnvelope } from '@reeve-iot/workload-client';
import { CommissioningError } from '@matter/protocol';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { MatterCommandKind, MatterControlCommandKind } from '../src/protocol/matterSessionFrames.js';
import {
  CancelRefusal,
  CommandRefusal,
  DEFAULT_LONG_COMMAND_LANES,
  LongCommandDispatcher,
} from '../src/session/LongCommandDispatcher.js';
import { createCommissionByAddressHandler, createCommissionHandler } from '../src/session/handlers/commissioning.js';
import { MatterSessionOwner } from '../src/session/MatterSessionOwner.js';
import { chainInterceptors } from '../src/session/MatterSessionTransport.js';
import type { MatterController } from '../src/matter/MatterController.js';

class Wire {
  readonly sent: SessionEnvelope[] = [];
  sendEnvelope(envelope: SessionEnvelope): Promise<void> {
    this.sent.push(envelope);
    return Promise.resolve();
  }
  responses(): AdapterCommandResponse[] {
    return this.sent
      .filter(envelope => envelope.type === 'commandResponse')
      .map(envelope => envelope.payload as AdapterCommandResponse);
  }
  responseFor(correlationId: string): AdapterCommandResponse | undefined {
    return this.responses().find(response => response.correlationId === correlationId);
  }
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(r => (resolve = r));
  return { promise, resolve };
}

const tick = () => new Promise<void>(resolve => setImmediate(resolve));

function frame(commandKind: string, correlationId: string, payload: Record<string, unknown> = {}): SessionEnvelope {
  return SessionProtocol.createCommand({
    commandKind,
    correlationId,
    payloadJson: JSON.stringify({ correlationId, ...payload }),
  });
}

function waitingCommission(started: string[]) {
  return async (command: { correlationId: string }, signal: AbortSignal): Promise<AdapterCommandResponse> => {
    started.push(command.correlationId);
    await new Promise<void>(resolve => signal.addEventListener('abort', () => resolve(), { once: true }));
    return { correlationId: command.correlationId, success: false, errorCode: 'canceled' };
  };
}

describe('LongCommandDispatcher', () => {
  it('leaves a command it has no lane for to the session client', () => {
    const dispatcher = new LongCommandDispatcher(new MatterSessionOwner());
    expect(dispatcher.intercept(frame(MatterCommandKind.ClusterRead, 'r-1'), new Wire())).toBe(false);
  });

  it('serves other lanes while a commission is running', async () => {
    const owner = new MatterSessionOwner();
    const started: string[] = [];
    owner.register(MatterCommandKind.Commission, waitingCommission(started));
    owner.register(MatterCommandKind.OtaCheck, cmd => ({ correlationId: cmd.correlationId, success: true }));
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'commission-1'), wire);
    await tick();
    dispatcher.intercept(frame(MatterCommandKind.OtaCheck, 'ota-1'), wire);
    await tick();

    expect(started).toEqual(['commission-1']);
    expect(wire.responseFor('commission-1')).toBeUndefined();
    expect(wire.responseFor('ota-1')?.success).toBe(true);
  });

  it('keeps pairing commands in one lane, in arrival order', async () => {
    const owner = new MatterSessionOwner();
    const first = deferred<AdapterCommandResponse>();
    const order: string[] = [];
    owner.register(MatterCommandKind.Commission, async cmd => {
      order.push(cmd.correlationId);
      return cmd.correlationId === 'c-1' ? first.promise : { correlationId: cmd.correlationId, success: true };
    });
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'c-1'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'c-2'), wire);
    await tick();
    expect(order).toEqual(['c-1']);

    first.resolve({ correlationId: 'c-1', success: true });
    await tick();
    expect(order).toEqual(['c-1', 'c-2']);
    expect(wire.responseFor('c-2')?.success).toBe(true);
  });

  it('stops a running commission on cancel, answers the cancel at once, and releases the lane', async () => {
    const owner = new MatterSessionOwner();
    const started: string[] = [];
    owner.register(MatterCommandKind.Commission, waitingCommission(started));
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'c-1'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'c-2'), wire);
    await tick();

    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'cancel-1', { targetCorrelationId: 'c-1' }), wire);
    await tick();

    expect(wire.responseFor('cancel-1')?.success).toBe(true);
    expect(wire.responseFor('c-1')?.errorCode).toBe('canceled');
    expect(started, 'the next pairing starts once the stopped one has let go').toEqual(['c-1', 'c-2']);
  });

  it('hands a commission cancelled while queued an already-aborted signal', async () => {
    const owner = new MatterSessionOwner();
    const seen: Array<{ id: string; aborted: boolean }> = [];
    const first = deferred<AdapterCommandResponse>();
    owner.register(MatterCommandKind.Commission, async (cmd, signal) => {
      seen.push({ id: cmd.correlationId, aborted: signal.aborted });
      return cmd.correlationId === 'c-1' ? first.promise : { correlationId: cmd.correlationId, success: false, errorCode: 'canceled' };
    });
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'c-1'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'c-2'), wire);
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'x', { targetCorrelationId: 'c-2' }), wire);
    first.resolve({ correlationId: 'c-1', success: true });
    await tick();

    expect(seen).toEqual([{ id: 'c-1', aborted: false }, { id: 'c-2', aborted: true }]);
  });

  it('refuses to cancel what is not running or cannot stop', async () => {
    const owner = new MatterSessionOwner();
    const gate = deferred<AdapterCommandResponse>();
    owner.register(MatterCommandKind.Discover, () => gate.promise);
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);

    dispatcher.intercept(frame(MatterCommandKind.Discover, 'd-1'), wire);
    await tick();
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'a', { targetCorrelationId: 'd-1' }), wire);
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'b', { targetCorrelationId: 'nobody' }), wire);
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'c', {}), wire);
    await tick();

    expect(wire.responseFor('a')?.errorCode).toBe(CancelRefusal.NotCancellable);
    expect(wire.responseFor('b')?.errorCode).toBe(CancelRefusal.NotRunning);
    expect(wire.responseFor('c')?.errorCode).toBe(CancelRefusal.NotRunning);
    gate.resolve({ correlationId: 'd-1', success: true });
  });

  it('stops a pairing whose cancel arrived ahead of it', async () => {
    const owner = new MatterSessionOwner();
    const seen: boolean[] = [];
    owner.register(MatterCommandKind.Commission, (cmd, signal) => {
      seen.push(signal.aborted);
      return { correlationId: cmd.correlationId, success: false, errorCode: 'canceled' };
    });
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);

    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'k', { targetCorrelationId: 'c-1' }), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'c-1'), wire);
    await tick();

    expect(seen).toEqual([true]);
  });

  it('runs a redelivered command once', async () => {
    const owner = new MatterSessionOwner();
    let runs = 0;
    owner.register(MatterCommandKind.OtaCheck, cmd => {
      runs += 1;
      return { correlationId: cmd.correlationId, success: true };
    });
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);
    const envelope = frame(MatterCommandKind.OtaCheck, 'ota-1');

    dispatcher.intercept(envelope, wire);
    dispatcher.intercept(envelope, wire);
    await tick();

    expect(runs).toBe(1);
  });

  it('stops a read-only command with the session but lets a pairing outlive it', async () => {
    const owner = new MatterSessionOwner();
    const aborted: Record<string, boolean> = {};
    const hold = (kind: string) =>
      owner.register(kind as never, (cmd, signal) => {
        const gate = deferred<AdapterCommandResponse>();
        signal.addEventListener('abort', () => {
          aborted[cmd.correlationId] = true;
          gate.resolve({ correlationId: cmd.correlationId, success: false });
        });
        return gate.promise;
      });
    hold(MatterCommandKind.Commission);
    hold(MatterCommandKind.ReadSharedThreadDataset);
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'pair'), wire);
    dispatcher.intercept(frame(MatterCommandKind.ReadSharedThreadDataset, 'share'), wire);
    await tick();
    dispatcher.onTransportEnded();
    await tick();

    expect(aborted['share']).toBe(true);
    expect(aborted['pair']).toBeUndefined();
  });

  it('answers a stopped commission as canceled, not as a missing device', async () => {
    const owner = new MatterSessionOwner();
    const controller = {
      commission: (_payload: string, _timeout: number, _credentials: unknown, _options: unknown, signal: AbortSignal) =>
        new Promise((_resolve, reject) =>
          signal.addEventListener('abort', () => reject(new Error('No device could be commissioned')), { once: true }),
        ),
    } as unknown as MatterController;
    owner.register(MatterCommandKind.Commission, createCommissionHandler(() => controller));
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);

    dispatcher.intercept(
      frame(MatterCommandKind.Commission, 'c-1', { setupPayload: '34970112332', timeoutSeconds: 180 }),
      wire,
    );
    await tick();
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'k', { targetCorrelationId: 'c-1' }), wire);
    await tick();

    const response = wire.responseFor('c-1');
    expect(response?.success).toBe(false);
    expect(response?.errorCode).toBe('canceled');
  });
});

describe('what a stop is blamed for', () => {
  function stoppedThenFails(error: Error) {
    const failOnAbort = (signal: AbortSignal) =>
      new Promise((_resolve, reject) => signal.addEventListener('abort', () => reject(error), { once: true }));
    return {
      commission: (_p: string, _t: number, _c: unknown, _o: unknown, signal: AbortSignal) => failOnAbort(signal),
      commissionByAddress: (...args: unknown[]) => failOnAbort(args[5] as AbortSignal),
    } as unknown as MatterController;
  }

  async function answerAfterStop(kind: string, controller: MatterController, payload: Record<string, unknown>) {
    const owner = new MatterSessionOwner();
    owner.register(MatterCommandKind.Commission, createCommissionHandler(() => controller));
    owner.register(MatterCommandKind.CommissionByAddress, createCommissionByAddressHandler(() => controller));
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);
    dispatcher.intercept(frame(kind, 'c-1', payload), wire);
    await tick();
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'k', { targetCorrelationId: 'c-1' }), wire);
    await vi.waitFor(() => expect(wire.responseFor('c-1')).toBeDefined());
    return wire.responseFor('c-1');
  }

  const byAddress = { ipAddress: '192.0.2.5', port: 5540, passcode: 20202021 };

  it('keeps the real cause of a commissioning step that failed after the stop, for either pairing path', async () => {
    const error = new CommissioningError('attestation was refused by policy');
    const viaCode = await answerAfterStop(MatterCommandKind.Commission, stoppedThenFails(error), {
      setupPayload: '34970112332',
      timeoutSeconds: 180,
    });
    const viaAddress = await answerAfterStop(MatterCommandKind.CommissionByAddress, stoppedThenFails(error), byAddress);

    for (const response of [viaCode, viaAddress]) {
      expect(response, 'answered').toBeDefined();
      expect(response?.errorCode, 'the stop did not cause an attestation failure').not.toBe('canceled');
      expect(JSON.stringify(response)).toContain('attestation was refused by policy');
    }
  });

  it('still answers canceled when the stop made the attempt end before any step ran', async () => {
    const viaAddress = await answerAfterStop(
      MatterCommandKind.CommissionByAddress,
      stoppedThenFails(new Error('Operation aborted')),
      byAddress,
    );
    expect(viaAddress?.errorCode).toBe('canceled');
  });
});

describe('a command the dispatcher refuses without starting', () => {
  afterEach(() => vi.useRealTimers());

  it('answers busy at the bound, while the pairing ahead of it still runs', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const owner = new MatterSessionOwner();
    const first = deferred<AdapterCommandResponse>();
    const started: string[] = [];
    owner.register(MatterCommandKind.Commission, async cmd => {
      started.push(cmd.correlationId);
      return cmd.correlationId === 'running' ? first.promise : { correlationId: cmd.correlationId, success: true };
    });
    const dispatcher = new LongCommandDispatcher(owner);
    const wire = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'running'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'late'), wire);
    await tick();
    expect(wire.responseFor('late'), 'not before the bound').toBeUndefined();
    await vi.advanceTimersByTimeAsync(DEFAULT_LONG_COMMAND_LANES.maxQueueWaitMs + 1);
    await tick();

    expect(wire.responseFor('late')?.errorCode, 'answered at the bound, the head still running').toBe(CommandRefusal.Busy);
    expect(wire.responseFor('running')).toBeUndefined();

    first.resolve({ correlationId: 'running', success: true });
    await tick();
    expect(started, 'the refused pairing never reaches matter.js').toEqual(['running']);
    expect(wire.responses().filter(r => r.correlationId === 'late'), 'answered once').toHaveLength(1);
  });

  it('does not refuse a pairing that started in time', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const owner = new MatterSessionOwner();
    owner.register(MatterCommandKind.Commission, cmd => ({ correlationId: cmd.correlationId, success: true }));
    const dispatcher = new LongCommandDispatcher(owner);
    const wire = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'quick'), wire);
    await tick();
    await vi.advanceTimersByTimeAsync(DEFAULT_LONG_COMMAND_LANES.maxQueueWaitMs + 1);

    expect(wire.responses().map(r => r.success)).toEqual([true]);
  });

  it('answers a queued command of a lost session on the next session instead of leaving the plugin to time out', async () => {
    const owner = new MatterSessionOwner();
    const first = deferred<AdapterCommandResponse>();
    const started: string[] = [];
    owner.register(MatterCommandKind.Commission, async cmd => {
      started.push(cmd.correlationId);
      return cmd.correlationId === 'running' ? first.promise : { correlationId: cmd.correlationId, success: true };
    });
    const dispatcher = new LongCommandDispatcher(owner);
    const before = new Wire();
    const after = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'running'), before);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'waiting'), before);
    await tick();
    dispatcher.onTransportEnded();
    expect(after.responseFor('waiting'), 'nothing is said before a session is there to hear it').toBeUndefined();
    dispatcher.intercept(frame(MatterCommandKind.ClusterRead, 'first-frame'), after);
    await tick();

    expect(after.responseFor('waiting')?.errorCode).toBe(CommandRefusal.SessionLost);
    first.resolve({ correlationId: 'running', success: true });
    await tick();
    expect(after.responseFor('running')?.success, 'the pairing that outlived the session still answers').toBe(true);
    expect(after.responses().filter(r => r.correlationId === 'waiting'), 'answered once').toHaveLength(1);
    expect(started).toEqual(['running']);
  });
});

describe('LongCommandDispatcher shared-state rules', () => {
  function recording(owner: MatterSessionOwner, kinds: string[], log: string[]) {
    const gates = new Map<string, () => void>();
    for (const kind of kinds) {
      owner.register(kind as never, (cmd, signal) => {
        log.push(`start:${cmd.correlationId}${signal.aborted ? '(aborted)' : ''}`);
        return new Promise<AdapterCommandResponse>(resolve => {
          const end = (): void => {
            log.push(`end:${cmd.correlationId}`);
            resolve({ correlationId: cmd.correlationId, success: true });
          };
          gates.set(cmd.correlationId, end);
          if (signal.aborted) end();
          else signal.addEventListener('abort', end, { once: true });
        });
      });
    }
    return (id: string) => gates.get(id)?.();
  }

  it('stops and drains the pairing lane before a fabric reset runs, and holds it until the reset is over', async () => {
    const owner = new MatterSessionOwner();
    const log: string[] = [];
    const release = recording(owner, [MatterCommandKind.Commission, MatterCommandKind.FabricReset], log);
    const dispatcher = new LongCommandDispatcher(owner);
    const wire = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'running'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'queued'), wire);
    await tick();
    expect(dispatcher.intercept(frame(MatterCommandKind.FabricReset, 'reset'), wire)).toBe(true);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'after'), wire);
    await tick();

    expect(log.indexOf('end:running'), 'the pairing is stopped first').toBeGreaterThanOrEqual(0);
    expect(log.indexOf('start:reset')).toBeGreaterThan(log.indexOf('end:running'));
    expect(log, 'the queued pairing never starts un-aborted').toContain('start:queued(aborted)');
    expect(log.indexOf('start:reset')).toBeGreaterThan(log.indexOf('end:queued'));
    expect(log, 'a pairing sent behind the reset waits for it').not.toContain('start:after');

    release('reset');
    await tick();
    expect(log.indexOf('start:after')).toBeGreaterThan(log.indexOf('end:reset'));
    expect(log).not.toContain('start:after(aborted)');
  });

  it('does not let a decommission overlap a fabric reset, but lets it run beside a pairing', async () => {
    const owner = new MatterSessionOwner();
    const log: string[] = [];
    const release = recording(
      owner,
      [MatterCommandKind.Commission, MatterCommandKind.Decommission, MatterCommandKind.FabricReset],
      log,
    );
    const dispatcher = new LongCommandDispatcher(owner);
    const wire = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'pair'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Decommission, 'decom'), wire);
    await tick();
    expect(log, 'a decommission touches one node, not the pairing').toEqual(['start:pair', 'start:decom']);

    dispatcher.intercept(frame(MatterCommandKind.FabricReset, 'reset'), wire);
    await tick();
    expect(log, 'the reset waits for the decommission').not.toContain('start:reset');

    release('decom');
    await tick();
    expect(log).toContain('start:reset');
  });

  it('answers a pairing that outlives its session on the new session, and drops one still waiting', async () => {
    const owner = new MatterSessionOwner();
    const first = deferred<AdapterCommandResponse>();
    const started: string[] = [];
    owner.register(MatterCommandKind.Commission, async cmd => {
      started.push(cmd.correlationId);
      return cmd.correlationId === 'running' ? first.promise : { correlationId: cmd.correlationId, success: true };
    });
    const dispatcher = new LongCommandDispatcher(owner);
    const before = new Wire();
    const after = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'running'), before);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'waiting'), before);
    await tick();
    dispatcher.onTransportEnded();
    dispatcher.intercept(frame(MatterCommandKind.ClusterRead, 'unrelated'), after);
    first.resolve({ correlationId: 'running', success: true });
    await tick();

    expect(after.responseFor('running')?.success).toBe(true);
    expect(before.responseFor('running')).toBeUndefined();
    expect(started, 'nothing is started for a session that is gone').toEqual(['running']);
  });

  it('answers a pairing that finished while the session was down on the next session\'s first frame', async () => {
    const owner = new MatterSessionOwner();
    const pairing = deferred<AdapterCommandResponse>();
    owner.register(MatterCommandKind.Commission, () => pairing.promise);
    const dispatcher = new LongCommandDispatcher(owner);
    const before = new Wire();
    const after = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'pair'), before);
    await tick();
    dispatcher.onTransportEnded();
    pairing.resolve({ correlationId: 'pair', success: true });
    await tick();
    expect(before.responseFor('pair'), 'nothing goes to the session that is gone').toBeUndefined();

    dispatcher.intercept(frame(MatterCommandKind.ClusterRead, 'first-frame'), after);
    await tick();

    expect(after.responseFor('pair')?.success).toBe(true);
    expect(after.responses().filter(r => r.correlationId === 'pair'), 'answered once').toHaveLength(1);
  });

  it('answers a pairing again on the next session when its answer could not be sent on the dying one', async () => {
    const owner = new MatterSessionOwner();
    const pairing = deferred<AdapterCommandResponse>();
    owner.register(MatterCommandKind.Commission, () => pairing.promise);
    owner.register(MatterCommandKind.ReadSharedThreadDataset, cmd => {
      const gate = deferred<AdapterCommandResponse>();
      setImmediate(() => gate.resolve({ correlationId: cmd.correlationId, success: false }));
      return gate.promise;
    });
    const dispatcher = new LongCommandDispatcher(owner);
    const dead = new Wire();
    dead.sendEnvelope = () => Promise.reject(new Error('the socket is closed'));
    const after = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'pair'), dead);
    dispatcher.intercept(frame(MatterCommandKind.ReadSharedThreadDataset, 'share'), dead);
    await tick();
    pairing.resolve({ correlationId: 'pair', success: true });
    await tick();
    await tick();

    dispatcher.intercept(frame(MatterCommandKind.ClusterRead, 'first-frame'), after);
    await tick();

    expect(after.responseFor('pair')?.success).toBe(true);
    expect(after.responseFor('share'), 'a command bound to its session is not carried over').toBeUndefined();
  });

  it('refuses a pairing that waited past the plugin\'s allowance, and still starts one that was stopped', async () => {
    let clock = 0;
    const owner = new MatterSessionOwner();
    const first = deferred<AdapterCommandResponse>();
    const started: string[] = [];
    owner.register(MatterCommandKind.Commission, async cmd => {
      started.push(cmd.correlationId);
      return cmd.correlationId === 'running' ? first.promise : { correlationId: cmd.correlationId, success: true };
    });
    const dispatcher = new LongCommandDispatcher(owner, DEFAULT_LONG_COMMAND_LANES, () => {}, () => clock);
    const wire = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'running'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'late'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'stopped'), wire);
    await tick();
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'k', { targetCorrelationId: 'stopped' }), wire);
    clock += DEFAULT_LONG_COMMAND_LANES.maxQueueWaitMs + 1;
    first.resolve({ correlationId: 'running', success: true });
    await tick();

    expect(wire.responseFor('late')?.errorCode).toBe(CommandRefusal.Busy);
    expect(started, 'a refused pairing never reaches matter.js').toEqual(['running', 'stopped']);
  });

  it('keeps a pairing that waited briefly', async () => {
    let clock = 0;
    const owner = new MatterSessionOwner();
    const first = deferred<AdapterCommandResponse>();
    owner.register(MatterCommandKind.Commission, async cmd =>
      cmd.correlationId === 'running' ? first.promise : { correlationId: cmd.correlationId, success: true });
    const dispatcher = new LongCommandDispatcher(owner, DEFAULT_LONG_COMMAND_LANES, () => {}, () => clock);
    const wire = new Wire();

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'running'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'next'), wire);
    await tick();
    clock += 1_000;
    first.resolve({ correlationId: 'running', success: true });
    await tick();

    expect(wire.responseFor('next')?.success).toBe(true);
  });

  it('does not let a cancel for a finished command, or one from a lost session, stop a later command', async () => {
    let clock = 0;
    const owner = new MatterSessionOwner();
    const seen: Record<string, boolean> = {};
    owner.register(MatterCommandKind.Commission, (cmd, signal) => {
      seen[cmd.correlationId] = signal.aborted;
      return { correlationId: cmd.correlationId, success: true };
    });
    const dispatcher = new LongCommandDispatcher(owner, DEFAULT_LONG_COMMAND_LANES, () => {}, () => clock);
    const wire = new Wire();

    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'k1', { targetCorrelationId: 'lost' }), wire);
    dispatcher.onTransportEnded();
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'k2', { targetCorrelationId: 'aged' }), wire);
    clock += 61_000;
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'lost'), wire);
    dispatcher.intercept(frame(MatterCommandKind.Commission, 'aged'), wire);
    await tick();

    expect(seen).toEqual({ lost: false, aged: false });
  });

  it('keeps the real cause of a failure that a stop could not have caused', async () => {
    const owner = new MatterSessionOwner();
    let fail!: (error: unknown) => void;
    const controller = {
      commission: () => new Promise((_resolve, reject) => (fail = reject)),
    } as unknown as MatterController;
    owner.register(MatterCommandKind.Commission, createCommissionHandler(() => controller));
    const wire = new Wire();
    const dispatcher = new LongCommandDispatcher(owner);

    dispatcher.intercept(frame(MatterCommandKind.Commission, 'c', { setupPayload: '34970112332', timeoutSeconds: 180 }), wire);
    await tick();
    dispatcher.intercept(frame(MatterControlCommandKind.CancelCommand, 'k', { targetCorrelationId: 'c' }), wire);
    fail(Object.assign(new Error('gate'), { reeveThreadDatasetUnavailable: true }));
    await tick();

    expect(wire.responseFor('c')?.errorCode).toBe('thread_dataset_unavailable');
  });
});

describe('chainInterceptors', () => {
  it('offers a frame to each interceptor until one takes it, and tells all of them the socket ended', () => {
    const offered: string[] = [];
    const ended: string[] = [];
    const make = (name: string, takes: boolean) => ({
      intercept: () => {
        offered.push(name);
        return takes;
      },
      onTransportEnded: () => void ended.push(name),
    });
    const chain = chainInterceptors(make('a', false), make('b', true), make('c', true));

    expect(chain.intercept(frame('x', '1'), new Wire())).toBe(true);
    chain.onTransportEnded?.('closed');

    expect(offered).toEqual(['a', 'b']);
    expect(ended).toEqual(['a', 'b', 'c']);
  });
});
