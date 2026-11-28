import type { AdapterCommandResponse } from '@reeve-iot/workload-client';
import { describe, expect, it } from 'vitest';

import type { MatterController } from '../src/matter/MatterController.js';
import {
  createCommissionByAddressHandler,
  createCommissionHandler,
  type PersistStore,
} from '../src/session/handlers/commissioning.js';

const device = { nodeId: 42n, vendorId: 0xfff1, productId: 1, deviceTypeId: 0x0100 };

const controller = {
  commission: async () => device,
  commissionByAddress: async () => device,
} as unknown as MatterController;

const tick = () => new Promise<void>(resolve => setImmediate(resolve));

function deferred() {
  let resolve!: () => void;
  let reject!: (error: Error) => void;
  const promise = new Promise<void>((ok, fail) => {
    resolve = ok;
    reject = fail;
  });
  return { promise, resolve, reject };
}

const paths: [string, (persist: PersistStore) => Promise<AdapterCommandResponse>][] = [
  [
    'commission',
    persist =>
      Promise.resolve(
        createCommissionHandler(() => controller, { persist })(
          {
            commandKind: 'matter.commission',
            correlationId: 'c-1',
            payloadJson: JSON.stringify({ correlationId: 'c-1', setupPayload: '34970112332' }),
          },
          new AbortController().signal,
        ),
      ),
  ],
  [
    'commission by address',
    persist =>
      Promise.resolve(
        createCommissionByAddressHandler(() => controller, persist)(
          {
            commandKind: 'matter.commission.by-address',
            correlationId: 'c-1',
            payloadJson: JSON.stringify({ correlationId: 'c-1', ipAddress: 'fd00::1', port: 5540, passcode: 20202021 }),
          },
          new AbortController().signal,
        ),
      ),
  ],
];

describe.each(paths)('a %s that paired the device', (_name, run) => {
  it('answers success only once the store holding the new peer is saved', async () => {
    const save = deferred();
    let answered: AdapterCommandResponse | undefined;
    void run(() => save.promise).then(response => (answered = response));

    await tick();
    expect(answered, 'no success while the peer lives only in memory').toBeUndefined();

    save.resolve();
    await tick();
    expect(answered?.success).toBe(true);
  });

  it('answers a failure naming the node when the store could not be saved', async () => {
    const save = deferred();
    save.reject(new Error('matter storage is no longer writable'));

    const response = await run(() => save.promise);

    expect(response.success).toBe(false);
    expect(response.errorMessage).toContain('node 42');
    expect(response.errorMessage).toContain('no longer writable');
  });
});
