import { BtpSessionHandler, MatterBle } from '@matter/protocol';

import type { ProxyRadio } from '../../src/ble/ProxyRadio.js';
import { normalizeBleUuid, type ProxyRadioState } from '../../src/ble/proxyProtocol.js';

const C1 = normalizeBleUuid(MatterBle.C1_CHARACTERISTIC_UUID);
const C2 = normalizeBleUuid(MatterBle.C2_CHARACTERISTIC_UUID);

interface Peripheral {
  readonly address: string;
  connected: boolean;
  subscribed: boolean;
  readonly pending: Uint8Array[];
  btp?: BtpSessionHandler | undefined;
  readonly received: Uint8Array[];
}

export class FakeGattRadio implements ProxyRadio {
  state: ProxyRadioState = 'poweredOn';
  scanning = false;
  readonly calls: string[] = [];

  readonly #peripherals = new Map<string, Peripheral>();
  #stateChange: ((state: ProxyRadioState) => void) | undefined;
  #discovered: ((peripheral: string, serviceData: Uint8Array) => void) | undefined;
  #disconnected: ((peripheral: string, reason: string) => void) | undefined;
  #notify:
    | ((peripheral: string, service: string, characteristic: string, data: Uint8Array) => void)
    | undefined;

  constructor(addresses: readonly string[]) {
    for (const address of addresses) {
      this.#peripherals.set(address, { address, connected: false, subscribed: false, pending: [], received: [] });
    }
  }

  onStateChange(listener: (state: ProxyRadioState) => void): void {
    this.#stateChange = listener;
  }
  onDiscovered(listener: (peripheral: string, serviceData: Uint8Array) => void): void {
    this.#discovered = listener;
  }
  onDisconnected(listener: (peripheral: string, reason: string) => void): void {
    this.#disconnected = listener;
  }
  onNotify(
    listener: (peripheral: string, service: string, characteristic: string, data: Uint8Array) => void,
  ): void {
    this.#notify = listener;
  }

  async startScanning(): Promise<void> {
    this.calls.push('startScanning');
    this.scanning = true;
    for (const peripheral of this.#peripherals.values()) {
      this.#discovered?.(peripheral.address, advertisement());
    }
  }

  async stopScanning(): Promise<void> {
    this.calls.push('stopScanning');
    this.scanning = false;
  }

  get connectedAddresses(): readonly string[] {
    return [...this.#peripherals.values()].filter(p => p.connected).map(p => p.address);
  }

  async connect(address: string): Promise<number> {
    this.calls.push(`connect ${address}`);
    this.#peripheral(address).connected = true;
    return 247;
  }

  async disconnect(address: string): Promise<void> {
    this.calls.push(`disconnect ${address}`);
    const peripheral = this.#peripherals.get(address);
    if (peripheral === undefined) return;
    peripheral.connected = false;
    peripheral.subscribed = false;
    peripheral.btp = undefined;
  }

  async discover(address: string, _service: string): Promise<readonly string[]> {
    this.calls.push(`discover ${address}`);
    this.#connected(address);
    return [MatterBle.C1_CHARACTERISTIC_UUID, MatterBle.C2_CHARACTERISTIC_UUID];
  }

  async read(address: string, _service: string, _characteristic: string): Promise<Uint8Array> {
    this.#connected(address);
    return new Uint8Array([0xc3]);
  }

  async write(
    address: string,
    _service: string,
    characteristic: string,
    data: Uint8Array,
    _withResponse: boolean,
  ): Promise<void> {
    const peripheral = this.#connected(address);
    if (normalizeBleUuid(characteristic) !== C1) throw new Error('only C1 is writable');
    if (peripheral.btp !== undefined) {
      await peripheral.btp.handleIncomingBleData(data);
      return;
    }
    peripheral.btp = await BtpSessionHandler.createFromHandshakeRequest(
      MatterBle.MAXIMUM_BTP_MTU,
      data,
      async out => {
        this.#notifyC2(peripheral, new Uint8Array(out as Uint8Array));
      },
      async () => {
        this.dropPeripheral(address, 'BTP session closed');
      },
      async message => {
        peripheral.received.push(new Uint8Array(message as Uint8Array));
      },
    );
  }

  async subscribe(address: string, _service: string, characteristic: string): Promise<void> {
    this.calls.push(`subscribe ${address}`);
    if (normalizeBleUuid(characteristic) !== C2) throw new Error('only C2 is subscribable');
    const peripheral = this.#connected(address);
    peripheral.subscribed = true;
    for (const data of peripheral.pending.splice(0)) this.#notifyC2(peripheral, data);
  }

  #notifyC2(peripheral: Peripheral, data: Uint8Array): void {
    if (!peripheral.subscribed) {
      peripheral.pending.push(data);
      return;
    }
    this.#notify?.(peripheral.address, MatterBle.SERVICE_UUID_SHORT, MatterBle.C2_CHARACTERISTIC_UUID, data);
  }

  async unsubscribe(address: string, _service: string, _characteristic: string): Promise<void> {
    this.#connected(address).subscribed = false;
  }

  announceState(state: ProxyRadioState): void {
    this.state = state;
    this.#stateChange?.(state);
  }

  dropPeripheral(address: string, reason = '0x3e'): void {
    const peripheral = this.#peripherals.get(address);
    if (peripheral !== undefined) peripheral.connected = false;
    this.#disconnected?.(address, reason);
  }

  isConnected(address: string): boolean {
    return this.#peripherals.get(address)?.connected === true;
  }

  matterMessagesAt(address: string): readonly Uint8Array[] {
    return this.#peripherals.get(address)?.received ?? [];
  }

  async sendFromPeripheral(address: string, message: Uint8Array): Promise<void> {
    const peripheral = this.#peripherals.get(address);
    if (peripheral?.btp === undefined) throw new Error(`no BTP session at ${address}`);
    await peripheral.btp.sendMatterMessage(message);
  }

  #peripheral(address: string): Peripheral {
    const peripheral = this.#peripherals.get(address);
    if (peripheral === undefined) throw new Error(`no such peripheral ${address}`);
    return peripheral;
  }

  #connected(address: string): Peripheral {
    const peripheral = this.#peripheral(address);
    if (!peripheral.connected) throw new Error(`peripheral ${address} is not connected`);
    return peripheral;
  }
}

function advertisement(discriminator = 3840, vendorId = 0x117c, productId = 0x8001): Uint8Array {
  const data = new Uint8Array(8);
  const view = new DataView(data.buffer);
  view.setUint8(0, 0);
  view.setUint16(1, discriminator, true);
  view.setUint16(3, vendorId, true);
  view.setUint16(5, productId, true);
  view.setUint8(7, 0);
  return data;
}
