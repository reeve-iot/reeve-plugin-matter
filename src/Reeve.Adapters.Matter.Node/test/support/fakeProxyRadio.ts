import { BtpSessionHandler, MatterBle } from '@matter/protocol';

import type { ProxySocket } from '../../src/ble/BleProxyLink.js';
import {
  BLE_PROXY_PROTOCOL_VERSION,
  decodeProxyFrame,
  encodeProxyFrame,
  normalizeBleUuid,
  type ProxyErrorReason,
  type ProxyFrame,
  type ProxyRadioState,
  type ProxyReplyResult,
  type ProxyRequest,
} from '../../src/ble/proxyProtocol.js';

const C1 = normalizeBleUuid(MatterBle.C1_CHARACTERISTIC_UUID);
const C2 = normalizeBleUuid(MatterBle.C2_CHARACTERISTIC_UUID);
const C3 = normalizeBleUuid(MatterBle.C3_CHARACTERISTIC_UUID);

export interface FakePeripheral {
  readonly address: string;
  readonly characteristics?: readonly string[];
  readonly attMtu?: number;
  readonly failConnects?: number;
  readonly failDiscovers?: number;
  readonly speaksBtp?: boolean;
  readonly dropsIndicationsUntilSubscribed?: boolean;
}

export interface FakeProxyRadioOptions {
  readonly peripherals?: readonly FakePeripheral[];
  readonly protocolVersion?: number;
  readonly radioState?: ProxyRadioState;
  readonly refuseScan?: string;
}

interface Live {
  readonly spec: FakePeripheral;
  connectAttempts: number;
  discoverAttempts: number;
  connected: boolean;
  subscribed: boolean;
  readonly pending: Uint8Array[];
  btp?: BtpSessionHandler | undefined;
  readonly received: Uint8Array[];
}

export class FakeProxyRadio implements ProxySocket {
  readonly ops: string[] = [];
  closed = false;
  scanning = false;

  readonly #options: FakeProxyRadioOptions;
  readonly #peripherals = new Map<string, Live>();
  #message: ((text: string) => void) | undefined;
  #close: ((reason: string) => void) | undefined;

