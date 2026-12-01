import {
  ChannelType,
  ServerAddress,
  type Bytes,
  type Channel,
  type Transport,
} from '@matter/general';
import {
  Ble,
  BleChannel,
  BleDisconnectedError,
  BleError,
  BleScanner,
  BtpCodec,
  BtpSessionHandler,
  MatterBle,
  type BlePeripheral,
  type BlePeripheralInterface,
  type BleScannerClient,
  type Scanner,
} from '@matter/protocol';

import type { LogSink } from '../matter/environment.js';
import { RadioDisconnectedError, type ProxyRadio } from './ProxyRadio.js';
import { normalizeBleUuid } from './proxyProtocol.js';
import { radioFaultHint, type RadioTransport } from './radioFault.js';
import { rememberRecent } from './recentAddresses.js';

const MATTER_SERVICE = MatterBle.SERVICE_UUID_SHORT;
const C1_WRITE = MatterBle.C1_CHARACTERISTIC_UUID;
const C2_SUBSCRIBE = MatterBle.C2_CHARACTERISTIC_UUID;
const C3_ADDITIONAL_DATA = MatterBle.C3_CHARACTERISTIC_UUID;

const HANDSHAKE_TIMEOUT_MS = Number(MatterBle.BTP_CONN_RSP_TIMEOUT);

const OPEN_ATTEMPTS = 3;

const RETRY_DELAY_MS = 3_000;

export interface ReeveBleProxyOptions {
  readonly radio: ProxyRadio;
  readonly log: LogSink;
  readonly transport?: RadioTransport;
  readonly handshakeTimeoutMs?: number;
  readonly retryDelayMs?: number;
}

export class ReeveBleProxy extends Ble {
  readonly #options: ReeveBleProxyOptions;
  #scanner: BleScanner | undefined;
  #central: ProxyBleCentralInterface | undefined;

  constructor(options: ReeveBleProxyOptions) {
    super();
    this.#options = options;
  }

  async stopScanning(): Promise<void> {
    await this.#options.radio.stopScanning();
  }

  get peripheralInterface(): BlePeripheralInterface {
    throw new BleError(
      'the Reeve BLE proxy is a central only — this adapter commissions devices and never advertises as one',
    );
  }

  get scanner(): Scanner {
    if (this.#scanner === undefined) {
      this.#scanner = new BleScanner(new ProxyBleScannerClient(this.#options.radio, this.#options.log, this.#options.transport ?? 'hci'));
    }
    return this.#scanner;
  }

  get centralInterface(): Transport {
    if (this.#central === undefined) {
      this.#central = new ProxyBleCentralInterface(this.#options, this.scanner as BleScanner);
    }
    return this.#central;
  }
}

class ProxyBleScannerClient implements BleScannerClient {
  #callback: ((peripheral: BlePeripheral, data: Bytes) => void) | undefined;
  readonly #seen = new Map<string, Bytes>();

  #refusalLogged = false;

