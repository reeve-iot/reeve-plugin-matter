export const BLE_PROXY_PROTOCOL_VERSION = 1;

export type ProxyErrorReason =
  | 'disconnected'
  | 'notFound'
  | 'unsupported'
  | 'failed';

const ERROR_REASONS: readonly ProxyErrorReason[] = ['disconnected', 'notFound', 'unsupported', 'failed'];

export type ProxyRadioState = 'poweredOn' | 'poweredOff' | 'resetting' | 'unauthorized' | 'unsupported' | 'unknown';

const RADIO_STATES: readonly ProxyRadioState[] = [
  'poweredOn',
  'poweredOff',
  'resetting',
  'unauthorized',
  'unsupported',
  'unknown',
];

export type ProxyRequest =
  | { readonly kind: 'request'; readonly requestId: number; readonly op: 'hello'; readonly protocolVersion: number }
  | { readonly kind: 'request'; readonly requestId: number; readonly op: 'scan.start' }
  | { readonly kind: 'request'; readonly requestId: number; readonly op: 'scan.stop' }
  | { readonly kind: 'request'; readonly requestId: number; readonly op: 'connect'; readonly peripheral: string }
  | { readonly kind: 'request'; readonly requestId: number; readonly op: 'disconnect'; readonly peripheral: string }
  | {
      readonly kind: 'request';
      readonly requestId: number;
      readonly op: 'discover';
      readonly peripheral: string;
      readonly service: string;
    }
  | {
      readonly kind: 'request';
      readonly requestId: number;
      readonly op: 'read' | 'subscribe' | 'unsubscribe';
      readonly peripheral: string;
      readonly service: string;
      readonly characteristic: string;
    }
  | {
      readonly kind: 'request';
      readonly requestId: number;
      readonly op: 'write';
      readonly peripheral: string;
      readonly service: string;
      readonly characteristic: string;
      readonly data: Uint8Array;
      readonly withResponse: boolean;
    };

export interface ProxyReplyResult {
  readonly protocolVersion?: number;
  readonly radioState?: ProxyRadioState;
  readonly attMtu?: number;
  readonly characteristics?: readonly string[];
  readonly data?: Uint8Array;
}

export type ProxyFrame =
  | ProxyRequest
  | { readonly kind: 'reply'; readonly requestId: number; readonly result: ProxyReplyResult }
  | {
      readonly kind: 'error';
      readonly requestId: number;
      readonly message: string;
      readonly reason: ProxyErrorReason;
    }
  | { readonly kind: 'event'; readonly event: 'discovered'; readonly peripheral: string; readonly serviceData: Uint8Array }
  | {
      readonly kind: 'event';
      readonly event: 'notify';
      readonly peripheral: string;
      readonly service: string;
      readonly characteristic: string;
      readonly data: Uint8Array;
    }
  | {
      readonly kind: 'event';
      readonly event: 'peripheralDisconnected';
      readonly peripheral: string;
      readonly reason: string;
    }
  | { readonly kind: 'event'; readonly event: 'radioState'; readonly state: ProxyRadioState };

export class BleProxyProtocolError extends Error {}

const SIG_BASE_SUFFIX = '00001000800000805f9b34fb';

export function normalizeBleUuid(uuid: string): string {
  const bare = uuid.replaceAll('-', '').toLowerCase();
  if (bare.length === 4) return `0000${bare}${SIG_BASE_SUFFIX}`;
  if (bare.length === 8) return `${bare}${SIG_BASE_SUFFIX}`;
  return bare;
}

export function encodeProxyFrame(frame: ProxyFrame): string {
  switch (frame.kind) {
    case 'request':
      return JSON.stringify(encodeRequest(frame));
    case 'reply':
      return JSON.stringify({ requestId: frame.requestId, result: encodeResult(frame.result) });
    case 'error':
      return JSON.stringify({ requestId: frame.requestId, error: frame.message, reason: frame.reason });
    case 'event':
      return JSON.stringify(encodeEvent(frame));
  }
}

