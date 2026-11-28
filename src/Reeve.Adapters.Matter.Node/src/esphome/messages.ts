import { ProtoWriter, WIRE_BYTES, eachField } from './protobuf.js';

export const MessageType = {
  HelloRequest: 1,
  HelloResponse: 2,
  ConnectRequest: 3,
  ConnectResponse: 4,
  DisconnectRequest: 5,
  DisconnectResponse: 6,
  PingRequest: 7,
  PingResponse: 8,
  DeviceInfoRequest: 9,
  DeviceInfoResponse: 10,
  SubscribeBluetoothLEAdvertisementsRequest: 66,
  BluetoothDeviceRequest: 68,
  BluetoothDeviceConnectionResponse: 69,
  BluetoothGATTGetServicesRequest: 70,
  BluetoothGATTGetServicesResponse: 71,
  BluetoothGATTGetServicesDoneResponse: 72,
  BluetoothGATTReadRequest: 73,
  BluetoothGATTReadResponse: 74,
  BluetoothGATTWriteRequest: 75,
  BluetoothGATTWriteDescriptorRequest: 77,
  BluetoothGATTNotifyRequest: 78,
  BluetoothGATTNotifyDataResponse: 79,
  SubscribeBluetoothConnectionsFreeRequest: 80,
  BluetoothConnectionsFreeResponse: 81,
  BluetoothGATTErrorResponse: 82,
  BluetoothGATTWriteResponse: 83,
  BluetoothGATTNotifyResponse: 84,
  UnsubscribeBluetoothLEAdvertisementsRequest: 87,
  BluetoothLEAdvertisementResponse: 67,
  BluetoothLERawAdvertisementsResponse: 93,
  BluetoothScannerStateResponse: 126,
} as const;

export const BluetoothDeviceRequestType = {
  Disconnect: 1,
  ConnectWithoutCache: 5,
} as const;

export const ScannerState = {
  Idle: 0,
  Starting: 1,
  Running: 2,
  Failed: 3,
  Stopping: 4,
  Stopped: 5,
} as const;

const SIG_BASE = '-0000-1000-8000-00805f9b34fb';

export function addressToNumber(address: string): bigint {
  const bare = address.replaceAll(':', '').replaceAll('-', '');
  if (!/^[0-9a-fA-F]{12}$/.test(bare)) throw new Error(`"${address}" is not a Bluetooth address`);
  return BigInt(`0x${bare}`);
}

export function addressFromNumber(address: bigint): string {
  const hex = address.toString(16).padStart(12, '0');
  return (hex.match(/../g) ?? []).join(':');
}

export function uuidFromParts(parts: readonly bigint[], shortUuid: number): string {
  if (shortUuid !== 0) return `${shortUuid.toString(16).padStart(8, '0')}${SIG_BASE}`;
  const high = parts[0] ?? 0n;
  const low = parts[1] ?? 0n;
  const hex = ((high << 64n) | low).toString(16).padStart(32, '0');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}


export const encodeHelloRequest = (clientInfo: string, major: number, minor: number): Uint8Array =>
  new ProtoWriter().bytes(1, clientInfo).varint(2, major).varint(3, minor).finish();

export const encodeEmpty = (): Uint8Array => new Uint8Array();

export const encodeConnectRequest = (password: string): Uint8Array => new ProtoWriter().bytes(1, password).finish();

export function decodeConnectResponse(payload: Uint8Array): { readonly invalidPassword: boolean } {
  let invalidPassword = false;
  eachField(payload, (field, _wire, reader) => {
    if (field === 1) {
      invalidPassword = reader.varint() !== 0n;
      return true;
    }
    return false;
  });
  return { invalidPassword };
}

export const encodeSubscribeAdvertisements = (flags: number): Uint8Array => new ProtoWriter().varint(1, flags).finish();