  constructor(
    private readonly radio: ProxyRadio,
    private readonly log: LogSink,
    private readonly transport: RadioTransport,
  ) {
    this.radio.onDiscovered((peripheral, serviceData) => {
      rememberRecent(this.#seen, peripheral, serviceData);
      this.#callback?.({ address: peripheral }, serviceData);
    });
    this.radio.onStateChange(state => {
      if (state === 'poweredOn') this.#refusalLogged = false;
      const routine = this.transport === 'esphome' && (state === 'unknown' || state === 'poweredOff');
      this.log(state === 'poweredOn' || routine ? 'info' : 'warn', `the BLE radio is ${state}`, {
        state,
        ...(state === 'poweredOn' ? {} : { cause: radioFaultHint(state, this.transport) }),
      });
    });
  }

  setDiscoveryCallback(callback: (peripheral: BlePeripheral, data: Bytes) => void): void {
    this.#callback = callback;
    for (const [address, serviceData] of this.#seen) callback({ address }, serviceData);
  }

  async startScanning(): Promise<void> {
    try {
      await this.radio.startScanning();
      this.#refusalLogged = false;
    } catch (error) {
      if (this.#refusalLogged) return;
      this.#refusalLogged = true;
      const redialling = error instanceof RadioDisconnectedError;
      this.log(redialling ? 'warn' : 'error', 'the BLE scan could not be started, so Bluetooth finds nothing in this discovery', {
        state: this.radio.state,
        cause:
          redialling
            ? 'the radio is not connected; it is being redialled and the scan resumes when it answers'
            : radioFaultHint(this.radio.state, this.transport),
        error: String(error),
      });
    }
  }

  async stopScanning(): Promise<void> {
    await this.radio.stopScanning();
  }
}

class ProxyBleCentralInterface implements Transport {
  readonly #radio: ProxyRadio;
  readonly #log: LogSink;
  readonly #scanner: BleScanner;
  readonly #handshakeTimeoutMs: number;
  readonly #retryDelayMs: number;
  readonly #channels = new Map<string, ProxyBleChannel>();
  #onMatterMessage: ((socket: Channel<Bytes>, data: Bytes) => void) | undefined;
  #closed = false;

  constructor(options: ReeveBleProxyOptions, scanner: BleScanner) {
    this.#radio = options.radio;
    this.#log = options.log;
    this.#scanner = scanner;
    this.#handshakeTimeoutMs = options.handshakeTimeoutMs ?? HANDSHAKE_TIMEOUT_MS;
    this.#retryDelayMs = options.retryDelayMs ?? RETRY_DELAY_MS;
    this.#radio.onNotify((peripheral, _service, characteristic, data) => {
      this.#channels.get(peripheral)?.receive(characteristic, data);
    });
    this.#radio.onDisconnected((peripheral, reason) => {
      const channel = this.#channels.get(peripheral);
      if (channel === undefined) return;
      this.#channels.delete(peripheral);
      this.#log('info', 'a BLE peripheral disconnected', { peripheral, reason });
      channel.peripheralGone();
    });
  }

  supports(type: ChannelType): boolean {
    return type === ChannelType.BLE;
  }

  onData(listener: (socket: Channel<Bytes>, data: Bytes) => void): Transport.Listener {
    this.#onMatterMessage = listener;
    return { close: async () => await this.close() };
  }

  async openChannel(address: ServerAddress): Promise<Channel<Bytes>> {
    if (this.#closed) throw new BleError('the BLE proxy transport is closed');
    if (!ServerAddress.isBle(address)) throw new BleError('the BLE proxy was handed an address that is not BLE');
    const onMatterMessage = this.#onMatterMessage;
    if (onMatterMessage === undefined) {
      throw new BleError('the BLE proxy transport has no listener yet, so a channel would drop every message');
    }

    const { peripheralAddress } = address;
    if (this.#channels.has(peripheralAddress)) {
      throw new BleError(`already connected to ${peripheralAddress} over the BLE proxy`);
    }
    const { hasAdditionalAdvertisementData } = this.#scanner.getDiscoveredDevice(peripheralAddress);

    let lastError: unknown;
    for (let attempt = 1; attempt <= OPEN_ATTEMPTS; attempt++) {
      try {
        return await this.#open(peripheralAddress, hasAdditionalAdvertisementData, onMatterMessage);
      } catch (error) {
        lastError = error;
        this.#log('warn', 'a BLE proxy connection attempt failed', {
          peripheral: peripheralAddress,
          attempt,
          of: OPEN_ATTEMPTS,
          error: String(error),
        });
        await this.#radio.disconnect(peripheralAddress).catch(() => undefined);
        if (attempt < OPEN_ATTEMPTS) {
          await new Promise(resolve => setTimeout(resolve, this.#retryDelayMs * attempt));
        }
      }
    }
    throw new BleError(
      `failed to connect to ${peripheralAddress} over the BLE proxy after ${OPEN_ATTEMPTS} attempts: ${String(lastError)}`,
    );
  }

  async #open(
    peripheral: string,
    hasAdditionalAdvertisementData: boolean,
    onMatterMessage: (socket: Channel<Bytes>, data: Bytes) => void,
  ): Promise<ProxyBleChannel> {
    const attMtu = await this.#radio.connect(peripheral);

    const characteristics = await this.#radio.discover(peripheral, MATTER_SERVICE);
    const present = new Set(characteristics.map(normalizeBleUuid));
    if (!present.has(normalizeBleUuid(C1_WRITE)) || !present.has(normalizeBleUuid(C2_SUBSCRIBE))) {
      throw new BleError(`${peripheral} does not expose the Matter characteristics C1 and C2`);
    }

    if (hasAdditionalAdvertisementData && present.has(normalizeBleUuid(C3_ADDITIONAL_DATA))) {
      await this.#radio.read(peripheral, MATTER_SERVICE, C3_ADDITIONAL_DATA);
    }

    const channel = new ProxyBleChannel({
      radio: this.#radio,
      log: this.#log,
      peripheral,
      attMtu,
      handshakeTimeoutMs: this.#handshakeTimeoutMs,
      onMatterMessage,
      onGone: () => this.#channels.delete(peripheral),
    });

    this.#channels.set(peripheral, channel);
    try {
      await channel.start();
    } catch (error) {
      this.#channels.delete(peripheral);
      throw error;
    }
    return channel;
  }

  async close(): Promise<void> {
    this.#closed = true;
    const channels = [...this.#channels.values()];
    this.#channels.clear();
    for (const channel of channels) {
      await channel.close().catch(() => undefined);
    }
  }
}

