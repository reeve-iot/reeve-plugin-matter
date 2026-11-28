import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { describe, expect, it } from 'vitest';
import type { ServerNode } from '@matter/main';

import { MatterController } from '../src/matter/MatterController.js';

const PAIRING_CODE = '34970112332';

const fakePeer = {
  state: { basicInformation: { vendorId: 0xfff1, productId: 1 } },
  peerAddress: { nodeId: 42n, fabricIndex: 1 },
  parts: [],
};

function commissioningOptionsFor(attestationMode?: 'test' | 'production') {
  const calls: Record<string, unknown>[] = [];
  const node = {
    peers: {
      commission: async (opts: Record<string, unknown>) => {
        calls.push(opts);
        return fakePeer;
      },
      *[Symbol.iterator]() {},
    },
  } as unknown as ServerNode;

  const controller = new MatterController({
    node,
    log: () => {},
    ...(attestationMode === undefined ? {} : { attestationMode }),
  });

  return { calls, commission: () => controller.commission(PAIRING_CODE, 60) };
}

describe('the attestation knob points the way its own description promises', () => {
  it('accepts a recoverable finding in test mode', async () => {
    const { calls, commission } = commissioningOptionsFor('test');
    await commission();
    expect(calls[0]!['onAttestationFailure']).toBe(true);
  });

  it('accepts in the DEFAULT mode too, because the default is test', async () => {
    const { calls, commission } = commissioningOptionsFor();
    await commission();
    expect(calls[0]!['onAttestationFailure']).toBe(true);
  });

  it('rejects a recoverable finding in production mode, and says so explicitly rather than by omission', async () => {
    const { calls, commission } = commissioningOptionsFor('production');
    await commission();
    expect(calls[0]!['onAttestationFailure']).toBe(false);
    expect(calls[0]).toHaveProperty('onAttestationFailure');
  });

  it('is described in the manifest as the direction the code implements', () => {
    const here = dirname(fileURLToPath(import.meta.url));
    const manifest = JSON.parse(
      readFileSync(join(here, '..', '..', '..', 'reeve-plugin.json'), 'utf8'),
    ) as { deployment: { workloads: { parameters: { name: string; default?: string; description: string }[] }[] } };

    const parameter = manifest.deployment.workloads
      .flatMap(w => w.parameters ?? [])
      .find(p => p.name === 'attestationMode');

    expect(parameter, 'the manifest must still declare the knob').toBeDefined();
    expect(parameter!.default).toBe('test');
    expect(parameter!.description).toMatch(/test accepts any device attestation/i);
    expect(parameter!.description).toMatch(/production verifies/i);
  });
});
