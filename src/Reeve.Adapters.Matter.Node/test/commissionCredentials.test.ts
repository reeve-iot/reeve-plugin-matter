import { describe, expect, it, vi } from 'vitest';
import type { ServerNode } from '@matter/main';
import { QrPairingCodeCodec } from '@matter/types';

import { MatterController } from '../src/matter/MatterController.js';
import { ThreadDatasetUnavailableError } from '../src/matter/threadGateFlow.js';
import { createCommissionHandler } from '../src/session/handlers/commissioning.js';
import type { ThreadDatasetAnswer } from '../src/thread/threadSource.js';

const DATASET = '0e080000000000010000000300001935060004001fffe0';
const SSID = 'Example-IoT';
const PASSPHRASE = 'not-a-real-passphrase';
const PAIRING_CODE = '34970112332';

const signal = () => new AbortController().signal;

const fakePeer = {
  state: { basicInformation: { vendorId: 0xfff1, productId: 1 } },
  peerAddress: { nodeId: 42n, fabricIndex: 1 },
  parts: [],
};

function harness(
  options: {
    readThreadDataset?: () => Promise<ThreadDatasetAnswer>;
    failWith?: (opts: Record<string, unknown>) => unknown;
  } = {},
) {
  const commissionCalls: Record<string, unknown>[] = [];
  const logs: { level: string; message: string; fields?: Record<string, unknown> }[] = [];
  const node = {
    peers: {
      commission: async (opts: Record<string, unknown>) => {
        const failure = options.failWith?.(opts);
        if (failure !== undefined) throw failure;
        commissionCalls.push(opts);
        return fakePeer;
      },
      *[Symbol.iterator]() {},
    },
  } as unknown as ServerNode;

  const controller = new MatterController({
    node,
    log: (level, message, fields) => logs.push({ level, message, ...(fields ? { fields } : {}) }),
  });

  const handler = createCommissionHandler(() => controller, {
    readThreadDataset: options.readThreadDataset ?? (async () => ({ kind: 'not-configured' as const })),
  });

  const commission = (payload: Record<string, unknown>) =>
    handler(
      { commandKind: 'matter.commission', correlationId: 'frame-id', payloadJson: JSON.stringify(payload) },
      signal(),
    );

  return { commission, commissionCalls, logs };
}