function encodeRequest(frame: ProxyRequest): Record<string, unknown> {
  const head = { requestId: frame.requestId, op: frame.op };
  switch (frame.op) {
    case 'hello':
      return { ...head, protocolVersion: frame.protocolVersion };
    case 'scan.start':
    case 'scan.stop':
      return head;
    case 'connect':
    case 'disconnect':
      return { ...head, peripheral: frame.peripheral };
    case 'discover':
      return { ...head, peripheral: frame.peripheral, service: frame.service };
    case 'read':
    case 'subscribe':
    case 'unsubscribe':
      return { ...head, peripheral: frame.peripheral, service: frame.service, characteristic: frame.characteristic };
    case 'write':
      return {
        ...head,
        peripheral: frame.peripheral,
        service: frame.service,
        characteristic: frame.characteristic,
        data: toBase64(frame.data),
        withResponse: frame.withResponse,
      };
  }
}

function encodeResult(result: ProxyReplyResult): Record<string, unknown> {
  if (result.protocolVersion !== undefined) {
    return { protocolVersion: result.protocolVersion, radioState: result.radioState };
  }
  if (result.attMtu !== undefined) return { attMtu: result.attMtu };
  if (result.characteristics !== undefined) return { characteristics: [...result.characteristics] };
  if (result.data !== undefined) return { data: toBase64(result.data) };
  return {};
}

function encodeEvent(frame: Extract<ProxyFrame, { kind: 'event' }>): Record<string, unknown> {
  switch (frame.event) {
    case 'discovered':
      return { event: frame.event, peripheral: frame.peripheral, serviceData: toBase64(frame.serviceData) };
    case 'notify':
      return {
        event: frame.event,
        peripheral: frame.peripheral,
        service: frame.service,
        characteristic: frame.characteristic,
        data: toBase64(frame.data),
      };
    case 'peripheralDisconnected':
      return { event: frame.event, peripheral: frame.peripheral, reason: frame.reason };
    case 'radioState':
      return { event: frame.event, state: frame.state };
  }
}

export function decodeProxyFrame(wire: string): ProxyFrame {
  let parsed: unknown;
  try {
    parsed = JSON.parse(wire);
  } catch (error) {
    throw new BleProxyProtocolError(`BLE proxy frame is not JSON: ${String(error)}`);
  }
  if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) {
    throw new BleProxyProtocolError('BLE proxy frame is not an object');
  }
  const frame = parsed as Record<string, unknown>;

  if ('event' in frame) return decodeEvent(frame);
  if ('op' in frame) return decodeRequest(frame);
  if ('error' in frame) {
    return {
      kind: 'error',
      requestId: requestId(frame),
      message: text(frame, 'error'),
      reason: member(frame, 'reason', ERROR_REASONS),
    };
  }
  if ('result' in frame) {
    return { kind: 'reply', requestId: requestId(frame), result: decodeResult(frame.result) };
  }
  throw new BleProxyProtocolError('BLE proxy frame is neither a request, a reply, an error nor an event');
}

function decodeRequest(frame: Record<string, unknown>): ProxyRequest {
  const op = frame.op;
  const id = requestId(frame);
  switch (op) {
    case 'hello':
      return { kind: 'request', requestId: id, op, protocolVersion: wholeNumber(frame, 'protocolVersion') };
    case 'scan.start':
    case 'scan.stop':
      return { kind: 'request', requestId: id, op };
    case 'connect':
    case 'disconnect':
      return { kind: 'request', requestId: id, op, peripheral: text(frame, 'peripheral') };
    case 'discover':
      return {
        kind: 'request',
        requestId: id,
        op,
        peripheral: text(frame, 'peripheral'),
        service: text(frame, 'service'),
      };
    case 'read':
    case 'subscribe':
    case 'unsubscribe':
      return {
        kind: 'request',
        requestId: id,
        op,
        peripheral: text(frame, 'peripheral'),
        service: text(frame, 'service'),
        characteristic: text(frame, 'characteristic'),
      };
    case 'write':
      return {
        kind: 'request',
        requestId: id,
        op,
        peripheral: text(frame, 'peripheral'),
        service: text(frame, 'service'),
        characteristic: text(frame, 'characteristic'),
        data: bytes(frame, 'data'),
        withResponse: flag(frame, 'withResponse'),
      };
    default:
      throw new BleProxyProtocolError(`BLE proxy op is not one this build knows: ${JSON.stringify(op)}`);
  }
}

