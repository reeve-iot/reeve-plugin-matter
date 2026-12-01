import { MatterBle } from '@matter/protocol';

import type { LogSink } from '../matter/environment.js';
import { EsphomeError, type EsphomeClient } from '../esphome/EsphomeClient.js';
import type { ApiFrame } from '../esphome/frames.js';
import {
  BluetoothDeviceRequestType,
  BluetoothProxySubscriptionFlag,
  MessageType,
  ScannerState,
  addressFromNumber,
  addressToNumber,
  decodeAddressAndHandle,
  decodeAddressOnly,
  decodeConnectionsFree,
  encodeWriteDescriptor,
  type GattCharacteristic,
  decodeDeviceConnectionResponse,
  decodeGattDataResponse,
  decodeGattErrorResponse,
  decodeGattServicesResponse,
  decodeRawAdvertisements,
  decodeScannerState,
  encodeAddressOnly,
  encodeBluetoothDeviceRequest,
  encodeEmpty,
  encodeGattNotifyRequest,
  encodeGattReadRequest,
  encodeGattWriteRequest,
  encodeSubscribeAdvertisements,
  type GattService,
} from '../esphome/messages.js';
import { BLE_CONNECT_TIMEOUT_MS, RadioDisconnectedError, type ProxyRadio } from './ProxyRadio.js';
import { normalizeBleUuid, type ProxyRadioState } from './proxyProtocol.js';
import { rememberRecent } from './recentAddresses.js';

const CCCD_UUID = normalizeBleUuid('00002902-0000-1000-8000-00805f9b34fb');
const CHARACTERISTIC_INDICATE = 0x20;


const AD_SERVICE_DATA_16 = 0x16;
const MATTER_ADVERTISEMENT_BYTES = 8;

const GATT_TIMEOUT_MS = 20_000;
const DISCOVERY_TIMEOUT_MS = 30_000;

export interface EsphomeProxyRadioOptions {
  readonly client: EsphomeClient;
  readonly log: LogSink;
  readonly connectTimeoutMs?: number;
  readonly gattTimeoutMs?: number;
}

interface Held {
  services: readonly GattService[];
}

export class EsphomeProxyRadio implements ProxyRadio {
  readonly #client: EsphomeClient;
  readonly #log: LogSink;
  readonly #connectTimeoutMs: number;
  readonly #gattTimeoutMs: number;
  readonly #addressTypes = new Map<string, number>();
  #scanAdvertisements = 0;
  #scanMatterAdvertisements = 0;
  #announcedFirstAdvertisement = false;
  #announcedParsedAdvertisement = false;
  readonly #held = new Map<string, Held>();
  #unsubscribeWhenIdle = false;
  #state: ProxyRadioState = 'unknown';
  #stateChange: ((state: ProxyRadioState) => void) | undefined;
  #discovered: ((peripheral: string, serviceData: Uint8Array) => void) | undefined;
  #disconnected: ((peripheral: string, reason: string) => void) | undefined;
  #notify:
    | ((peripheral: string, service: string, characteristic: string, data: Uint8Array) => void)
    | undefined;

  constructor(options: EsphomeProxyRadioOptions) {
    this.#client = options.client;
    this.#log = options.log;
    this.#connectTimeoutMs = options.connectTimeoutMs ?? BLE_CONNECT_TIMEOUT_MS;
    this.#gattTimeoutMs = options.gattTimeoutMs ?? GATT_TIMEOUT_MS;
    this.#client.onFrame(frame => this.#handle(frame));
    this.#client.onClosed(reason => this.#clientEnded(reason));
  }

