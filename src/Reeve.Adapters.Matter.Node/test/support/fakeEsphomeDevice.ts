import { MatterBle } from '@matter/protocol';

import type { EsphomeSocket } from '../../src/esphome/EsphomeClient.js';
import { MessageType } from '../../src/esphome/messages.js';
import { ProtoReader, ProtoWriter } from '../../src/esphome/protobuf.js';
import { normalizeBleUuid } from '../../src/ble/proxyProtocol.js';
import { FakeGattRadio } from './fakeGattRadio.js';
import { NoiseResponder, type ResponderCipher } from './esphomeNoiseResponder.js';

const SERVICE_HANDLE = 40;
const C1_HANDLE = 41;
const C2_HANDLE = 42;
const CCCD_HANDLE = 43;
const CCCD_UUID = '0000290200001000800000805f9b34fb';

const C1 = normalizeBleUuid(MatterBle.C1_CHARACTERISTIC_UUID);

const AUTHENTICATED_ONLY: ReadonlySet<number> = new Set([
  MessageType.SubscribeBluetoothLEAdvertisementsRequest,
  MessageType.UnsubscribeBluetoothLEAdvertisementsRequest,
  MessageType.SubscribeBluetoothConnectionsFreeRequest,
  MessageType.BluetoothDeviceRequest,
  MessageType.BluetoothGATTGetServicesRequest,
  MessageType.BluetoothGATTReadRequest,
  MessageType.BluetoothGATTWriteRequest,
  MessageType.BluetoothGATTNotifyRequest,
  MessageType.BluetoothGATTWriteDescriptorRequest,
]);

export interface FakeEsphomeDeviceOptions {
  readonly addresses?: readonly string[];
  readonly encryptionKey?: Uint8Array;
  readonly name?: string;
  readonly esphomeVersion?: string;
  readonly failConnects?: number;
  readonly bluetoothProxyFeatureFlags?: number;
  readonly silentOnDeviceInfo?: boolean;
  readonly password?: string;
  readonly apiVersionMinor?: number;
  readonly silentOnConnect?: boolean;
  readonly powered?: boolean;
}

const AUTHENTICATION_REMOVED_MINOR = 14;

export class FakeEsphomeDevice {
  readonly radio: FakeGattRadio;
  readonly calls: string[] = [];

  readonly #options: FakeEsphomeDeviceOptions;
  readonly #dataListeners = new Set<(chunk: Uint8Array) => void>();
  readonly #sentListeners = new Set<(type: number, payload: Uint8Array) => void>();
  readonly #closeListeners = new Set<(reason: string) => void>();
  readonly #incoming: number[] = [];
  #responder: NoiseResponder | undefined;
  #send: ResponderCipher | undefined;
  #receive: ResponderCipher | undefined;
  #stage: 'clientHello' | 'handshake' | 'ready' = 'clientHello';
  #rawAdvertisements = false;
  #authenticated = false;
  #registered = false;
  #closed = false;
  #powered: boolean;
  #connectFailures: number;
  readonly #apiVersionMinor: number;

