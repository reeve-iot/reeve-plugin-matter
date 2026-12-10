import type { Environment } from '@matter/main';
import { Ble } from '@matter/main/protocol';

import { BleProxyLink, type ProxySocket } from '../ble/BleProxyLink.js';
import { EsphomeProxyRadio } from '../ble/EsphomeProxyRadio.js';
import { LinkProxyRadio } from '../ble/LinkProxyRadio.js';
import { isPlainRemoteEndpoint } from '../ble/proxyEndpoint.js';
import { ReconnectingProxyRadio, type RadioSession } from '../ble/ReconnectingProxyRadio.js';
import type { RadioSnapshot, RadioTransport } from '../ble/radioFault.js';
import { ReeveBleProxy } from '../ble/ReeveBleProxy.js';
import { connectBleProxy } from '../ble/webSocketProxy.js';
import { EsphomeClient } from '../esphome/EsphomeClient.js';
import { BleProxyErrorReasons } from '../protocol/bleProxyLinkStatusPayload.js';
import { classifyTlsFailure } from '../thread/httpsBorderRouterClient.js';
import type { BleProxyConfig, BleRadioConfig, EsphomeRadioConfig } from '../config.js';
import type { LogSink } from './environment.js';

export type BleRadioKind = BleRadioConfig['kind'];

export interface InstallBleCentralOptions {
  readonly environment: Environment;
  readonly radio?: BleRadioConfig | undefined;
  readonly log: LogSink;
  readonly reportProxyStatus?: (status: { readonly isConnected: boolean; readonly errorReason?: string }) => void;
  readonly connectProxy?: (options: {
    endpoint: string;
    token: string;
    log: LogSink;
  }) => Promise<ProxySocket>;
  readonly openEsphome?: typeof EsphomeClient.open;
}

const installedRadios = new WeakMap<Environment, ReconnectingProxyRadio>();

export function bleRadioSnapshot(environment: Environment | undefined, kind: BleRadioKind | undefined): RadioSnapshot | undefined {
  const radio = environment === undefined ? undefined : installedRadios.get(environment);
  if (radio === undefined || kind === undefined) return undefined;
  return {
    transport: kind === 'esphome' ? 'esphome' : 'hci',
    state: radio.state,
    connected: radio.connected,
    stateForMs: radio.stateForMs,
  };
}

const closedEnvironments = new WeakSet<Environment>();

export async function closeBleCentral(environment: Environment | undefined): Promise<void> {
  if (environment === undefined) return;
  closedEnvironments.add(environment);
  const radio = installedRadios.get(environment);
  installedRadios.delete(environment);
  await radio?.close();
}

export async function installBleCentral(
  options: InstallBleCentralOptions,
): Promise<BleRadioKind | undefined> {
  const { environment, radio, log } = options;
  if (closedEnvironments.has(environment) || radio === undefined) return undefined;
  if (radio.kind === 'esphome') {
    const installed = await installEsphomeCentral(environment, radio.esphome, log, options.openEsphome ?? EsphomeClient.open);
    return installed ? 'esphome' : undefined;
  }
  const installed = await installProxyCentral(environment, radio.proxy, log, options.connectProxy ?? connectBleProxy, options.reportProxyStatus);
  return installed ? 'proxy' : undefined;
}

async function installEsphomeCentral(
  environment: Environment,
  esphome: EsphomeRadioConfig,
  log: LogSink,
  open: NonNullable<InstallBleCentralOptions['openEsphome']>,
): Promise<boolean> {
  if (esphome.encryptionKey === undefined) {
    log('warn', 'the ESPHome device has no api encryption key — anything that can reach it can drive its radio', {
      esphome: `${esphome.host}:${esphome.port}`,
    });
  }

  const openSession = async (): Promise<RadioSession & { readonly deviceName: string }> => {
    const client = await open({
      host: esphome.host,
      port: esphome.port,
      log,
      ...(esphome.encryptionKey === undefined ? {} : { encryptionKey: esphome.encryptionKey }),
    });
    return {
      radio: new EsphomeProxyRadio({ client, log }),
      ended: new Promise<string>(resolve => client.onClosed(reason => resolve(reason))),
      close: async () => await client.close(),
      deviceName: client.deviceName,
    };
  };

  try {
    const first = await openSession();
    if (!(await install(environment, new ReconnectingProxyRadio({ first, open: openSession, log }), log, 'esphome'))) {
      return false;
    }
    log('info', 'BLE central configured', {
      esphome: `${esphome.host}:${esphome.port}`,
      device: first.deviceName,
      driver: 'ESPHome bluetooth_proxy (GATT over the native API)',
    });
    return true;
  } catch (error) {
    const installed = await install(environment, new ReconnectingProxyRadio({ open: openSession, log }).start(), log, 'esphome');
    log('warn', 'the ESPHome radio could not be reached — commissioning over BLE is unavailable until it answers', {
      esphome: `${esphome.host}:${esphome.port}`,
      error: String(error),
    });
    return installed;
  }
}