describe('the commissioning path carries network credentials', () => {
  it('forwards the Wi-Fi SSID and passphrase the plugin collected', async () => {
    const { commission, commissionCalls } = harness();
    const response = await commission({
      correlationId: 'c-1',
      setupPayload: PAIRING_CODE,
      wifiSsid: SSID,
      wifiPassphrase: PASSPHRASE,
    });

    expect(response.success).toBe(true);
    expect(commissionCalls).toHaveLength(1);
    expect(commissionCalls[0]!['wifiNetwork']).toEqual({ wifiSsid: SSID, wifiCredentials: PASSPHRASE });
  });

  it('sends no wifiNetwork at all when the operator supplied none', async () => {
    const { commission, commissionCalls } = harness();
    await commission({ correlationId: 'c-2', setupPayload: PAIRING_CODE });
    expect(commissionCalls[0]).not.toHaveProperty('wifiNetwork');
  });

  it('ignores a passphrase with no SSID, as the wire contract says it must', async () => {
    const { commission, commissionCalls } = harness();
    await commission({ correlationId: 'c-3', setupPayload: PAIRING_CODE, wifiPassphrase: PASSPHRASE });
    expect(commissionCalls[0]).not.toHaveProperty('wifiNetwork');
  });

  it('offers the Thread network the adapter’s source reads', async () => {
    const { commission, commissionCalls } = harness({ readThreadDataset: async () => ({ kind: 'dataset', operationalDatasetTlv: DATASET }) });
    await commission({ correlationId: 'c-4', setupPayload: PAIRING_CODE });
    expect(commissionCalls[0]!['threadNetwork']).toEqual({ operationalDataset: DATASET });
  });

  it('offers Wi-Fi and Thread together and lets matter.js choose', async () => {
    const { commission, commissionCalls } = harness({ readThreadDataset: async () => ({ kind: 'dataset', operationalDatasetTlv: DATASET }) });
    await commission({
      correlationId: 'c-5',
      setupPayload: PAIRING_CODE,
      wifiSsid: SSID,
      wifiPassphrase: PASSPHRASE,
    });
    expect(commissionCalls[0]!['wifiNetwork']).toEqual({ wifiSsid: SSID, wifiCredentials: PASSPHRASE });
    expect(commissionCalls[0]!['threadNetwork']).toEqual({ operationalDataset: DATASET });
  });

  it('commissions anyway when there is no Thread network to offer', async () => {
    const { commission, commissionCalls } = harness({
      readThreadDataset: async () => ({ kind: 'unavailable', reason: 'border router unreachable' }),
    });
    const response = await commission({ correlationId: 'c-6', setupPayload: PAIRING_CODE });
    expect(response.success).toBe(true);
    expect(commissionCalls[0]).not.toHaveProperty('threadNetwork');
  });

  it('never logs the passphrase or the dataset', async () => {
    const { commission, logs } = harness({ readThreadDataset: async () => ({ kind: 'dataset', operationalDatasetTlv: DATASET }) });
    await commission({
      correlationId: 'c-7',
      setupPayload: PAIRING_CODE,
      wifiSsid: SSID,
      wifiPassphrase: PASSPHRASE,
    });
    const rendered = JSON.stringify(logs);
    expect(rendered).not.toContain(PASSPHRASE);
    expect(rendered).not.toContain(DATASET);
    expect(rendered).not.toContain(PAIRING_CODE);
  });

  it('keeps the credentials out of a failure response', async () => {
    const commissionCalls: Record<string, unknown>[] = [];
    const node = {
      peers: {
        commission: async (opts: Record<string, unknown>) => {
          commissionCalls.push(opts);
          throw new Error(
            `commissioning refused for options {"pairingCode":"${PAIRING_CODE}",` +
              `"wifiNetwork":{"wifiSsid":"${SSID}","wifiCredentials":"${PASSPHRASE}"},` +
              `"threadNetwork":{"operationalDataset":"${DATASET}"}}`,
          );
        },
      },
    } as unknown as ServerNode;
    const controller = new MatterController({ node, log: () => undefined });
    const handler = createCommissionHandler(() => controller, { readThreadDataset: async () => ({ kind: 'dataset', operationalDatasetTlv: DATASET }) });

    const response = await handler(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({
          correlationId: 'c-8',
          setupPayload: PAIRING_CODE,
          wifiSsid: SSID,
          wifiPassphrase: PASSPHRASE,
        }),
      },
      signal(),
    );

    expect(response.success).toBe(false);
    const rendered = response.payloadJson ?? '';
    expect(rendered).not.toContain(PASSPHRASE);
    expect(rendered).not.toContain(DATASET);
    expect(rendered).not.toContain(PAIRING_CODE);
  });

  it('reads the Thread dataset once per commissioning, not once per adapter', async () => {
    const read = vi.fn(async (): Promise<ThreadDatasetAnswer> => ({ kind: 'dataset', operationalDatasetTlv: DATASET }));
    const { commission } = harness({ readThreadDataset: read });
    await commission({ correlationId: 'c-9a', setupPayload: PAIRING_CODE });
    await commission({ correlationId: 'c-9b', setupPayload: PAIRING_CODE });
    expect(read).toHaveBeenCalledTimes(2);
  });
});

function qrPayload(passcode: number, discriminator: number, devices = 1): string {
  const one = {
    version: 0,
    vendorId: 0xfff1,
    productId: 0x8000,
    flowType: 0,
    discriminator,
    passcode,
    discoveryCapabilities: { onIpNetwork: true },
  };
  return QrPairingCodeCodec.encode(Array.from({ length: devices }, () => one) as never);
}

