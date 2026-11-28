import { describe, expect, it } from 'vitest';

import { redactCommissioningSecrets } from '../src/matter/errors.js';

describe('redactCommissioningSecrets', () => {
  it('removes the setup payload it was handed, wherever it appears', () => {
    const code = 'MT:Y.K9042C00KA0648G00';
    const message = redactCommissioningSecrets(`Cannot decode pairing code "${code}"`, code);
    expect(message).not.toContain(code);
    expect(message).toContain('«redacted»');
  });

  it('removes a passcode this process never saw as a string', () => {
    expect(redactCommissioningSecrets('PASE failed for passcode 20202021')).not.toContain('20202021');
  });

  it('leaves the short numbers a diagnostic actually needs', () => {
    const message = redactCommissioningSecrets('cluster 6 endpoint 1 status 130 discriminator 3841');
    expect(message).toBe('cluster 6 endpoint 1 status 130 discriminator 3841');
  });

  it('redacts a node id too, which is the accepted cost', () => {
    expect(redactCommissioningSecrets('node 1311768467294899326 rejected')).toBe('node «redacted» rejected');
  });
});