interface ProxyBleChannelOptions {
  readonly radio: ProxyRadio;
  readonly log: LogSink;
  readonly peripheral: string;
  readonly attMtu: number;
  readonly handshakeTimeoutMs: number;
  readonly onMatterMessage: (socket: Channel<Bytes>, data: Bytes) => void;
  readonly onGone: () => void;
}

class ProxyBleChannel extends BleChannel<Bytes> {
  readonly #options: ProxyBleChannelOptions;
  #btp: BtpSessionHandler | undefined;
  #handshake: ((data: Uint8Array) => void) | undefined;
  #framesOnC2 = 0;
  #connected = true;
  readonly #closeListeners = new Set<() => void>();
  readonly #queue: Bytes[] = [];
  #waiter: ((result: IteratorResult<Bytes>) => void) | undefined;
  #done = false;

  constructor(options: ProxyBleChannelOptions) {
    super();
    this.#options = options;
  }

  async start(): Promise<void> {
    const { radio, peripheral, attMtu, handshakeTimeoutMs, onMatterMessage } = this.#options;
    const segmentSize = MatterBle.btpSegmentSizeFromAttMtu(attMtu);

    const answered = this.#awaitHandshake(handshakeTimeoutMs);
    const request = BtpCodec.encodeBtpHandshakeRequest({
      versions: MatterBle.BTP_SUPPORTED_VERSIONS,
      attMtu: segmentSize,
      clientWindowSize: MatterBle.BTP_MAXIMUM_WINDOW_SIZE,
    });
    await this.#write(request);
    await radio.subscribe(peripheral, MATTER_SERVICE, C2_SUBSCRIBE);

    const response = await answered;
    this.#btp = await BtpSessionHandler.createAsCentral(
      response,
      data => this.#write(data),
      async () => {
        await this.#teardown();
      },
      async data => {
        this.#push(data);
        onMatterMessage(this, data);
      },
      segmentSize,
    );
    this.#btp.closed.on(() => this.emitClosed());
  }

  get name(): string {
    return `${this.type}://${this.#options.peripheral}`;
  }

  get connected(): boolean {
    return this.#connected;
  }

  async send(data: Bytes): Promise<void> {
    if (!this.#connected) {
      throw new BleDisconnectedError(`the BLE proxy peripheral ${this.#options.peripheral} is gone`);
    }
    if (this.#btp === undefined) {
      throw new BleError(`no BTP session for ${this.#options.peripheral}`);
    }
    await this.#btp.sendMatterMessage(data);
  }

  onClose(listener: () => void): Transport.Listener {
    this.#closeListeners.add(listener);
    return {
      close: async () => {
        this.#closeListeners.delete(listener);
      },
    };
  }

  [Symbol.asyncIterator](): AsyncIterator<Bytes> {
    return {
      next: () => {
        const queued = this.#queue.shift();
        if (queued !== undefined) return Promise.resolve({ value: queued, done: false });
        if (this.#done || !this.#connected) return Promise.resolve({ value: undefined, done: true });
        return new Promise<IteratorResult<Bytes>>(resolve => {
          this.#waiter = resolve;
        });
      },
    };
  }

  receive(characteristic: string, data: Uint8Array): void {
    if (normalizeBleUuid(characteristic) !== normalizeBleUuid(C2_SUBSCRIBE)) return;
    this.#framesOnC2 += 1;

    const handshake = this.#handshake;
    if (handshake !== undefined) {
      if (data.length === 6 && data[0] === 0x65 && data[1] === 0x6c) {
        this.#handshake = undefined;
        handshake(data);
        return;
      }
      this.#options.log('info', 'a BLE proxy notification arrived before the BTP session and was not a handshake', {
        peripheral: this.#options.peripheral,
        bytes: data.length,
      });
      return;
    }

    this.#btp?.handleIncomingBleData(data).catch((error: unknown) => {
      this.#options.log('warn', 'a BLE proxy segment could not be handled by the BTP session', {
        peripheral: this.#options.peripheral,
        error: String(error),
      });
    });
  }

  peripheralGone(): void {
    this.#connected = false;
    this.#finishIterator();
    for (const listener of [...this.#closeListeners]) listener();
    this.#btp?.close().catch(() => undefined);
    this.emitClosed();
  }

  async close(): Promise<void> {
    this.#finishIterator();
    await this.#btp?.close().catch(() => undefined);
    await this.#teardown();
    this.emitClosed();
  }

  async #teardown(): Promise<void> {
    if (!this.#connected) return;
    this.#connected = false;
    this.#options.onGone();
    await this.#options.radio.disconnect(this.#options.peripheral).catch(() => undefined);
  }

  async #write(data: Bytes): Promise<void> {
    try {
      await this.#options.radio.write(
        this.#options.peripheral,
        MATTER_SERVICE,
        C1_WRITE,
        new Uint8Array(data as Uint8Array),
        true,
      );
    } catch (error) {
      if (error instanceof RadioDisconnectedError) {
        throw new BleDisconnectedError(error.message, { cause: error });
      }
      if (error instanceof Error && /disconnect|closed|ended/i.test(error.message)) {
        throw new BleDisconnectedError(error.message, { cause: error });
      }
      throw error;
    }
  }

  #awaitHandshake(timeoutMs: number): Promise<Uint8Array> {
    return new Promise<Uint8Array>((resolve, reject) => {
      const timer = setTimeout(() => {
        this.#handshake = undefined;
        reject(
          new BleError(
            `${this.#options.peripheral} did not answer the BTP handshake within ${timeoutMs} ms over the proxy` +
              ` (${this.#framesOnC2} frame(s) arrived on the indicate characteristic)`,
          ),
        );
      }, timeoutMs);
      this.#handshake = data => {
        clearTimeout(timer);
        resolve(data);
      };
    });
  }

  #push(message: Bytes): void {
    const waiter = this.#waiter;
    if (waiter !== undefined) {
      this.#waiter = undefined;
      waiter({ value: message, done: false });
      return;
    }
    if (!this.#done) this.#queue.push(message);
  }

  #finishIterator(): void {
    if (this.#done) return;
    this.#done = true;
    this.#waiter?.({ value: undefined, done: true });
    this.#waiter = undefined;
  }
}
