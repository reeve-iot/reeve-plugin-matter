import { describe, expect, it } from 'vitest';

import { clusterStatusName, describeRefusal } from '../src/matter/clusterRefusal.js';

const ADMINISTRATOR_COMMISSIONING = 0x003c;
const ON_OFF = 0x0006;

describe('cluster-specific refusal codes', () => {
  it('names the AdministratorCommissioning codes the data model defines', () => {
    expect(clusterStatusName(ADMINISTRATOR_COMMISSIONING, 0x02)).toBe('BUSY');
    expect(clusterStatusName(ADMINISTRATOR_COMMISSIONING, 0x03)).toBe('PAKE_PARAMETER_ERROR');
    expect(clusterStatusName(ADMINISTRATOR_COMMISSIONING, 0x04)).toBe('WINDOW_NOT_OPEN');
  });

  it('has no name for a code that cluster does not define', () => {
    expect(clusterStatusName(ADMINISTRATOR_COMMISSIONING, 0x09)).toBeUndefined();
  });

  it('has no name for a cluster whose codes are not modelled', () => {
    expect(clusterStatusName(ON_OFF, 0x02)).toBeUndefined();
  });
});

describe('describeRefusal', () => {
  it('prefers the cluster status over the global one', () => {
    expect(describeRefusal(ADMINISTRATOR_COMMISSIONING, 'FAILURE', 0x02)).toBe('BUSY');
  });

  it('keeps the global status when the peer sent no cluster status', () => {
    expect(describeRefusal(ADMINISTRATOR_COMMISSIONING, 'UNSUPPORTED_COMMAND', undefined)).toBe(
      'UNSUPPORTED_COMMAND',
    );
  });

  it('carries an unmodelled cluster code through as a number rather than dropping it', () => {
    expect(describeRefusal(ADMINISTRATOR_COMMISSIONING, 'FAILURE', 0x09)).toBe('FAILURE (cluster status 9)');
  });
});