  constructor(options: FakeEsphomeDeviceOptions = {}) {
    this.#options = options;
    this.#powered = options.powered ?? true;
    this.#connectFailures = options.failConnects ?? 0;
    this.#apiVersionMinor = options.apiVersionMinor ?? 15;
    this.radio = new FakeGattRadio(options.addresses ?? []);
    this.radio.onNotify((address, _service, characteristic, data) => {
      this.#emitMessage(
        MessageType.BluetoothGATTNotifyDataResponse,
        new ProtoWriter()
          .varint(1, addressNumber(address))
          .varint(2, normalizeBleUuid(characteristic) === C1 ? C1_HANDLE : C2_HANDLE)
          .bytes(3, data)
          .finish(),
      );
    });
    this.radio.onDisconnected(address => {
      this.#emitMessage(
        MessageType.BluetoothDeviceConnectionResponse,
        new ProtoWriter().varint(1, addressNumber(address)).varint(2, false).finish(),
      );
    });
    if (options.encryptionKey === undefined) this.#stage = 'ready';
  }

  get socket(): EsphomeSocket {
    return {
      write: bytes => this.#receiveBytes(bytes),
      onData: listener => this.#dataListeners.add(listener),
      onClose: listener => this.#closeListeners.add(listener),
      end: () => this.end('the client closed the connection'),
    };
  }

  readonly dial = async (): Promise<EsphomeSocket> => {
    if (!this.#powered) throw new Error('connect ECONNREFUSED');
    return this.socket;
  };

  powerOn(): void {
    this.#powered = true;
  }

  end(reason = 'the device went away'): void {
    if (this.#closed) return;
    this.#closed = true;
    for (const listener of [...this.#closeListeners]) listener(reason);
  }

  advertise(address: string, options: { discriminator?: number; addressType?: number; serviceData?: Uint8Array } = {}): void {
    const data = options.serviceData ?? matterAdvertisement(options.discriminator ?? 3840);
    const structure = Uint8Array.from([data.length + 3, 0x16, 0xf6, 0xff, ...data]);
    const advertisement = new ProtoWriter()
      .varint(1, addressNumber(address))
      .varint(2, 60)
      .varint(3, options.addressType ?? 1)
      .bytes(4, structure)
      .finish();
    if (!this.#rawAdvertisements) {
      this.#emitMessage(
        MessageType.BluetoothLEAdvertisementResponse,
        new ProtoWriter().varint(1, addressNumber(address)).varint(3, 60).finish(),
      );
      return;
    }
    this.#emitMessage(
      MessageType.BluetoothLERawAdvertisementsResponse,
      new ProtoWriter().bytes(1, advertisement).finish(),
    );
  }

  onSent(listener: (type: number, payload: Uint8Array) => void): void {
    this.#sentListeners.add(listener);
  }

  forceParsedAdvertisements(): void {
    this.#rawAdvertisements = false;
  }

  announceScannerState(state: number): void {
    this.#emitMessage(MessageType.BluetoothScannerStateResponse, new ProtoWriter().varint(1, state).finish());
  }

  #receiveBytes(bytes: Uint8Array): void {
    this.#incoming.push(...bytes);
    for (;;) {
      if (this.#incoming.length < 3) return;
      if (this.#options.encryptionKey === undefined) {
        const reader = new ProtoReader(Uint8Array.from(this.#incoming.slice(1, 21)));
        let length: number;
        let type: number;
        try {
          length = Number(reader.varint());
          type = Number(reader.varint());
        } catch {
          return;
        }
        const start = 1 + reader.position;
        if (this.#incoming.length < start + length) return;
        const payload = Uint8Array.from(this.#incoming.slice(start, start + length));
        this.#incoming.splice(0, start + length);
        this.#message(type, payload);
        continue;
      }
      const length = (this.#incoming[1]! << 8) | this.#incoming[2]!;
      if (this.#incoming.length < 3 + length) return;
      const body = Uint8Array.from(this.#incoming.slice(3, 3 + length));
      this.#incoming.splice(0, 3 + length);
      this.#noise(body);
    }
  }

  #noise(body: Uint8Array): void {
    if (this.#stage === 'clientHello') {
      this.#responder = new NoiseResponder({
        psk: this.#options.encryptionKey!,
        prologue: Uint8Array.from([
          ...new TextEncoder().encode('NoiseAPIInit'),
          (body.length >> 8) & 0xff,
          body.length & 0xff,
          ...body,
        ]),
      });
      const name = new TextEncoder().encode(this.#options.name ?? 'esphome-proxy');
      const mac = new TextEncoder().encode('02:00:00:00:00:01');
      this.#stage = 'handshake';
      this.#writeFrame(Uint8Array.from([0x01, ...name, 0, ...mac, 0]));
      return;
    }
    if (this.#stage === 'handshake') {
      this.#responder!.readMessage(body.subarray(1));
      const answer = Uint8Array.from([0x00, ...this.#responder!.writeMessage(new Uint8Array())]);
      const split = this.#responder!.split();
      this.#send = split.send;
      this.#receive = split.receive;
      this.#stage = 'ready';
      this.#writeFrame(answer);
      return;
    }
    const plaintext = this.#receive!.decrypt(body);
    const view = new DataView(plaintext.buffer, plaintext.byteOffset, plaintext.byteLength);
    this.#message(view.getUint16(0, false), plaintext.subarray(4, 4 + view.getUint16(2, false)));
  }

  #message(type: number, payload: Uint8Array): void {
    for (const listener of this.#sentListeners) listener(type, payload);
    if (AUTHENTICATED_ONLY.has(type) && !this.#authenticated) {
      this.calls.push('unauthenticatedAccess');
      this.end('read ECONNRESET');
      return;
    }
    switch (type) {
      case MessageType.ConnectRequest: {
        if (this.#apiVersionMinor >= AUTHENTICATION_REMOVED_MINOR) {
          this.calls.push('connectIgnored');
          return;
        }
        this.calls.push('connect');
        if (this.#options.silentOnConnect === true) return;
        const invalid = this.#options.password !== undefined && readConnectPassword(payload) !== this.#options.password;
        this.#authenticated = !invalid;
        this.#emitMessage(MessageType.ConnectResponse, new ProtoWriter().varint(1, invalid).finish());
        return;
      }
      case MessageType.HelloRequest:
        this.calls.push('hello');
        if (this.#apiVersionMinor >= AUTHENTICATION_REMOVED_MINOR) this.#authenticated = true;
        this.#emitMessage(
          MessageType.HelloResponse,
          new ProtoWriter()
            .varint(1, 1)
            .varint(2, this.#apiVersionMinor)
            .bytes(3, this.#options.esphomeVersion ?? `${this.#options.name ?? 'esphome-proxy'} (esphome v2026.8.0)`)
            .bytes(4, this.#options.name ?? 'esphome-proxy')
            .finish(),
        );
        return;
      case MessageType.DeviceInfoRequest:
        this.calls.push('deviceInfo');
        if (this.#options.silentOnDeviceInfo === true) return;
        this.#emitMessage(
          MessageType.DeviceInfoResponse,
          new ProtoWriter()
            .bytes(2, this.#options.name ?? 'esphome-proxy')
            .bytes(4, this.#options.esphomeVersion ?? '2026.8.0')
            .varint(15, this.#options.bluetoothProxyFeatureFlags ?? 0b111111)
            .finish(),
        );
        return;
      case MessageType.PingRequest:
        this.#emitMessage(MessageType.PingResponse, new Uint8Array());
        return;
      case MessageType.DisconnectRequest:
        this.calls.push('disconnect');
        this.#emitMessage(MessageType.DisconnectResponse, new Uint8Array());
        return;
      case MessageType.SubscribeBluetoothLEAdvertisementsRequest:
        this.calls.push('subscribeAdvertisements');
        this.#rawAdvertisements = (readSubscriptionFlags(payload) & 0x01) !== 0;
        void this.radio.startScanning();
        return;
      case MessageType.UnsubscribeBluetoothLEAdvertisementsRequest:
        this.calls.push('unsubscribeAdvertisements');
        this.#rawAdvertisements = false;
        void this.radio.stopScanning();
        void this.#freeHeldConnections();
        return;
      case MessageType.SubscribeBluetoothConnectionsFreeRequest:
        this.#emitMessage(
          MessageType.BluetoothConnectionsFreeResponse,
          new ProtoWriter().varint(1, 3).varint(2, 3).finish(),
        );
        return;
      case MessageType.BluetoothDeviceRequest:
        void this.#deviceRequest(payload);
        return;
      case MessageType.BluetoothGATTGetServicesRequest:
        void this.#getServices(payload);
        return;
      case MessageType.BluetoothGATTReadRequest:
        void this.#read(payload);
        return;
      case MessageType.BluetoothGATTWriteRequest:
        void this.#write(payload);
        return;
      case MessageType.BluetoothGATTNotifyRequest:
        void this.#notifyRequest(payload);
        return;
      case MessageType.BluetoothGATTWriteDescriptorRequest:
        void this.#writeDescriptor(payload);
        return;
      default:
        return;
    }
  }

  async #freeHeldConnections(): Promise<void> {
    for (const peripheral of this.radio.connectedAddresses) {
      await this.radio.disconnect(peripheral);
      this.#emitMessage(
        MessageType.BluetoothDeviceConnectionResponse,
        new ProtoWriter().varint(1, addressNumber(peripheral)).varint(2, false).finish(),
      );
    }
  }

  async #deviceRequest(payload: Uint8Array): Promise<void> {
    const fields = readFields(payload);
    const address = fields.get(1) ?? 0n;
    const requestType = Number(fields.get(2) ?? 0n);
    const peripheral = addressString(address);
    if (requestType === 1) {
      this.calls.push(`disconnect ${peripheral}`);
      await this.radio.disconnect(peripheral);
      this.#emitMessage(
        MessageType.BluetoothDeviceConnectionResponse,
        new ProtoWriter().varint(1, address).varint(2, false).finish(),
      );
      return;
    }
    this.calls.push(`connect ${peripheral} type=${requestType} addressType=${fields.get(4) ?? 'unset'}`);
    if (this.#connectFailures > 0) {
      this.#connectFailures--;
      this.#emitMessage(
        MessageType.BluetoothDeviceConnectionResponse,
        new ProtoWriter().varint(1, address).varint(2, false).varint(4, 62).finish(),
      );
      return;
    }
    const mtu = await this.radio.connect(peripheral);
    this.#emitMessage(
      MessageType.BluetoothDeviceConnectionResponse,
      new ProtoWriter().varint(1, address).varint(2, true).varint(3, mtu).finish(),
    );
  }

  async #getServices(payload: Uint8Array): Promise<void> {
    const address = readFields(payload).get(1) ?? 0n;
    const peripheral = addressString(address);
    this.calls.push(`getServices ${peripheral}`);
    const characteristics = await this.radio.discover(peripheral, MatterBle.SERVICE_UUID_SHORT);
    const encoded = characteristics.map(uuid => {
      const isC1 = normalizeBleUuid(uuid) === C1;
      const writer = new ProtoWriter()
        .varint(2, isC1 ? C1_HANDLE : C2_HANDLE)
        .varint(3, isC1 ? 0x08 : 0x20)
        .varint(1, BigInt(`0x${normalizeBleUuid(uuid).slice(0, 16)}`))
        .varint(1, BigInt(`0x${normalizeBleUuid(uuid).slice(16)}`));
      if (!isC1) {
        writer.bytes(
          4,
          new ProtoWriter()
            .varint(2, CCCD_HANDLE)
            .varint(1, BigInt(`0x${CCCD_UUID.slice(0, 16)}`))
            .varint(1, BigInt(`0x${CCCD_UUID.slice(16)}`))
            .finish(),
        );
      }
      return writer.finish();
    });
    const service = new ProtoWriter().varint(2, SERVICE_HANDLE);
    for (const characteristic of encoded) service.bytes(3, characteristic);
    service.varint(4, 0xfff6);
    this.#emitMessage(
      MessageType.BluetoothGATTGetServicesResponse,
      new ProtoWriter().varint(1, address).bytes(2, service.finish()).finish(),
    );
    this.#emitMessage(
      MessageType.BluetoothGATTGetServicesDoneResponse,
      new ProtoWriter().varint(1, address).finish(),
    );
  }

  async #read(payload: Uint8Array): Promise<void> {
    const fields = readFields(payload);
    const address = fields.get(1) ?? 0n;
    const handle = Number(fields.get(2) ?? 0n);
    const data = await this.radio.read(addressString(address), MatterBle.SERVICE_UUID_SHORT, uuidFor(handle));
    this.#emitMessage(
      MessageType.BluetoothGATTReadResponse,
      new ProtoWriter().varint(1, address).varint(2, handle).bytes(3, data).finish(),
    );
  }

  async #write(payload: Uint8Array): Promise<void> {
    const fields = readFields(payload);
    const address = fields.get(1) ?? 0n;
    const handle = Number(fields.get(2) ?? 0n);
    const withResponse = (fields.get(3) ?? 0n) !== 0n;
    const data = bytesField(payload, 4);
    this.calls.push(`write handle=${handle} response=${withResponse} bytes=${data.length}`);
    try {
      await this.radio.write(addressString(address), MatterBle.SERVICE_UUID_SHORT, uuidFor(handle), data, withResponse);
    } catch (error) {
      this.#emitMessage(
        MessageType.BluetoothGATTErrorResponse,
        new ProtoWriter().varint(1, address).varint(2, handle).varint(3, 133).finish(),
      );
      void error;
      return;
    }
    if (!withResponse) return;
    this.#emitMessage(
      MessageType.BluetoothGATTWriteResponse,
      new ProtoWriter().varint(1, address).varint(2, handle).finish(),
    );
  }

  async #writeDescriptor(payload: Uint8Array): Promise<void> {
    const fields = readFields(payload);
    const address = fields.get(1) ?? 0n;
    const handle = Number(fields.get(2) ?? 0n);
    const data = bytesField(payload, 3);
    const value = (data[0] ?? 0) | ((data[1] ?? 0) << 8);
    this.calls.push(`writeDescriptor handle=${handle} value=${value}`);
    const peripheral = addressString(address);
    if (handle === CCCD_HANDLE && this.#registered && value === 0x0002) {
      await this.radio.subscribe(peripheral, MatterBle.SERVICE_UUID_SHORT, uuidFor(C2_HANDLE));
    } else if (handle === CCCD_HANDLE && value === 0) {
      await this.radio.unsubscribe(peripheral, MatterBle.SERVICE_UUID_SHORT, uuidFor(C2_HANDLE));
    }
    this.#emitMessage(
      MessageType.BluetoothGATTWriteResponse,
      new ProtoWriter().varint(1, address).varint(2, handle).finish(),
    );
  }

  async #notifyRequest(payload: Uint8Array): Promise<void> {
    const fields = readFields(payload);
    const address = fields.get(1) ?? 0n;
    const handle = Number(fields.get(2) ?? 0n);
    const enable = (fields.get(3) ?? 0n) !== 0n;
    this.calls.push(`notify handle=${handle} enable=${enable}`);
    this.#registered = enable;
    this.#emitMessage(
      MessageType.BluetoothGATTNotifyResponse,
      new ProtoWriter().varint(1, address).varint(2, handle).finish(),
    );
  }

  #emitMessage(type: number, payload: Uint8Array): void {
    if (this.#closed) return;
    if (this.#options.encryptionKey === undefined) {
      this.#emit(Uint8Array.from([0x00, ...bareVarint(payload.length), ...bareVarint(type), ...payload]));
      return;
    }
    if (this.#send === undefined) return;
    const message = new Uint8Array(4 + payload.length);
    const view = new DataView(message.buffer);
    view.setUint16(0, type, false);
    view.setUint16(2, payload.length, false);
    message.set(payload, 4);
    this.#writeFrame(this.#send.encrypt(message));
  }

  #writeFrame(body: Uint8Array): void {
    this.#emit(Uint8Array.from([0x01, (body.length >> 8) & 0xff, body.length & 0xff, ...body]));
  }

  #emit(bytes: Uint8Array): void {
    for (const listener of [...this.#dataListeners]) listener(bytes);
  }
}