async function install(
  environment: Environment,
  radio: ReconnectingProxyRadio,
  log: LogSink,
  transport: RadioTransport,
): Promise<boolean> {
  if (closedEnvironments.has(environment)) {
    await radio.close().catch((error: unknown) =>
      log('warn', 'a BLE radio that finished installing after the shutdown would not close', {
        error: String(error),
      }),
    );
    return false;
  }
  environment.set(Ble, new ReeveBleProxy({ radio, log, transport }));
  installedRadios.set(environment, radio);
  return true;
}

const PLAINTEXT_REFUSAL =
  'refusing the BLE proxy: bleProxyTransport (MATTER_BLE_PROXY_TRANSPORT) is tls and the endpoint is plain ws://; BLE ' +
  'commissioning is off until the endpoint is wss:// (start reeve-ble-proxy with REEVE_BLE_PROXY_TLS_CERT and ' +
  'REEVE_BLE_PROXY_TLS_KEY) or bleProxyTransport is set to plain';

async function installProxyCentral(
  environment: Environment,
  proxy: BleProxyConfig,
  log: LogSink,
  connect: NonNullable<InstallBleCentralOptions['connectProxy']>,
  reportStatus?: InstallBleCentralOptions['reportProxyStatus'],
): Promise<boolean> {
  const endpoint = new URL(proxy.endpoint);
  if (endpoint.protocol === 'ws:') {
    if (proxy.transport !== 'plain') {
      log('error', PLAINTEXT_REFUSAL, { endpoint: proxy.endpoint });
      reportStatus?.({ isConnected: false, errorReason: BleProxyErrorReasons.PlainTransportRefused });
      return false;
    }
    log(
      'warn',
      isPlainRemoteEndpoint(endpoint)
        ? 'TLS to the BLE proxy is off (bleProxyTransport is plain) — the link is authenticated but not encrypted, so ' +
            'the token and the Bluetooth traffic cross the network in clear'
        : 'TLS to the BLE proxy is off (bleProxyTransport is plain) — the link is authenticated but not encrypted, and ' +
            'stays on this host',
      { endpoint: proxy.endpoint },
    );
  } else if (proxy.transport === 'plain') {
    log('info', 'bleProxyTransport is plain but the endpoint is wss://, so the link to the BLE proxy uses TLS', {
      endpoint: proxy.endpoint,
    });
  }

  const openSession = async (): Promise<RadioSession> => {
    let socket: ProxySocket;
    try {
      socket = await connect({ endpoint: proxy.endpoint, token: proxy.token, log });
    } catch (error) {
      const errorReason = classifyTlsFailure(error) === 'untrusted' ? BleProxyErrorReasons.CertificateUntrusted : undefined;
      reportStatus?.({ isConnected: false, ...(errorReason === undefined ? {} : { errorReason }) });
      throw error;
    }
    reportStatus?.({ isConnected: true });
    const link = new BleProxyLink({ socket, log });
    const greeting = await link.open();

    log(greeting.radioState === 'poweredOn' ? 'info' : 'warn', 'BLE proxy connected', {
      endpoint: proxy.endpoint,
      radio: greeting.radioState,
      protocolVersion: greeting.protocolVersion,
      driver: 'reeve-ble-proxy (GATT over WebSocket)',
    });

    return {
      radio: new LinkProxyRadio({ link, log, initialState: greeting.radioState }),
      ended: new Promise<string>(resolve => link.onClosed(reason => {
        reportStatus?.({ isConnected: false });
        resolve(reason);
      })),
      close: () => link.close(),
    };
  };

  try {
    const first = await openSession();
    return await install(environment, new ReconnectingProxyRadio({ first, open: openSession, log }), log, 'hci');
  } catch (error) {
    const installed = await install(environment, new ReconnectingProxyRadio({ open: openSession, log }).start(), log, 'hci');
    log('warn', 'the BLE proxy could not be reached — commissioning over BLE is unavailable until it answers', {
      endpoint: proxy.endpoint,
      error: String(error),
    });
    return installed;
  }
}

export async function stopBleScan(environment: Environment): Promise<void> {
  const ble = environment.has(Ble) ? environment.get(Ble) : undefined;
  if (ble instanceof ReeveBleProxy) await ble.stopScanning();
}
