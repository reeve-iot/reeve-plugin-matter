import { describe, expect, it } from 'vitest';
import { MatterBle } from '@matter/protocol';

import { normalizeBleUuid } from '../src/ble/proxyProtocol.js';
import {
  BluetoothDeviceRequestType,
  addressFromNumber,
  addressToNumber,
  decodeDeviceConnectionResponse,
  decodeGattDataResponse,
  decodeGattServicesResponse,
  decodeHelloResponse,
  decodeRawAdvertisements,
  encodeBluetoothDeviceRequest,
  encodeGattWriteRequest,
  uuidFromParts,
} from '../src/esphome/messages.js';
import { ProtoWriter } from '../src/esphome/protobuf.js';

const toHex = (value: Uint8Array): string => Buffer.from(value).toString('hex');

describe('UUIDs, which are where an ESP32 and a Matter device disagree', () => {
  it('finds the Matter service when the firmware sends it as a short UUID', () => {
    const fromFirmware = uuidFromParts([], 0xfff6);

    expect(fromFirmware).toBe('0000fff6-0000-1000-8000-00805f9b34fb');
    expect(normalizeBleUuid(fromFirmware)).toBe(normalizeBleUuid(MatterBle.SERVICE_UUID_SHORT));
  });

  it('joins a 128-bit UUID with the high half first', () => {
    const c1 = uuidFromParts([0x18ee2ef5263d4559n, 0x959f4f9c429f9d11n], 0);

    expect(c1).toBe('18ee2ef5-263d-4559-959f-4f9c429f9d11');
    expect(normalizeBleUuid(c1)).toBe(normalizeBleUuid(MatterBle.C1_CHARACTERISTIC_UUID));
  });

  it('treats a missing half as zero rather than as an error', () => {
    expect(uuidFromParts([], 0)).toBe('00000000-0000-0000-0000-000000000000');
  });
});

describe('addresses', () => {
  it('crosses to a uint64 and back', () => {
    expect(addressToNumber('aa:bb:cc:dd:ee:ff')).toBe(0xaabbccddeeffn);
    expect(addressFromNumber(0xaabbccddeeffn)).toBe('aa:bb:cc:dd:ee:ff');
    expect(addressFromNumber(0x00bbccddeeffn)).toBe('00:bb:cc:dd:ee:ff');
  });

  it('refuses something that is not an address', () => {
    expect(() => addressToNumber('balcony button')).toThrow(/not a Bluetooth address/);
  });
});

describe('connecting', () => {
  it('asks for the V3 request type, because V1 was removed from the firmware', () => {
    const encoded = encodeBluetoothDeviceRequest({
      address: 0x01n,
      requestType: BluetoothDeviceRequestType.ConnectWithoutCache,
    });

    expect(toHex(encoded)).toBe('08011005');
  });

  it('carries a public address type, which proto3 would otherwise drop', () => {
    const encoded = encodeBluetoothDeviceRequest({
      address: 0x01n,
      requestType: BluetoothDeviceRequestType.ConnectWithoutCache,
      addressType: 0,
    });

    expect(toHex(encoded)).toBe('080110051801');
  });

  it('reads back the negotiated MTU and the error the firmware reported', () => {
    const payload = new ProtoWriter().varint(1, 0xaabbccddeeffn).varint(2, true).varint(3, 247).finish();

    expect(decodeDeviceConnectionResponse(payload)).toEqual({
      address: 0xaabbccddeeffn,
      connected: true,
      mtu: 247,
      error: 0,
    });
  });
});

describe('GATT', () => {
  it('reads a service with its characteristics out of one nested message', () => {
    const characteristic = new ProtoWriter().varint(2, 40).varint(3, 0x08).varint(5, 0x18ee).finish();
    const service = new ProtoWriter().varint(2, 39).bytes(3, characteristic).varint(4, 0xfff6).finish();
    const payload = new ProtoWriter().varint(1, 0x01n).bytes(2, service).finish();

    expect(decodeGattServicesResponse(payload)).toEqual({
      address: 0x01n,
      services: [
        {
          uuid: '0000fff6-0000-1000-8000-00805f9b34fb',
          handle: 39,
          characteristics: [
            { uuid: '000018ee-0000-1000-8000-00805f9b34fb', handle: 40, properties: 0x08, descriptors: [] },
          ],
        },
      ],
    });
  });

  it('keeps the descriptor list, because the client configuration one has to be written by hand', () => {
    const cccd = new ProtoWriter().varint(2, 43).varint(3, 0x2902).finish();
    const characteristic = new ProtoWriter().varint(2, 42).varint(3, 0x20).bytes(4, cccd).varint(5, 0x18ee).finish();
    const service = new ProtoWriter().varint(2, 39).bytes(3, characteristic).varint(4, 0xfff6).finish();
    const payload = new ProtoWriter().varint(1, 0x01n).bytes(2, service).finish();

    const decoded = decodeGattServicesResponse(payload);
    expect(decoded.services[0]?.characteristics[0]?.descriptors).toEqual([
      { uuid: '00002902-0000-1000-8000-00805f9b34fb', handle: 43 },
    ]);
  });

  it('writes a write request with the response flag the schema actually has', () => {
    expect(toHex(encodeGattWriteRequest(0x01n, 40, true, Uint8Array.from([9, 9])))).toBe('08011028180122020909');
  });

  it('reads a notification’s bytes', () => {
    const payload = new ProtoWriter().varint(1, 0x01n).varint(2, 40).bytes(3, Uint8Array.from([0x65, 0x6c])).finish();

    expect(decodeGattDataResponse(payload)).toEqual({ address: 0x01n, handle: 40, data: Uint8Array.from([0x65, 0x6c]) });
  });
});

describe('advertisements', () => {
  it('reads a batch of raw advertisements, keeping the address type with each', () => {
    const first = new ProtoWriter().varint(1, 0x01n).varint(2, 60).varint(3, 1).bytes(4, Uint8Array.from([2, 1, 6])).finish();
    const second = new ProtoWriter().varint(1, 0x02n).bytes(4, Uint8Array.from([3])).finish();
    const payload = new ProtoWriter().bytes(1, first).bytes(1, second).finish();

    expect(decodeRawAdvertisements(payload)).toEqual([
      { address: 0x01n, addressType: 1, data: Uint8Array.from([2, 1, 6]) },
      { address: 0x02n, addressType: 0, data: Uint8Array.from([3]) },
    ]);
  });
});

describe('forward compatibility', () => {
  it('reads a message that carries fields from a later firmware', () => {
    const payload = new ProtoWriter()
      .varint(1, 1)
      .varint(2, 15)
      .bytes(3, '2026.8.0')
      .bytes(4, 'esphome-proxy')
      .bytes(99, 'a field that does not exist yet')
      .finish();

    expect(decodeHelloResponse(payload)).toEqual({
      apiVersionMajor: 1,
      apiVersionMinor: 15,
      serverInfo: '2026.8.0',
      name: 'esphome-proxy',
    });
  });
});