export const encodeBluetoothDeviceRequest = (options: {
  readonly address: bigint;
  readonly requestType: number;
  readonly addressType?: number | undefined;
}): Uint8Array => {
  const writer = new ProtoWriter().varint(1, options.address).varint(2, options.requestType);
  if (options.addressType !== undefined) {
    writer.varint(3, true).varint(4, options.addressType);
  }
  return writer.finish();
};

export const encodeWriteDescriptor = (address: bigint, handle: number, data: Uint8Array): Uint8Array =>
  new ProtoWriter().varint(1, address).varint(2, handle).bytes(3, data).finish();

export const encodeAddressOnly = (address: bigint): Uint8Array => new ProtoWriter().varint(1, address).finish();

export const encodeGattReadRequest = (address: bigint, handle: number): Uint8Array =>
  new ProtoWriter().varint(1, address).varint(2, handle).finish();

export const encodeGattWriteRequest = (
  address: bigint,
  handle: number,
  withResponse: boolean,
  data: Uint8Array,
): Uint8Array =>
  new ProtoWriter().varint(1, address).varint(2, handle).varint(3, withResponse).bytes(4, data).finish();

export const encodeGattNotifyRequest = (address: bigint, handle: number, enable: boolean): Uint8Array =>
  new ProtoWriter().varint(1, address).varint(2, handle).varint(3, enable).finish();


export interface HelloResponse {
  readonly apiVersionMajor: number;
  readonly apiVersionMinor: number;
  readonly serverInfo: string;
  readonly name: string;
}

export function decodeHelloResponse(payload: Uint8Array): HelloResponse {
  let apiVersionMajor = 0;
  let apiVersionMinor = 0;
  let serverInfo = '';
  let name = '';
  eachField(payload, (field, _wire, reader) => {
    switch (field) {
      case 1:
        apiVersionMajor = reader.uint32();
        return true;
      case 2:
        apiVersionMinor = reader.uint32();
        return true;
      case 3:
        serverInfo = reader.string();
        return true;
      case 4:
        name = reader.string();
        return true;
      default:
        return false;
    }
  });
  return { apiVersionMajor, apiVersionMinor, serverInfo, name };
}

export interface DeviceInfoResponse {
  readonly name: string;
  readonly esphomeVersion: string;
  readonly bluetoothProxyFeatureFlags: number;
}

export function decodeDeviceInfoResponse(payload: Uint8Array): DeviceInfoResponse {
  let name = '';
  let esphomeVersion = '';
  let bluetoothProxyFeatureFlags = 0;
  eachField(payload, (field, _wire, reader) => {
    switch (field) {
      case 2:
        name = reader.string();
        return true;
      case 4:
        esphomeVersion = reader.string();
        return true;
      case 15:
        bluetoothProxyFeatureFlags = reader.uint32();
        return true;
      default:
        return false;
    }
  });
  return { name, esphomeVersion, bluetoothProxyFeatureFlags };
}

export const BluetoothProxySubscriptionFlag = {
  RawAdvertisements: 1 << 0,
} as const;

export const BluetoothProxyFeature = {
  PassiveScan: 1 << 0,
  ActiveConnections: 1 << 1,
  RemoteCaching: 1 << 2,
  Pairing: 1 << 3,
  CacheClearing: 1 << 4,
  RawAdvertisements: 1 << 5,
  StateAndMode: 1 << 6,
  ConnectionParamsSetting: 1 << 7,
} as const;

const FEATURE_NAMES: readonly (readonly [number, string])[] = [
  [BluetoothProxyFeature.PassiveScan, 'PASSIVE_SCAN'],
  [BluetoothProxyFeature.ActiveConnections, 'ACTIVE_CONNECTIONS'],
  [BluetoothProxyFeature.RemoteCaching, 'REMOTE_CACHING'],
  [BluetoothProxyFeature.Pairing, 'PAIRING'],
  [BluetoothProxyFeature.CacheClearing, 'CACHE_CLEARING'],
  [BluetoothProxyFeature.RawAdvertisements, 'RAW_ADVERTISEMENTS'],
  [BluetoothProxyFeature.StateAndMode, 'STATE_AND_MODE'],
  [BluetoothProxyFeature.ConnectionParamsSetting, 'CONNECTION_PARAMS_SETTING'],
];