  constructor(options: FakeProxyRadioOptions = {}) {
    this.#options = options;
    for (const spec of options.peripherals ?? []) {
      this.#peripherals.set(spec.address, {
        spec,
        connectAttempts: 0,
        discoverAttempts: 0,
        connected: false,
        subscribed: false,
        pending: [],
        received: [],
      });
    }
  }

  send(text: string): void {
    if (this.closed) throw new Error('the BLE proxy socket is closed');
    const frame = decodeProxyFrame(text);
    if (frame.kind !== 'request') throw new Error(`the adapter sent a ${frame.kind}, which it never should`);
    this.ops.push(frame.op);
    queueMicrotask(() => void this.#serve(frame));
  }

  onMessage(listener: (text: string) => void): void {
    this.#message = listener;
  }

  onClose(listener: (reason: string) => void): void {
    this.#close = listener;
  }

  close(): void {
    this.closed = true;
  }

  advertise(address: string, options: { discriminator?: number; vendorId?: number; productId?: number; additionalData?: boolean } = {}): void {
    const data = new Uint8Array(8);
    const view = new DataView(data.buffer);
    view.setUint8(0, 0);
    view.setUint16(1, options.discriminator ?? 3840, true);
    view.setUint16(3, options.vendorId ?? 0x117c, true);
    view.setUint16(5, options.productId ?? 0x8001, true);
    view.setUint8(7, options.additionalData === true ? 1 : 0);
    this.#emit({ kind: 'event', event: 'discovered', peripheral: address, serviceData: data });
  }

  dropPeripheral(address: string, reason = '0x3e (Connection Failed to be Established)'): void {
    const live = this.#peripherals.get(address);
    if (live !== undefined) live.connected = false;
    this.#emit({ kind: 'event', event: 'peripheralDisconnected', peripheral: address, reason });
  }

  announceRadio(state: ProxyRadioState): void {
    this.#emit({ kind: 'event', event: 'radioState', state });
  }

  drop(reason = 'proxy host went away'): void {
    this.closed = true;
    this.#close?.(reason);
  }

  matterMessagesAt(address: string): readonly Uint8Array[] {
    return this.#peripherals.get(address)?.received ?? [];
  }

  indicateRaw(address: string, data: Uint8Array): void {
    const live = this.#peripherals.get(address);
    if (live === undefined) throw new Error(`no peripheral at ${address}`);
    this.#notifyC2(live, data);
  }

  async sendFromPeripheral(address: string, message: Uint8Array): Promise<void> {
    const live = this.#peripherals.get(address);
    if (live?.btp === undefined) throw new Error(`no BTP session at ${address}`);
    await live.btp.sendMatterMessage(message);
  }

  async #serve(frame: ProxyRequest): Promise<void> {
    try {
      switch (frame.op) {
        case 'hello':
          return this.#reply(frame.requestId, {
            protocolVersion: this.#options.protocolVersion ?? BLE_PROXY_PROTOCOL_VERSION,
            radioState: this.#options.radioState ?? 'poweredOn',
          });
        case 'scan.start':
          return this.#serveScanStart(frame.requestId);
        case 'scan.stop':
          this.scanning = false;
          return this.#reply(frame.requestId, {});
        case 'connect':
          return this.#serveConnect(frame.requestId, frame.peripheral);
        case 'disconnect':
          return this.#serveDisconnect(frame.requestId, frame.peripheral);
        case 'discover':
          return this.#serveDiscover(frame.requestId, frame.peripheral);
        case 'read':
          return this.#serveRead(frame.requestId, frame.peripheral, frame.characteristic);
        case 'subscribe':
          return this.#serveSubscribe(frame.requestId, frame.peripheral, frame.characteristic);
        case 'unsubscribe':
          this.#connected(frame.peripheral).subscribed = false;
          return this.#reply(frame.requestId, {});
        case 'write':
          return await this.#serveWrite(frame.requestId, frame.peripheral, frame.characteristic, frame.data);
      }
    } catch (error) {
      this.#fail(frame.requestId, String(error), 'failed');
    }
  }

  #serveScanStart(requestId: number): void {
    if (this.#options.refuseScan !== undefined) return this.#fail(requestId, this.#options.refuseScan, 'failed');
    this.scanning = true;
    return this.#reply(requestId, {});
  }

  #serveConnect(requestId: number, peripheral: string): void {
    const live = this.#live(peripheral);
    if (live.connected) {
      return this.#fail(requestId, `${peripheral} is already connected`, 'failed');
    }
    live.connectAttempts++;
    if (live.connectAttempts <= (live.spec.failConnects ?? 0)) {
      return this.#fail(requestId, 'connection failed to be established', 'disconnected');
    }
    live.connected = true;
    return this.#reply(requestId, { attMtu: live.spec.attMtu ?? 247 });
  }

  #serveDisconnect(requestId: number, peripheral: string): void {
    const live = this.#peripherals.get(peripheral);
    if (live !== undefined) {
      live.connected = false;
      live.subscribed = false;
      live.btp = undefined;
    }
    return this.#reply(requestId, {});
  }

  #serveDiscover(requestId: number, peripheral: string): void {
    const live = this.#connected(peripheral);
    live.discoverAttempts++;
    if (live.discoverAttempts <= (live.spec.failDiscovers ?? 0)) {
      return this.#fail(requestId, 'service discovery failed', 'failed');
    }
    return this.#reply(requestId, {
      characteristics: live.spec.characteristics ?? [
        MatterBle.C1_CHARACTERISTIC_UUID,
        MatterBle.C2_CHARACTERISTIC_UUID,
      ],
    });
  }

  #serveRead(requestId: number, peripheral: string, characteristic: string): void {
    this.#connected(peripheral);
    if (normalizeBleUuid(characteristic) !== C3) {
      return this.#fail(requestId, 'not a readable characteristic', 'notFound');
    }
    return this.#reply(requestId, { data: new Uint8Array([0xde, 0xad]) });
  }

  #serveSubscribe(requestId: number, peripheral: string, characteristic: string): void {
    const live = this.#connected(peripheral);
    if (normalizeBleUuid(characteristic) !== C2) {
      return this.#fail(requestId, 'only C2 is subscribable', 'notFound');
    }
    live.subscribed = true;
    this.#reply(requestId, {});
    const held = live.pending.splice(0);
    for (const data of held) this.#notifyC2(live, data);
  }

  async #serveWrite(requestId: number, peripheral: string, characteristic: string, data: Uint8Array): Promise<void> {
    const live = this.#connected(peripheral);
    if (normalizeBleUuid(characteristic) !== C1) {
      return this.#fail(requestId, 'only C1 is writable', 'notFound');
    }
    this.#reply(requestId, {});
    await this.#writeToC1(live, data);
  }

  #notifyC2(live: Live, data: Uint8Array): void {
    if (!live.subscribed) {
      if (live.spec.dropsIndicationsUntilSubscribed !== true) live.pending.push(data);
      return;
    }
    this.#emit({
      kind: 'event',
      event: 'notify',
      peripheral: live.spec.address,
      service: MatterBle.SERVICE_UUID_SHORT,
      characteristic: MatterBle.C2_CHARACTERISTIC_UUID,
      data,
    });
  }

  async #writeToC1(live: Live, data: Uint8Array): Promise<void> {
    if (live.spec.speaksBtp === false) return;
    if (live.btp !== undefined) {
      await live.btp.handleIncomingBleData(data);
      return;
    }
    live.btp = await BtpSessionHandler.createFromHandshakeRequest(
      MatterBle.MAXIMUM_BTP_MTU,
      data,
      async out => {
        this.#notifyC2(live, new Uint8Array(out as Uint8Array));
      },
      async () => {
        this.dropPeripheral(live.spec.address, 'BTP session closed');
      },
      async message => {
        live.received.push(new Uint8Array(message as Uint8Array));
      },
    );
  }

  #live(address: string): Live {
    const live = this.#peripherals.get(address);
    if (live === undefined) throw new Error(`no peripheral ${address}`);
    return live;
  }

  #connected(address: string): Live {
    const live = this.#live(address);
    if (!live.connected) throw new Error(`peripheral ${address} is not connected`);
    return live;
  }

  #reply(requestId: number, result: ProxyReplyResult): void {
    this.#send({ kind: 'reply', requestId, result });
  }

  #fail(requestId: number, message: string, reason: ProxyErrorReason): void {
    this.#send({ kind: 'error', requestId, message, reason });
  }

  #emit(frame: ProxyFrame): void {
    this.#send(frame);
  }

  #send(frame: ProxyFrame): void {
    if (this.closed) return;
    this.#message?.(encodeProxyFrame(frame));
  }
}
