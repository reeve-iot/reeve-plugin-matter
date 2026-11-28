import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

import { ADAPTER_PROTOCOL } from '../src/protocol/sessionProtocolRange.js';

const packageJson = JSON.parse(
  readFileSync(fileURLToPath(new URL('../package.json', import.meta.url)), 'utf8'),
) as { dependencies: Record<string, string>; engines: Record<string, string> };

const buildProps = readFileSync(
  fileURLToPath(new URL('../../../Directory.Build.props', import.meta.url)),
  'utf8',
);

describe('protocol version pin', () => {
  it('pins @reeve-iot/workload-client to ReeveAdapterProtocolVersion exactly', () => {
    const m = /<ReeveAdapterProtocolVersion>([^<]+)<\/ReeveAdapterProtocolVersion>/.exec(buildProps);
    expect(m, 'ReeveAdapterProtocolVersion not found in Directory.Build.props').toBeTruthy();
    const csharpVersion = m![1]!.trim();

    const pinned = packageJson.dependencies['@reeve-iot/workload-client'];
    expect(pinned).toBeDefined();
    expect(pinned).toBe(csharpVersion);
  });

  it('pins the matter.js packages to one version', () => {
    expect(packageJson.dependencies['@matter/main']).toBe('0.18.0');
    expect(packageJson.dependencies['@matter/nodejs']).toBe('0.18.0');
  });

  it('declares the Node major the deployment actually runs', () => {
    expect(packageJson.engines['node']).toBe('>=26');
  });

  it('announces on the wire exactly what the manifest declares', () => {
    const contract = reeveGatewayContract();

    expect(contract.protocol).toEqual({
      version: ADAPTER_PROTOCOL.version,
      minSupported: ADAPTER_PROTOCOL.minSupported,
    });
  });

  it('declares the session envelope the backend actually speaks', () => {
    expect(ADAPTER_PROTOCOL).toEqual({ version: '1', minSupported: '1' });
  });

  it('declares a pair contract in the grammar the backend parser accepts', () => {
    const apiSchema = reeveGatewayContract().apiSchema;

    expect(apiSchema, 'the manifest must declare the plugin-to-adapter command contract').toBeDefined();
    expect(apiSchema).toMatch(/^[0-9]{1,9}$/);
  });
});

type ReeveGatewayContract = { protocol?: Record<string, string>; apiSchema?: string };

type MatterAdapterWorkload = {
  id: string;
  extensions?: { reeve?: ReeveGatewayContract };
};

function matterAdapterWorkload(): MatterAdapterWorkload {
  const manifest = JSON.parse(
    readFileSync(fileURLToPath(new URL('../../../reeve-plugin.json', import.meta.url)), 'utf8'),
  ) as { deployment: { workloads: MatterAdapterWorkload[] } };

  const workload = manifest.deployment.workloads.find(w => w.id === 'matter-adapter');
  expect(workload, 'matter-adapter workload not found in reeve-plugin.json').toBeTruthy();
  return workload!;
}

function reeveGatewayContract(): ReeveGatewayContract {
  const reeve = matterAdapterWorkload().extensions?.reeve;
  expect(reeve, 'matter-adapter declares no extensions.reeve namespace in reeve-plugin.json').toBeTruthy();
  return reeve!;
}