export function describeBluetoothProxyFeatures(flags: number): string[] {
  const named = FEATURE_NAMES.filter(([bit]) => (flags & bit) !== 0).map(([, name]) => name);
  const known = FEATURE_NAMES.reduce((all, [bit]) => all | bit, 0);
  const unknown: string[] = [];
  for (let bit = 0; bit < 32; bit++) {
    if ((flags & ~known & (1 << bit)) !== 0) unknown.push(`bit${bit}`);
  }
  return [...named, ...unknown];
}

export interface RawAdvertisement {
  readonly address: bigint;
  readonly addressType: number;
  readonly data: Uint8Array;
}

export function decodeRawAdvertisements(payload: Uint8Array): readonly RawAdvertisement[] {
  const advertisements: RawAdvertisement[] = [];
  eachField(payload, (field, wire, reader) => {
    if (field !== 1 || wire !== WIRE_BYTES) return false;
    advertisements.push(decodeRawAdvertisement(reader.bytes()));
    return true;
  });
  return advertisements;
}

function decodeRawAdvertisement(payload: Uint8Array): RawAdvertisement {
  let address = 0n;
  let addressType = 0;
  let data = new Uint8Array();
  eachField(payload, (field, _wire, reader) => {
    switch (field) {
      case 1:
        address = reader.varint();
        return true;
      case 3:
        addressType = reader.uint32();
        return true;
      case 4:
        data = Uint8Array.from(reader.bytes());
        return true;
      default:
        return false;
    }
  });
  return { address, addressType, data };
}

export interface DeviceConnectionResponse {
  readonly address: bigint;
  readonly connected: boolean;
  readonly mtu: number;
  readonly error: number;
}

export function decodeDeviceConnectionResponse(payload: Uint8Array): DeviceConnectionResponse {
  let address = 0n;
  let connected = false;
  let mtu = 0;
  let error = 0;
  eachField(payload, (field, _wire, reader) => {
    switch (field) {
      case 1:
        address = reader.varint();
        return true;
      case 2:
        connected = reader.bool();
        return true;
      case 3:
        mtu = reader.uint32();
        return true;
      case 4:
        error = reader.int32();
        return true;
      default:
        return false;
    }
  });
  return { address, connected, mtu, error };
}

export interface GattDescriptor {
  readonly uuid: string;
  readonly handle: number;
}

export interface GattCharacteristic {
  readonly uuid: string;
  readonly handle: number;
  readonly properties: number;
  readonly descriptors: readonly GattDescriptor[];
}

export interface GattService {
  readonly uuid: string;
  readonly handle: number;
  readonly characteristics: readonly GattCharacteristic[];
}

export interface GattServicesResponse {
  readonly address: bigint;
  readonly services: readonly GattService[];
}

export function decodeGattServicesResponse(payload: Uint8Array): GattServicesResponse {
  let address = 0n;
  const services: GattService[] = [];
  eachField(payload, (field, wire, reader) => {
    if (field === 1) {
      address = reader.varint();
      return true;
    }
    if (field === 2 && wire === WIRE_BYTES) {
      services.push(decodeService(reader.bytes()));
      return true;
    }
    return false;
  });
  return { address, services };
}

function decodeService(payload: Uint8Array): GattService {
  const parts: bigint[] = [];
  let handle = 0;
  let shortUuid = 0;
  const characteristics: GattCharacteristic[] = [];
  eachField(payload, (field, wire, reader) => {
    switch (field) {
      case 1:
        reader.packedUint64(wire, parts);
        return true;
      case 2:
        handle = reader.uint32();
        return true;
      case 3:
        characteristics.push(decodeCharacteristic(reader.bytes()));
        return true;
      case 4:
        shortUuid = reader.uint32();
        return true;
      default:
        return false;
    }
  });
  return { uuid: uuidFromParts(parts, shortUuid), handle, characteristics };
}

