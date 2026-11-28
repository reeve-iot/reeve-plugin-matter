import { ChannelType, ControllerBehavior, Environment } from '@matter/main';
import { Ble, type Scanner } from '@matter/main/protocol';
import { afterEach, describe, expect, it } from 'vitest';

import { createControllerNode } from '../../src/matter/controllerNode.js';

import { closeAll, type Closeable } from './teardown.js';

const inertScanner: Scanner = {
  type: ChannelType.BLE,
  findCommissionableDevicesContinuously: async () => [],
  getDiscoveredCommissionableDevices: () => [],
  cancelCommissionableDeviceDiscovery: () => undefined,
  close: async () => undefined,
};

class PeripheralFreeBle extends Ble {
  get peripheralInterface(): never {
    throw new Error('peripheralInterface was touched — bleno would have been loaded here');
  }
  get centralInterface(): never {
    throw new Error('centralInterface was touched before the node went online');
  }
  get scanner(): Scanner {
    return inertScanner;
  }
}

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

async function controllerWithBle(ble: boolean) {
  const path = `/tmp/reeve-matter-test/${process.pid}-${Date.now()}-ble-${ble}`;
  const environment = new Environment('controller-ble-test', Environment.default);
  environment.root.vars.set('storage.path', path);
  environment.vars.set('storage.path', path);
  environment.set(Ble, new PeripheralFreeBle());

  const node = await createControllerNode({
    environment,
    port: 0,
    ble,
    log: () => undefined,
  });
  teardown.push({ what: 'the controller node', close: () => node.close() });
  return node;
}

describe('the controller node splits BLE central from BLE peripheral', () => {
  it('never advertises itself over BLE, even with a Ble service installed', async () => {
    const node = await controllerWithBle(true);
    expect(node.state.network.ble).toBe(false);
    expect(node.state.network.discoveryCapabilities).toMatchObject({ ble: false });
  });

  it('turns the CENTRAL on when an adapter is configured', async () => {
    const node = await controllerWithBle(true);
    expect(node.stateOf(ControllerBehavior).ble).toBe(true);
  });

  it('leaves the central off when no adapter is configured', async () => {
    const node = await controllerWithBle(false);
    expect(node.stateOf(ControllerBehavior).ble).toBe(false);
    expect(node.state.network.ble).toBe(false);
  });

  it('still keeps mDNS discovery on, so BLE is an addition and not a swap', async () => {
    const node = await controllerWithBle(true);
    expect(node.state.network.discoveryCapabilities).toMatchObject({ onIpNetwork: true });
  });
});