const uuidFor = (handle: number): string =>
  handle === C1_HANDLE ? MatterBle.C1_CHARACTERISTIC_UUID : MatterBle.C2_CHARACTERISTIC_UUID;

const addressNumber = (address: string): bigint => BigInt(`0x${address.replaceAll(':', '')}`);

const addressString = (address: bigint): string =>
  (address.toString(16).padStart(12, '0').match(/../g) ?? []).join(':');

function readFields(payload: Uint8Array): Map<number, bigint> {
  const fields = new Map<number, bigint>();
  const reader = new ProtoReader(payload);
  for (;;) {
    const next = reader.next();
    if (next === undefined) return fields;
    if (next.wire === 0) fields.set(next.field, reader.varint());
    else reader.skip(next.wire);
  }
}

function bytesField(payload: Uint8Array, field: number): Uint8Array {
  const reader = new ProtoReader(payload);
  for (;;) {
    const next = reader.next();
    if (next === undefined) return new Uint8Array();
    if (next.field === field && next.wire === 2) return Uint8Array.from(reader.bytes());
    reader.skip(next.wire);
  }
}

function bareVarint(value: number): number[] {
  const bytes: number[] = [];
  let rest = value;
  while (rest > 0x7f) {
    bytes.push((rest & 0x7f) | 0x80);
    rest >>>= 7;
  }
  bytes.push(rest);
  return bytes;
}

function readConnectPassword(payload: Uint8Array): string {
  const reader = new ProtoReader(payload);
  for (let field = reader.next(); field !== undefined; field = reader.next()) {
    if (field.field === 1 && field.wire === 2) return reader.string();
    reader.skip(field.wire);
  }
  return '';
}

function readSubscriptionFlags(payload: Uint8Array): number {
  const reader = new ProtoReader(payload);
  for (let field = reader.next(); field !== undefined; field = reader.next()) {
    if (field.field === 1 && field.wire === 0) return Number(reader.varint());
    reader.skip(field.wire);
  }
  return 0;
}

function matterAdvertisement(discriminator: number): Uint8Array {
  const data = new Uint8Array(8);
  const view = new DataView(data.buffer);
  view.setUint16(1, discriminator, true);
  view.setUint16(3, 0x117c, true);
  view.setUint16(5, 0x8001, true);
  return data;
}