describe('the setup payload matter.js is handed', () => {
  it('reaches matter.js as a passcode and long discriminator, not as a pairing code', async () => {
    const { commission, commissionCalls } = harness();
    const response = await commission({ correlationId: 'q-1', setupPayload: qrPayload(20202021, 3841) });

    expect(response.success, response.errorMessage).toBe(true);
    expect(commissionCalls[0]).toMatchObject({ passcode: 20202021, discriminator: 3841 });
    expect(commissionCalls[0]).not.toHaveProperty('pairingCode');
  });

  it('leaves a manual code its short discriminator, so discovery filters on it', async () => {
    const { commission, commissionCalls } = harness();
    const response = await commission({ correlationId: 'q-m', setupPayload: PAIRING_CODE });

    expect(response.success, response.errorMessage).toBe(true);
    expect(commissionCalls[0]).toMatchObject({ passcode: 20202021, shortDiscriminator: 15 });
    expect(commissionCalls[0]).not.toHaveProperty('pairingCode');
  });

  it('is accepted with the whitespace a paste leaves around it', async () => {
    const { commission, commissionCalls } = harness();
    const response = await commission({ correlationId: 'q-2', setupPayload: ` ${qrPayload(20202021, 3841)}\n` });

    expect(response.success, response.errorMessage).toBe(true);
    expect(commissionCalls[0]).toMatchObject({ passcode: 20202021, discriminator: 3841 });
  });

  it('refuses a payload that describes several devices, before commissioning any', async () => {
    const { commission, commissionCalls } = harness();
    const response = await commission({ correlationId: 'q-3', setupPayload: qrPayload(20202021, 3841, 2) });

    expect(response.success).toBe(false);
    expect(response.errorMessage).toMatch(/2 devices/);
    expect(commissionCalls).toHaveLength(0);
  });

  it('keeps a short passcode out of a failure response', async () => {
    const passcode = 1234567;
    const node = {
      peers: {
        commission: async (opts: { passcode?: number }) => {
          throw new Error(`PASE failed for passcode ${opts.passcode}`);
        },
        *[Symbol.iterator]() {},
      },
    } as unknown as ServerNode;
    const controller = new MatterController({ node, log: () => undefined });
    const handler = createCommissionHandler(() => controller, { readThreadDataset: async () => ({ kind: 'not-configured' }) });

    const response = await handler(
      {
        commandKind: 'matter.commission',
        correlationId: 'frame-id',
        payloadJson: JSON.stringify({ correlationId: 'q-4', setupPayload: qrPayload(passcode, 3841) }),
      },
      signal(),
    );

    expect(response.success).toBe(false);
    expect(response.payloadJson ?? '').toMatch(/PASE failed/);
    expect(response.payloadJson ?? '').not.toContain(String(passcode));
    expect(response.errorMessage ?? '').not.toContain(String(passcode));
  });
});

describe('a Thread device the adapter has no dataset for', () => {
  const gate = (opts: Record<string, unknown>) =>
    opts['commissioningFlowImpl'] === undefined ? undefined : new ThreadDatasetUnavailableError('gated');

  it('arms the gate only when no dataset is offered', async () => {
    const without = harness();
    await without.commission({ correlationId: 'g-1', setupPayload: PAIRING_CODE });
    expect(without.commissionCalls[0]).toHaveProperty('commissioningFlowImpl');

    const withDataset = harness({ readThreadDataset: async () => ({ kind: 'dataset', operationalDatasetTlv: DATASET }) });
    await withDataset.commission({ correlationId: 'g-2', setupPayload: PAIRING_CODE });
    expect(withDataset.commissionCalls[0]).not.toHaveProperty('commissioningFlowImpl');
  });

  it('answers thread_dataset_unavailable and names every remedy', async () => {
    const { commission } = harness({ failWith: gate });
    const response = await commission({ correlationId: 'g-3', setupPayload: PAIRING_CODE });
    expect(response.errorCode).toBe('thread_dataset_unavailable');
    expect(response.errorMessage).toContain('threadBorderRouterUrl');
    expect(response.errorMessage).toContain('threadDataset');
    expect(response.errorMessage).toContain('threadSource');
    expect(response.errorMessage).toContain('share it to Reeve');
    expect(response.errorMessage).toContain("commission the device in your hub's own app and share it to Reeve.");
    expect(JSON.parse(response.payloadJson!).errorCode).toBe('thread_dataset_unavailable');
  });

  it('names importing the hub’s network before the manual threadSource options when no source is set', async () => {
    const { commission } = harness({ failWith: gate });
    const message = (await commission({ correlationId: 'g-5', setupPayload: PAIRING_CODE })).errorMessage ?? '';
    const importAt = message.indexOf("Use a hub's Thread network (sharing code from the hub)");
    expect(importAt).toBeGreaterThan(-1);
    expect(importAt).toBeLessThan(message.indexOf('threadSource'));
  });

  it('carries the source’s own reason when a border router is configured but failing', async () => {
    const { commission } = harness({
      readThreadDataset: async () => ({ kind: 'unavailable', reason: 'border router unreachable' }),
      failWith: gate,
    });
    const response = await commission({ correlationId: 'g-4', setupPayload: PAIRING_CODE });
    expect(response.errorMessage).toContain('border router unreachable');
  });

  it('does not offer the import under a configured source, but says how to get back to it', async () => {
    const { commission } = harness({
      readThreadDataset: async () => ({ kind: 'unavailable', reason: 'border router unreachable' }),
      failWith: gate,
    });
    const message = (await commission({ correlationId: 'g-6', setupPayload: PAIRING_CODE })).errorMessage ?? '';
    expect(message).not.toContain('Import your hub');
    expect(message).toContain('None / External hub');
    expect(message).toContain("Use a hub's Thread network (sharing code from the hub)");
  });
});