function decodeDescriptor(payload: Uint8Array): GattDescriptor {
  const parts: bigint[] = [];
  let handle = 0;
  let shortUuid = 0;
  eachField(payload, (field, wire, reader) => {
    if (field === 1) {
      reader.packedUint64(wire, parts);
      return true;
    }
    if (field === 2) {
      handle = reader.uint32();
      return true;
    }
    if (field === 3) {
      shortUuid = reader.uint32();
      return true;
    }
    return false;
  });
  return { uuid: uuidFromParts(parts, shortUuid), handle };
}

function decodeCharacteristic(payload: Uint8Array): GattCharacteristic {
  const parts: bigint[] = [];
  const descriptors: GattDescriptor[] = [];
  let handle = 0;
  let properties = 0;
  let shortUuid = 0;
  eachField(payload, (field, wire, reader) => {
    switch (field) {
      case 1:
        reader.packedUint64(wire, parts);
        return true;
      case 2:
        handle = reader.uint32();
        return true;
      case 3:
        properties = reader.uint32();
        return true;
      case 4:
        if (wire !== WIRE_BYTES) return false;
        descriptors.push(decodeDescriptor(reader.bytes()));
        return true;
      case 5:
        shortUuid = reader.uint32();
        return true;
      default:
        return false;
    }
  });
  return { uuid: uuidFromParts(parts, shortUuid), handle, properties, descriptors };
}

export interface GattDataResponse {
  readonly address: bigint;
  readonly handle: number;
  readonly data: Uint8Array;
}

export function decodeGattDataResponse(payload: Uint8Array): GattDataResponse {
  let address = 0n;
  let handle = 0;
  let data = new Uint8Array();
  eachField(payload, (field, _wire, reader) => {
    switch (field) {
      case 1:
        address = reader.varint();
        return true;
      case 2:
        handle = reader.uint32();
        return true;
      case 3:
        data = Uint8Array.from(reader.bytes());
        return true;
      default:
        return false;
    }
  });
  return { address, handle, data };
}

export interface GattErrorResponse {
  readonly address: bigint;
  readonly handle: number;
  readonly error: number;
}

export function decodeGattErrorResponse(payload: Uint8Array): GattErrorResponse {
  let address = 0n;
  let handle = 0;
  let error = 0;
  eachField(payload, (field, _wire, reader) => {
    switch (field) {
      case 1:
        address = reader.varint();
        return true;
      case 2:
        handle = reader.uint32();
        return true;
      case 3:
        error = reader.int32();
        return true;
      default:
        return false;
    }
  });
  return { address, handle, error };
}

export function decodeAddressAndHandle(payload: Uint8Array): { readonly address: bigint; readonly handle: number } {
  const { address, handle } = decodeGattDataResponse(payload);
  return { address, handle };
}

export function decodeAddressOnly(payload: Uint8Array): bigint {
  let address = 0n;
  eachField(payload, (field, _wire, reader) => {
    if (field !== 1) return false;
    address = reader.varint();
    return true;
  });
  return address;
}

export function decodeScannerState(payload: Uint8Array): number {
  let state = ScannerState.Idle as number;
  eachField(payload, (field, _wire, reader) => {
    if (field !== 1) return false;
    state = reader.uint32();
    return true;
  });
  return state;
}

export function decodeConnectionsFree(payload: Uint8Array): { readonly free: number; readonly limit: number } {
  let free = 0;
  let limit = 0;
  eachField(payload, (field, _wire, reader) => {
    if (field === 1) {
      free = reader.uint32();
      return true;
    }
    if (field === 2) {
      limit = reader.uint32();
      return true;
    }
    return false;
  });
  return { free, limit };
}
