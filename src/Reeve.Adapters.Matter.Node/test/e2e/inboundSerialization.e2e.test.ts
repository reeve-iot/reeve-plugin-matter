import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { BootstrapEnvVars, loadConfig } from '../../src/config.js';
import { run, type RunHandle } from '../../src/main.js';
import { MatterCommandKind, MatterControlCommandKind } from '../../src/protocol/matterSessionFrames.js';
import { MockGateway } from './MockGateway.js';

let gateway: MockGateway;
let handle: RunHandle | undefined;

beforeEach(async () => {
  gateway = await MockGateway.start();
});

afterEach(async () => {
  await handle?.stop();
  handle = undefined;
  await gateway.stop();
});

const LOOP_KIND = MatterCommandKind.ClusterWrite;

describe('inbound command serialization', () => {
  it('a slow handler DELAYS a following command — the receive loop awaits the owner inline', async () => {
    handle = run(
      loadConfig({
        [BootstrapEnvVars.GatewayUrl]: gateway.url('inst-c'),
        [BootstrapEnvVars.WorkloadToken]: 'rwt_c',
        [BootstrapEnvVars.InstanceId]: 'inst-c',
        [BootstrapEnvVars.AppVersion]: '0.0.1',
        [BootstrapEnvVars.SpecHash]: 'h',
        Matter__HealthIntervalMs: '600000',
        Matter__ControllerPort: '0',
      }),
    );
    await gateway.waitFor('the handshake', () => gateway.snapshots.length > 0);

    let releaseSlow: () => void = () => {};
    const slowStarted = new Promise<void>(resolveStarted => {
      handle!.owner.register(LOOP_KIND, async cmd => {
        resolveStarted();
        await new Promise<void>(resolve => (releaseSlow = resolve));
        return { correlationId: cmd.correlationId, success: true };
      });
    });
    handle.owner.register(MatterCommandKind.ClusterRead, cmd => ({
      correlationId: cmd.correlationId,
      success: true,
    }));

    gateway.sendCommand({ commandKind: LOOP_KIND, correlationId: 'slow' });
    await slowStarted;
    gateway.sendCommand({ commandKind: MatterCommandKind.ClusterRead, correlationId: 'fast' });

    await new Promise(resolve => setTimeout(resolve, 500));
    expect(
      gateway.commandResponses.some(r => r.correlationId === 'fast'),
      'the fast command was answered while a slow handler was in flight — the inbound plane is NOT ' +
        'serialized. That is good news, but it invalidates this test and the constraint ' +
        'it documents: re-read WorkloadSessionClient.receiveLoop and update both.',
    ).toBe(false);

    releaseSlow();

    await gateway.waitFor('both responses once the slow handler completes', () =>
      ['slow', 'fast'].every(id => gateway.commandResponses.some(r => r.correlationId === id)),
    );
    const order = gateway.commandResponses.map(r => r.correlationId);
    expect(order.indexOf('slow')).toBeLessThan(order.indexOf('fast'));
  });

  it('heartbeats keep flowing while a handler blocks — only inbound processing is serialized', async () => {
    gateway.heartbeatSeconds = 1;
    handle = run(
      loadConfig({
        [BootstrapEnvVars.GatewayUrl]: gateway.url('inst-h'),
        [BootstrapEnvVars.WorkloadToken]: 'rwt_h',
        [BootstrapEnvVars.InstanceId]: 'inst-h',
        [BootstrapEnvVars.AppVersion]: '0.0.1',
        [BootstrapEnvVars.SpecHash]: 'h',
        Matter__HealthIntervalMs: '600000',
        Matter__ControllerPort: '0',
      }),
    );
    await gateway.waitFor('the handshake', () => gateway.snapshots.length > 0);

    let release: () => void = () => {};
    const started = new Promise<void>(resolveStarted => {
      handle!.owner.register(LOOP_KIND, async cmd => {
        resolveStarted();
        await new Promise<void>(resolve => (release = resolve));
        return { correlationId: cmd.correlationId, success: true };
      });
    });

    const heartbeatsBefore = gateway.framesOfType('heartbeat').length;
    gateway.sendCommand({ commandKind: LOOP_KIND, correlationId: 'blocking' });
    await started;

    await gateway.waitFor(
      'a heartbeat while the handler is blocked',
      () => gateway.framesOfType('heartbeat').length > heartbeatsBefore,
      6000,
    );

    release();
    await gateway.waitFor('the blocked response', () =>
      gateway.commandResponses.some(r => r.correlationId === 'blocking'),
    );
  });
});

