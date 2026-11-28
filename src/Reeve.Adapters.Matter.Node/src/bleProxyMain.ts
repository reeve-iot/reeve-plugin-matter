import { createRequire } from 'node:module';
import { readFileSync } from 'node:fs';

import { bindingVerdict, hostAdapters } from './ble/hciBinding.js';
import { NobleProxyRadio } from './ble/NobleProxyRadio.js';
import { NobleScanning, type NobleLike } from './ble/nobleScanning.js';
import { requireProxyToken } from './ble/proxyAuth.js';
import { describePermissionFailure, MAX_CONNECT_TIMEOUT_MS, readMilliseconds } from './ble/radioFault.js';
import { watchRadioStartup } from './ble/radioWatch.js';
import { serveBleProxy } from './ble/webSocketProxy.js';
import type { LogSink } from './matter/environment.js';

const DEFAULT_PORT = 8460;

const DEFAULT_RADIO_TIMEOUT_MS = 10_000;

const log: LogSink = (level, message, fields) => {
  const line = { at: new Date().toISOString(), level, message, ...(fields ?? {}) };
  process.stdout.write(`${JSON.stringify(line)}\n`);
};

async function main(): Promise<void> {
  const env = process.env;
  const token = requireProxyToken(env.REEVE_BLE_PROXY_TOKEN, 'REEVE_BLE_PROXY_TOKEN');
  const port = env.REEVE_BLE_PROXY_PORT === undefined ? DEFAULT_PORT : Number(env.REEVE_BLE_PROXY_PORT);
  if (!Number.isInteger(port) || port < 0 || port > 65_535) {
    throw new Error(`REEVE_BLE_PROXY_PORT must be a port number, got "${env.REEVE_BLE_PROXY_PORT}"`);
  }
  const host = env.REEVE_BLE_PROXY_HOST ?? '0.0.0.0';
  const radioTimeoutMs = readMilliseconds(env.REEVE_BLE_PROXY_RADIO_TIMEOUT_MS, 'REEVE_BLE_PROXY_RADIO_TIMEOUT_MS', DEFAULT_RADIO_TIMEOUT_MS);
  const requestedConnectTimeoutMs = env.REEVE_BLE_PROXY_CONNECT_TIMEOUT_MS === undefined || env.REEVE_BLE_PROXY_CONNECT_TIMEOUT_MS === ''
    ? undefined
    : readMilliseconds(env.REEVE_BLE_PROXY_CONNECT_TIMEOUT_MS, 'REEVE_BLE_PROXY_CONNECT_TIMEOUT_MS', 0);
  const connectTimeoutMs = requestedConnectTimeoutMs === undefined ? undefined : Math.min(requestedConnectTimeoutMs, MAX_CONNECT_TIMEOUT_MS);
  if (connectTimeoutMs !== requestedConnectTimeoutMs) {
    log('warn', 'REEVE_BLE_PROXY_CONNECT_TIMEOUT_MS is above what the adapter waits for — using the maximum', {
      requestedMs: requestedConnectTimeoutMs,
      usedMs: connectTimeoutMs,
    });
  }

  if (env.REEVE_BLE_PROXY_HCI !== undefined && env.REEVE_BLE_PROXY_HCI !== '') {
    if (!/^\d+$/.test(env.REEVE_BLE_PROXY_HCI)) {
      throw new Error(
        `REEVE_BLE_PROXY_HCI must be a non-negative whole number naming a host HCI adapter ` +
          `(1 for hci1), got "${env.REEVE_BLE_PROXY_HCI}"`,
      );
    }
    process.env.NOBLE_HCI_DEVICE_ID = env.REEVE_BLE_PROXY_HCI;
  } else {
    const found = hostAdapters();
    if (found.length > 0) {
      process.env.NOBLE_HCI_DEVICE_ID = String(found[0]);
      log('info', 'no HCI adapter was named — using the one this host has', {
        using: `hci${found[0]}`,
        present: found.map(index => `hci${index}`).join(', '),
      });
    }
  }

  const require = createRequire(import.meta.url);
  const exported = require('@stoprocent/noble') as NobleLike | ((options: { extended: boolean }) => NobleLike);
  const noble: NobleLike = typeof (exported as NobleLike).on === 'function'
    ? (exported as NobleLike)
    : (exported as (options: { extended: boolean }) => NobleLike)({ extended: false });

  const bound = process.env.NOBLE_HCI_DEVICE_ID === undefined
    ? undefined
    : Number(process.env.NOBLE_HCI_DEVICE_ID);

  let radioWatch: ReturnType<typeof watchRadioStartup> | undefined;
  const scanning = new NobleScanning({
    noble,
    log,
    onStateChange: state => {
      radio.announceState(state);
      radioWatch?.observe(state);
      if (state === 'poweredOn') return;
      if (bindingVerdict(bound, hostAdapters()) !== 'restart') return;
      log('warn', 'the Bluetooth adapter this proxy bound is gone and another has appeared — exiting so it can rebind', {
        bound: bound === undefined ? 'none' : `hci${bound}`,
        present: hostAdapters().map(index => `hci${index}`).join(', '),
        why: 'a USB dongle that resets re-enumerates under a new index, and noble cannot be re-pointed in place',
      });
      process.exit(75);
    },
  });
  const radio = new NobleProxyRadio({
    client: scanning,
    log,
    initialState: scanning.state,
    ...(connectTimeoutMs === undefined ? {} : { connectTimeoutMs }),
  });

  const tls = readTls(env);
  const service = await serveBleProxy({
    radio,
    token,
    log,
    host,
    port,
    ...(tls === undefined ? {} : { tls }),
  });

  log('info', 'the BLE proxy is listening', {
    url: `${tls === undefined ? 'ws' : 'wss'}://${host}:${service.port}`,
    adapter: process.env.NOBLE_HCI_DEVICE_ID === undefined ? 'default' : `hci${process.env.NOBLE_HCI_DEVICE_ID}`,
    radio: scanning.state,
  });
  radioWatch = watchRadioStartup({
    log,
    state: () => scanning.state,
    timeoutMs: radioTimeoutMs,
    adapter: process.env.NOBLE_HCI_DEVICE_ID === undefined ? 'default' : `hci${process.env.NOBLE_HCI_DEVICE_ID}`,
  });

  const shutdown = (signal: string): void => {
    log('info', 'the BLE proxy is shutting down', { signal });
    void service.close().then(() => {
      scanning.close();
      process.exit(0);
    });
  };
  process.on('SIGINT', () => shutdown('SIGINT'));
  process.on('SIGTERM', () => shutdown('SIGTERM'));
}