  get state(): ProxyRadioState {
    return this.#state;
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
    this.#unsubscribeWhenIdle = false;
    this.#scanAdvertisements = 0;
    this.#scanMatterAdvertisements = 0;
    this.#announcedFirstAdvertisement = false;
    this.#log('info', 'BLE scan requested — subscribed to raw advertisements', {
      hint: 'a "BLE scan stopped" line follows with what the board actually sent',
    });
    this.#client.send(
      MessageType.SubscribeBluetoothLEAdvertisementsRequest,
      encodeSubscribeAdvertisements(BluetoothProxySubscriptionFlag.RawAdvertisements),
    );
    this.#client.send(MessageType.SubscribeBluetoothConnectionsFreeRequest, encodeEmpty());
  }

  async stopScanning(): Promise<void> {
    this.#log('info', 'BLE scan stopped', {
      advertisements: this.#scanAdvertisements,
      matterAdvertisements: this.#scanMatterAdvertisements,
      reading:
        this.#scanAdvertisements === 0
          ? 'the board sent nothing — either its scanner is not running or it never got the subscription'
          : this.#scanMatterAdvertisements === 0
            ? 'the board is scanning and reaching us, but nothing advertised a Matter service'
            : 'Matter advertisements reached this adapter — anything lost past here is ours',
    });
    if (this.#client.closed) return;
    if (this.#held.size > 0) {
      this.#unsubscribeWhenIdle = true;
      return;
    }
    this.#client.send(MessageType.UnsubscribeBluetoothLEAdvertisementsRequest, encodeEmpty());
  }

  #releaseScanSubscription(): void {
    if (!this.#unsubscribeWhenIdle || this.#held.size > 0 || this.#client.closed) return;
    this.#unsubscribeWhenIdle = false;
    this.#client.send(MessageType.UnsubscribeBluetoothLEAdvertisementsRequest, encodeEmpty());
  }

  async connect(peripheral: string): Promise<number> {
    const address = addressToNumber(peripheral);
    if (this.#addressTypes.get(peripheral) === undefined) {
      this.#log('warn', 'connecting without a known BLE address type — assuming public, which is often wrong', {
        peripheral,
        hint: 'this radio has heard no advertisement from it, so the type could not be learned',
      });
    }
    const answered = this.#client.expect(
      frame => {
        if (frame.type !== MessageType.BluetoothDeviceConnectionResponse) return undefined;
        const response = decodeDeviceConnectionResponse(frame.payload);
        return response.address === address ? response : undefined;
      },
      { timeoutMs: this.#connectTimeoutMs, what: `a BLE connection to ${peripheral} through the ESPHome proxy` },
    );
    this.#client.send(
      MessageType.BluetoothDeviceRequest,
      encodeBluetoothDeviceRequest({
        address,
        requestType: BluetoothDeviceRequestType.ConnectWithoutCache,
        addressType: this.#addressTypes.get(peripheral),
      }),
    );

    const response = await answered;
    if (!response.connected) {
      throw new EsphomeError(
        `the ESPHome proxy could not connect to ${peripheral}` +
          (response.error === 0 ? '' : ` (ESP-IDF error ${response.error})`),
      );
    }
    this.#held.set(peripheral, { services: [] });
    this.#log('info', 'BLE connection open through the proxy', { peripheral, mtu: response.mtu });
    return response.mtu;
  }

  async disconnect(peripheral: string): Promise<void> {
    this.#held.delete(peripheral);
    if (this.#client.closed) return;
    this.#client.send(
      MessageType.BluetoothDeviceRequest,
      encodeBluetoothDeviceRequest({
        address: addressToNumber(peripheral),
        requestType: BluetoothDeviceRequestType.Disconnect,
      }),
    );
    this.#releaseScanSubscription();
  }

  async discover(peripheral: string, service: string): Promise<readonly string[]> {
    const address = addressToNumber(peripheral);
    const services: GattService[] = [];
    const collecting = this.#client.onFrame(frame => {
      if (frame.type !== MessageType.BluetoothGATTGetServicesResponse) return;
      const batch = decodeGattServicesResponse(frame.payload);
      if (batch.address === address) services.push(...batch.services);
    });
    const done = this.#client.expect(
      frame =>
        frame.type === MessageType.BluetoothGATTGetServicesDoneResponse &&
        decodeAddressOnly(frame.payload) === address
          ? true
          : undefined,
      { timeoutMs: DISCOVERY_TIMEOUT_MS, what: `GATT discovery of ${peripheral} through the ESPHome proxy` },
    );
    this.#client.send(MessageType.BluetoothGATTGetServicesRequest, encodeAddressOnly(address));

    try {
      await done;
    } finally {
      collecting();
    }

    const held = this.#held.get(peripheral);
    if (held !== undefined) this.#held.set(peripheral, { ...held, services });

    const wanted = normalizeBleUuid(service);
    const found = services.find(entry => normalizeBleUuid(entry.uuid) === wanted);
    this.#log('info', 'GATT discovery complete', {
      peripheral,
      serviceFound: found !== undefined,
      characteristics: (found?.characteristics ?? []).map(c => ({
        uuid: c.uuid,
        properties: c.properties,
        descriptors: c.descriptors.length,
      })),
    });
    return (found?.characteristics ?? []).map(characteristic => characteristic.uuid);
  }

  async read(peripheral: string, service: string, characteristic: string): Promise<Uint8Array> {
    const { address, handle } = this.#locate(peripheral, service, characteristic, 'read');
    const answered = this.#gattAnswer(
      address,
      handle,
      MessageType.BluetoothGATTReadResponse,
      `a GATT read of ${characteristic} on ${peripheral}`,
    );
    this.#client.send(MessageType.BluetoothGATTReadRequest, encodeGattReadRequest(address, handle));
    return decodeGattDataResponse((await answered).payload).data;
  }

  async write(
    peripheral: string,
    service: string,
    characteristic: string,
    data: Uint8Array,
    withResponse: boolean,
  ): Promise<void> {
    const { address, handle } = this.#locate(peripheral, service, characteristic, 'write');
    const answered = withResponse
      ? this.#gattAnswer(
          address,
          handle,
          MessageType.BluetoothGATTWriteResponse,
          `a GATT write to ${characteristic} on ${peripheral}`,
        )
      : undefined;
    this.#client.send(
      MessageType.BluetoothGATTWriteRequest,
      encodeGattWriteRequest(address, handle, withResponse, data),
    );
    await answered;
  }

  async subscribe(peripheral: string, service: string, characteristic: string): Promise<void> {
    await this.#notifyRequest(peripheral, service, characteristic, true);
  }

  async unsubscribe(peripheral: string, service: string, characteristic: string): Promise<void> {
    if (this.#client.closed) return;
    await this.#notifyRequest(peripheral, service, characteristic, false);
  }

  async #notifyRequest(peripheral: string, service: string, characteristic: string, enable: boolean): Promise<void> {
    const { address, handle } = this.#locate(peripheral, service, characteristic, enable ? 'subscribe to' : 'unsubscribe from');
    const answered = this.#gattAnswer(
      address,
      handle,
      MessageType.BluetoothGATTNotifyResponse,
      `${enable ? 'subscribing to' : 'unsubscribing from'} ${characteristic} on ${peripheral}`,
    );
    this.#client.send(MessageType.BluetoothGATTNotifyRequest, encodeGattNotifyRequest(address, handle, enable));
    await answered;
    await this.#writeCccd(peripheral, service, characteristic, address, enable);
  }

  async #writeCccd(
    peripheral: string,
    service: string,
    characteristic: string,
    address: bigint,
    enable: boolean,
  ): Promise<void> {
    const found = this.#findCharacteristic(peripheral, service, characteristic);
    const cccd = found?.descriptors.find(d => normalizeBleUuid(d.uuid) === CCCD_UUID);
    if (found === undefined || cccd === undefined) {
      this.#log('warn', 'no client configuration descriptor on a characteristic being subscribed to', {
        peripheral,
        characteristic,
        hint: 'the ESPHome proxy does not write it either, so this subscription will deliver nothing',
      });
      return;
    }
    const value = !enable ? 0 : (found.properties & CHARACTERISTIC_INDICATE) !== 0 ? 2 : 1;
    const answered = this.#gattAnswer(
      address,
      cccd.handle,
      MessageType.BluetoothGATTWriteResponse,
      `writing the client configuration descriptor of ${characteristic} on ${peripheral}`,
    );
    this.#client.send(
      MessageType.BluetoothGATTWriteDescriptorRequest,
      encodeWriteDescriptor(address, cccd.handle, Uint8Array.from([value & 0xff, value >> 8])),
    );
    await answered;
    this.#log('info', 'client configuration descriptor written', {
      peripheral,
      characteristic,
      handle: cccd.handle,
      value,
      properties: found.properties,
    });
  }

  #findCharacteristic(peripheral: string, service: string, characteristic: string): GattCharacteristic | undefined {
    const wantedService = normalizeBleUuid(service);
    const wanted = normalizeBleUuid(characteristic);
    for (const entry of this.#held.get(peripheral)?.services ?? []) {
      if (normalizeBleUuid(entry.uuid) !== wantedService) continue;
      const found = entry.characteristics.find(c => normalizeBleUuid(c.uuid) === wanted);
      if (found !== undefined) return found;
    }
    return undefined;
  }

  #gattAnswer(address: bigint, handle: number, successType: number, what: string): Promise<ApiFrame> {
    return this.#client
      .expect(
        frame => {
          if (frame.type === successType) {
            const answer = decodeAddressAndHandle(frame.payload);
            return answer.address === address && answer.handle === handle ? { ok: frame } : undefined;
          }
          if (frame.type === MessageType.BluetoothGATTErrorResponse) {
            const failure = decodeGattErrorResponse(frame.payload);
            return failure.address === address && failure.handle === handle ? { failure } : undefined;
          }
          return undefined;
        },
        { timeoutMs: this.#gattTimeoutMs, what },
      )
      .then(result => {
        if ('ok' in result) return result.ok;
        throw new RadioDisconnectedError(
          `${what} was refused by the ESPHome proxy with ESP-IDF error ${result.failure.error}`,
        );
      });
  }

  #locate(
    peripheral: string,
    service: string,
    characteristic: string,
    doing: string,
  ): { readonly address: bigint; readonly handle: number } {
    const held = this.#held.get(peripheral);
    if (held === undefined) {
      throw new RadioDisconnectedError(`cannot ${doing} ${characteristic}: ${peripheral} is not connected`);
    }
    const wantedService = normalizeBleUuid(service);
    const wantedCharacteristic = normalizeBleUuid(characteristic);
    for (const entry of held.services) {
      if (normalizeBleUuid(entry.uuid) !== wantedService) continue;
      for (const found of entry.characteristics) {
        if (normalizeBleUuid(found.uuid) === wantedCharacteristic) {
          return { address: addressToNumber(peripheral), handle: found.handle };
        }
      }
    }
    throw new EsphomeError(
      `cannot ${doing} ${characteristic} on ${peripheral}: it was not in what GATT discovery reported`,
    );
  }

  #handle(frame: ApiFrame): void {
    switch (frame.type) {
      case MessageType.BluetoothLERawAdvertisementsResponse:
        this.#advertisements(frame);
        return;
      case MessageType.BluetoothLEAdvertisementResponse:
        this.#parsedAdvertisement();
        return;
      case MessageType.BluetoothGATTNotifyDataResponse:
        this.#notification(frame);
        return;
      case MessageType.BluetoothDeviceConnectionResponse:
        this.#connectionChanged(frame);
        return;
      case MessageType.BluetoothScannerStateResponse:
        this.#scannerState(frame);
        return;
      case MessageType.BluetoothConnectionsFreeResponse:
        this.#connectionBudget(frame);
        return;
      default:
        return;
    }
  }

  #advertisements(frame: ApiFrame): void {
    for (const advertisement of decodeRawAdvertisements(frame.payload)) {
      this.#scanAdvertisements++;
      if (!this.#announcedFirstAdvertisement) {
        this.#announcedFirstAdvertisement = true;
        this.#log('info', 'first BLE advertisement from the board this scan — the radio is hearing traffic', {});
      }
      const serviceData = matterServiceData(advertisement.data);
      if (serviceData === undefined) continue;
      this.#scanMatterAdvertisements++;
      const peripheral = addressFromNumber(advertisement.address);
      rememberRecent(this.#addressTypes, peripheral, advertisement.addressType);
      this.#discovered?.(peripheral, serviceData);
    }
  }

  #parsedAdvertisement(): void {
    if (this.#announcedParsedAdvertisement) return;
    this.#announcedParsedAdvertisement = true;
    this.#log('warn', 'the board is sending parsed BLE advertisements, which Matter discovery cannot read', {
      hint: 'the raw-advertisement subscription did not take effect — discovery will find nothing',
    });
  }

  #notification(frame: ApiFrame): void {
    const { address, handle, data } = decodeGattDataResponse(frame.payload);
    const peripheral = addressFromNumber(address);
    const held = this.#held.get(peripheral);
    if (held === undefined) return;
    for (const service of held.services) {
      for (const characteristic of service.characteristics) {
        if (characteristic.handle !== handle) continue;
        this.#notify?.(peripheral, service.uuid, characteristic.uuid, data);
        return;
      }
    }
    this.#log('warn', 'an ESPHome notification arrived for a handle discovery never reported', {
      peripheral,
      handle,
    });
  }

  #connectionChanged(frame: ApiFrame): void {
    const response = decodeDeviceConnectionResponse(frame.payload);
    if (response.connected) return;
    const peripheral = addressFromNumber(response.address);
    if (!this.#held.delete(peripheral)) return;
    this.#releaseScanSubscription();
    this.#disconnected?.(
      peripheral,
      response.error === 0 ? 'the peripheral disconnected' : `ESP-IDF error ${response.error}`,
    );
  }

  #connectionBudget(frame: ApiFrame): void {
    const { free, limit } = decodeConnectionsFree(frame.payload);
    this.#log(free === 0 ? 'warn' : 'info', 'the ESPHome proxy reported its connection budget', { free, limit });
  }

  #scannerState(frame: ApiFrame): void {
    const state = decodeScannerState(frame.payload);
    const mapped: ProxyRadioState =
      state === ScannerState.Running || state === ScannerState.Starting
        ? 'poweredOn'
        : state === ScannerState.Failed
          ? 'unsupported'
          : 'poweredOff';
    if (mapped === this.#state) return;
    this.#state = mapped;
    this.#stateChange?.(mapped);
  }

  #clientEnded(reason: string): void {
    const held = [...this.#held.keys()];
    this.#held.clear();
    this.#log('warn', 'the ESPHome connection ended — the radio is gone until it is re-established', {
      sessions: held.length,
      reason,
    });
    for (const peripheral of held) this.#disconnected?.(peripheral, `the ESPHome connection ended: ${reason}`);
  }
}

export function matterServiceData(advertisement: Uint8Array): Uint8Array | undefined {
  let at = 0;
  while (at < advertisement.length) {
    const length = advertisement[at]!;
    if (length === 0) return undefined;
    if (at + length > advertisement.length - 1) return undefined;
    const type = advertisement[at + 1];
    const payload = advertisement.subarray(at + 2, at + 1 + length);
    at += 1 + length;
    if (type !== AD_SERVICE_DATA_16 || payload.length < 2) continue;
    const uuid = ((payload[1]! << 8) | payload[0]!).toString(16).padStart(4, '0');
    if (!MatterBle.isServiceUuid(uuid)) continue;
    const serviceData = payload.subarray(2);
    return serviceData.length === MATTER_ADVERTISEMENT_BYTES ? Uint8Array.from(serviceData) : undefined;
  }
  return undefined;
}