function decodeResult(raw: unknown): ProxyReplyResult {
  if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
    throw new BleProxyProtocolError('BLE proxy reply result is not an object');
  }
  const result = raw as Record<string, unknown>;
  const carried = ['protocolVersion', 'attMtu', 'characteristics', 'data'].filter(key => key in result);
  if (carried.length > 1) {
    throw new BleProxyProtocolError(`BLE proxy reply carries more than one result: ${carried.join(', ')}`);
  }
  const [only] = carried;
  switch (only) {
    case 'protocolVersion':
      return {
        protocolVersion: wholeNumber(result, 'protocolVersion'),
        radioState: member(result, 'radioState', RADIO_STATES),
      };
    case 'attMtu':
      return { attMtu: wholeNumber(result, 'attMtu') };
    case 'characteristics':
      return { characteristics: textList(result, 'characteristics') };
    case 'data':
      return { data: bytes(result, 'data') };
    default:
      return {};
  }
}

function decodeEvent(frame: Record<string, unknown>): ProxyFrame {
  const event = frame.event;
  switch (event) {
    case 'discovered':
      return { kind: 'event', event, peripheral: text(frame, 'peripheral'), serviceData: bytes(frame, 'serviceData') };
    case 'notify':
      return {
        kind: 'event',
        event,
        peripheral: text(frame, 'peripheral'),
        service: text(frame, 'service'),
        characteristic: text(frame, 'characteristic'),
        data: bytes(frame, 'data'),
      };
    case 'peripheralDisconnected':
      return { kind: 'event', event, peripheral: text(frame, 'peripheral'), reason: text(frame, 'reason') };
    case 'radioState':
      return { kind: 'event', event, state: member(frame, 'state', RADIO_STATES) };
    default:
      throw new BleProxyProtocolError(`BLE proxy event is not one this build knows: ${JSON.stringify(event)}`);
  }
}

function requestId(frame: Record<string, unknown>): number {
  return wholeNumber(frame, 'requestId');
}

function wholeNumber(frame: Record<string, unknown>, field: string): number {
  const value = frame[field];
  if (typeof value !== 'number' || !Number.isInteger(value) || value < 0) {
    throw new BleProxyProtocolError(`BLE proxy frame field ${field} is not a whole non-negative number`);
  }
  return value;
}

function text(frame: Record<string, unknown>, field: string): string {
  const value = frame[field];
  if (typeof value !== 'string' || value.length === 0) {
    throw new BleProxyProtocolError(`BLE proxy frame field ${field} is not a non-empty string`);
  }
  return value;
}

function textList(frame: Record<string, unknown>, field: string): readonly string[] {
  const value = frame[field];
  if (!Array.isArray(value) || value.some(entry => typeof entry !== 'string' || entry.length === 0)) {
    throw new BleProxyProtocolError(`BLE proxy frame field ${field} is not a list of non-empty strings`);
  }
  return value as string[];
}

function flag(frame: Record<string, unknown>, field: string): boolean {
  const value = frame[field];
  if (typeof value !== 'boolean') {
    throw new BleProxyProtocolError(`BLE proxy frame field ${field} is not a boolean`);
  }
  return value;
}

function member<T extends string>(frame: Record<string, unknown>, field: string, allowed: readonly T[]): T {
  const value = frame[field];
  if (typeof value !== 'string' || !allowed.includes(value as T)) {
    throw new BleProxyProtocolError(
      `BLE proxy frame field ${field} is not one of ${allowed.join(', ')}: ${JSON.stringify(value)}`,
    );
  }
  return value as T;
}

const BASE64 = /^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$/;

function bytes(frame: Record<string, unknown>, field: string): Uint8Array {
  const value = frame[field];
  if (typeof value !== 'string' || !BASE64.test(value)) {
    throw new BleProxyProtocolError(`BLE proxy frame field ${field} is not base64`);
  }
  return new Uint8Array(Buffer.from(value, 'base64'));
}

function toBase64(data: Uint8Array): string {
  return Buffer.from(data.buffer, data.byteOffset, data.byteLength).toString('base64');
}