describe('long commands run in lanes beside the receive loop', () => {
  async function boot(instance: string): Promise<void> {
    handle = run(
      loadConfig({
        [BootstrapEnvVars.GatewayUrl]: gateway.url(instance),
        [BootstrapEnvVars.WorkloadToken]: 'rwt_l',
        [BootstrapEnvVars.InstanceId]: instance,
        [BootstrapEnvVars.AppVersion]: '0.0.1',
        [BootstrapEnvVars.SpecHash]: 'h',
        Matter__HealthIntervalMs: '600000',
        Matter__ControllerPort: '0',
      }),
    );
    await gateway.waitFor('the handshake', () => gateway.snapshots.length > 0);
  }

  function registerPairingUntilStopped(): Promise<void> {
    return new Promise<void>(resolveStarted => {
      handle!.owner.register(MatterCommandKind.Commission, async (cmd, signal) => {
        resolveStarted();
        await new Promise<void>(resolve => signal.addEventListener('abort', () => resolve(), { once: true }));
        return { correlationId: cmd.correlationId, success: false, errorCode: 'canceled' };
      });
    });
  }

  const answered = (id: string): boolean => gateway.commandResponses.some(r => r.correlationId === id);

  it('answers a read while a pairing is still running, and stops the pairing on cancel', async () => {
    await boot('inst-lane');
    const started = registerPairingUntilStopped();
    handle!.owner.register(MatterCommandKind.ClusterRead, cmd => ({ correlationId: cmd.correlationId, success: true }));

    gateway.sendCommand({ commandKind: MatterCommandKind.Commission, correlationId: 'pairing' });
    await started;
    gateway.sendCommand({ commandKind: MatterCommandKind.ClusterRead, correlationId: 'read' });
    await gateway.waitFor('the read, while the pairing runs', () => answered('read'));
    expect(answered('pairing')).toBe(false);

    gateway.sendCommand({
      commandKind: MatterControlCommandKind.CancelCommand,
      correlationId: 'cancel',
      payloadJson: JSON.stringify({ correlationId: 'cancel', targetCorrelationId: 'pairing' }),
    });
    await gateway.waitFor('the stopped pairing', () => answered('pairing'));
    expect(gateway.commandResponses.find(r => r.correlationId === 'pairing')?.errorCode).toBe('canceled');
    expect(gateway.commandResponses.find(r => r.correlationId === 'cancel')?.success).toBe(true);
  });

  it('stops a running pairing before it resets the fabric', async () => {
    await boot('inst-reset');
    const started = registerPairingUntilStopped();
    handle!.owner.register(MatterCommandKind.FabricReset, cmd => ({ correlationId: cmd.correlationId, success: true }));

    gateway.sendCommand({ commandKind: MatterCommandKind.Commission, correlationId: 'pairing' });
    await started;
    gateway.sendCommand({ commandKind: MatterCommandKind.FabricReset, correlationId: 'reset' });
    await gateway.waitFor('the reset', () => answered('reset'));

    const order = gateway.commandResponses.map(r => r.correlationId);
    expect(order.indexOf('pairing'), 'the pairing is over before the reset answers').toBeGreaterThanOrEqual(0);
    expect(order.indexOf('pairing')).toBeLessThan(order.indexOf('reset'));
  });
});