function readTls(env: NodeJS.ProcessEnv): { certificate: string; key: string } | undefined {
  const certificatePath = env.REEVE_BLE_PROXY_TLS_CERT;
  const keyPath = env.REEVE_BLE_PROXY_TLS_KEY;
  if (certificatePath === undefined && keyPath === undefined) return undefined;
  if (certificatePath === undefined || keyPath === undefined) {
    throw new Error('REEVE_BLE_PROXY_TLS_CERT and REEVE_BLE_PROXY_TLS_KEY must be set together');
  }
  return { certificate: readFileSync(certificatePath, 'utf8'), key: readFileSync(keyPath, 'utf8') };
}

process.on('uncaughtException', (error: unknown) => {
  log('error', 'the BLE proxy hit an unhandled error and is exiting', {
    error: error instanceof Error ? error.message : String(error),
    ...(error instanceof Error && error.stack !== undefined ? { stack: error.stack } : {}),
    ...(describePermissionFailure(error) === undefined ? {} : { cause: describePermissionFailure(error) }),
  });
  process.exit(1);
});

main().catch((error: unknown) => {
  log('error', 'the BLE proxy could not start', {
    error: error instanceof Error ? error.message : String(error),
    ...(error instanceof Error && error.stack !== undefined ? { stack: error.stack } : {}),
    ...(describePermissionFailure(error) === undefined ? {} : { cause: describePermissionFailure(error) }),
  });
  process.exit(1);
});
