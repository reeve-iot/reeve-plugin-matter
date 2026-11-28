import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

import { BootstrapEnvVars, loadConfig } from '../src/config.js';

const MANIFEST = JSON.parse(
  readFileSync(fileURLToPath(new URL('../../../reeve-plugin.json', import.meta.url)), 'utf8'),
) as {
  minBackendVersion: string;
  capabilities: string[];
  permissions: { code: string; required?: boolean }[];
  hosts?: string[];
  deployment: {
    workloads: {
      displayName: string;
      hostRequirements: { kind: string }[];
      health: { mode: string };
      parameters: {
        name: string;
        type?: string;
        default?: unknown;
        enumValues?: string[];
        section?: string;
        widget?: string;
        enumLabels?: Record<string, string>;
        reveals?: Record<string, string[]>;
        required?: boolean;
      }[];
      env: { name: string; from?: string }[];
      privileges: { capabilities?: string[]; runAsRoot?: boolean; fsGroup?: number; tunDevice?: boolean; devices?: unknown[] };
      network: { hostNetwork?: boolean; mdns?: boolean; ipv6Required?: boolean };
      volumes: { id: string; mountPath: string; criticality: string }[];
    }[];
  };
};

const buildProps = readFileSync(
  fileURLToPath(new URL('../../../Directory.Build.props', import.meta.url)),
  'utf8',
);

const workload = MANIFEST.deployment.workloads[0]!;
const permissionCodes = MANIFEST.permissions.map(p => p.code);
const parameterNames = workload.parameters.map(p => p.name);
const envNames = workload.env.map(e => e.name);

describe('the plugin manifest, guarded where a failure can actually block', () => {
  it('pins minBackendVersion to the contracts version the plugin is built against', () => {
    const pin = /<ReeveContractsVersion>([^<]+)<\/ReeveContractsVersion>/.exec(buildProps);
    expect(pin, 'ReeveContractsVersion not found in Directory.Build.props').toBeTruthy();

    expect(MANIFEST.minBackendVersion).toBe(pin![1]!.trim());
  });

  it('asks for the permissions the plugin actually issues ops through', () => {
    expect(permissionCodes).toContain('workloads.command');
    expect(permissionCodes).toContain('storage');
  });

  it('asks for cache, and asks for it OPTIONALLY', () => {
    const cache = MANIFEST.permissions.find(p => p.code === 'cache');
    expect(cache).toBeDefined();
    expect(cache?.required).toBe(false);
  });

  it('asks for http.outbound OPTIONALLY, to any host, for vendor packs', () => {
    const egress = MANIFEST.permissions.find(p => p.code === 'http.outbound');
    expect(egress?.required).toBe(false);
    expect(MANIFEST.hosts).toEqual(['*']);
  });

  it('declares the onboarding capability it ships a provider for', () => {
    expect(MANIFEST.capabilities).toContain('onboarding');
  });

  describe('the source switches — the manifest offers values the adapter accepts', () => {
    const switches: { name: string; env: string; values: Record<string, Record<string, string>> }[] = [
      {
        name: 'threadSource',
        env: 'MATTER_THREAD_SOURCE',
        values: {
          none: {},
          dataset: { MATTER_THREAD_DATASET: 'dataset' },
          borderRouter: { MATTER_THREAD_BORDER_ROUTER_URL: 'http://router.test' },
          borderRouterProxy: { MATTER_THREAD_PROXY_URL: 'https://proxy.test', MATTER_THREAD_PROXY_HEADER_VALUE: 'Bearer t' },
          borderRouterSsh: { MATTER_THREAD_SSH_HOST: 'otbr.test', MATTER_THREAD_SSH_USER: 'reeve-ot' },
        },
      },
      {
        name: 'bluetoothSource',
        env: 'MATTER_BLE_SOURCE',
        values: {
          none: {},
          bleProxy: { MATTER_BLE_PROXY_ENDPOINT: 'wss://proxy.test', MATTER_BLE_PROXY_TOKEN: 'x'.repeat(64) },
          esphome: { MATTER_BLE_ESPHOME_HOST: 'board.test' },
        },
      },
      {
        name: 'mdnsScope',
        env: 'MATTER_MDNS_SCOPE',
        values: {
          all: {},
          interface: { Matter__MdnsNetworkInterface: 'eth0' },
          subnet: { Matter__MdnsNetworkSubnet: '192.0.2.0/24' },
        },
      },
    ] as const;

    it.each(switches)('$name is a radio switch bound to its adapter setting', ({ name, env, values }) => {
      const parameter = workload.parameters.find(p => p.name === name);
      expect(parameter?.type).toBe('enum');
      expect(workload.env.find(entry => entry.name === env)?.from).toBe(`parameter:${name}`);
      expect(parameter?.enumValues?.length).toBeGreaterThan(1);
      for (const value of parameter?.enumValues ?? []) {
        const config = loadConfig({ ...bootstrap(), ...values[value], [env]: value });
        expect(config).toBeDefined();
      }
    });

    it('gates only optional sections that belong to the selected source', () => {
      for (const { name } of switches) {
        const parameter = workload.parameters.find(p => p.name === name);
        expect(parameter?.reveals).toBeDefined();
        for (const [value, sections] of Object.entries(parameter?.reveals ?? {})) {
          expect(parameter?.enumValues).toContain(value);
          for (const section of sections) {
            expect(section).not.toBe(parameter?.section);
            const gated = workload.parameters.filter(candidate => candidate.section === section);
            expect(gated.length).toBeGreaterThan(0);
            expect(gated.every(candidate => candidate.required !== true)).toBe(true);
          }
        }
      }
    });

    it.each(switches)('$name reveals exactly the sections read for each value', ({ name, env, values }) => {
      const parameter = workload.parameters.find(candidate => candidate.name === name)!;
      const reveals = parameter.reveals ?? {};
      const gatedSections = new Set(Object.values(reveals).flat());

      for (const value of parameter.enumValues ?? []) {
        const read = new Set<string>();
        const selectedEnv = new Proxy(
          { ...bootstrap(), ...values[value], [env]: value } as NodeJS.ProcessEnv,
          {
            get(target, envName) {
              if (typeof envName === 'string') read.add(envName);
              return target[envName as string];
            },
          },
        );
        expect(() => loadConfig(selectedEnv), `${name}=${value}`).not.toThrow();

        const readSections = new Set(
          workload.env
            .filter(entry => read.has(entry.name) && entry.from?.startsWith('parameter:'))
            .map(entry => workload.parameters.find(candidate => candidate.name === entry.from!.slice('parameter:'.length)))
            .filter(candidate => candidate?.section !== undefined && gatedSections.has(candidate.section))
            .map(candidate => candidate!.section!),
        );
        expect([...readSections].sort(), `${name}=${value}`).toEqual([...(reveals[value] ?? [])].sort());
      }
    });
  });

  it('reports health on the adapter session, not a probe', () => {
    expect(workload.health.mode).toBe('adapter-session');
  });

  describe('a plain controller — nothing a Matter controller does needs a capability, root or a device', () => {
    it('asks for no capability, no root, no tun device and no host device', () => {
      expect(workload.privileges.capabilities ?? []).toEqual([]);
      expect(workload.privileges.runAsRoot).toBe(false);
      expect(workload.privileges.tunDevice).toBeFalsy();
      expect(workload.privileges.devices ?? []).toEqual([]);
    });
  });

  describe('volume ownership — the group the host hands the volumes to', () => {
    it('is the gid the image runs as, and there are volumes for it to own', () => {
      const dockerfile = readFileSync(fileURLToPath(new URL('../Dockerfile', import.meta.url)), 'utf8');
      const user = /^USER\s+\d+:(\d+)\s*$/m.exec(dockerfile);
      expect(user, 'the Dockerfile sets USER as uid:gid').not.toBeNull();
      expect(workload.privileges.fsGroup).toBe(Number(user![1]));
      expect(workload.volumes.length).toBeGreaterThan(0);
    });
  });

  describe('the network block — mDNS and IPv6 are how Matter is discovered at all', () => {
    it('runs on the host network', () => {
      expect(workload.network.hostNetwork).toBe(true);
    });

    it('declares mDNS and IPv6 as requirements rather than hoping for them', () => {
      expect(workload.network.mdns).toBe(true);
      expect(workload.network.ipv6Required).toBe(true);
    });
  });

  describe('the OTA image volume — losing an image costs one download', () => {
    const otaVolume = workload.volumes.find(v => v.id === 'ota-images');

    it('declares the volume the adapter caches firmware images on', () => {
      expect(otaVolume).toBeDefined();
    });

    it('marks the image volume as cache, so its loss is never treated as data loss', () => {
      expect(otaVolume?.criticality).toBe('cache');
    });
  });

  describe('the background availability check — outbound DCL traffic an operator can refuse', () => {
    const parameter = workload.parameters.find(p => p.name === 'softwareUpdateCheck');

    it('exposes the check as a parameter and binds THAT parameter to the env', () => {
      expect(parameterNames).toContain('softwareUpdateCheck');
      expect(workload.env.find(entry => entry.name === 'MATTER_SOFTWARE_UPDATE_CHECK')?.from)
        .toBe('parameter:softwareUpdateCheck');
    });

    it('defaults to automatic, so installing the plugin does not change what the adapter checks', () => {
      expect(parameter?.default).toBe('automatic');
    });

    it('offers every mode the adapter accepts, and only those', () => {
      expect(parameter?.type).toBe('enum');
      expect(parameter?.enumValues?.length).toBeGreaterThan(1);
      for (const value of parameter?.enumValues ?? []) {
        expect(
          () => loadConfig({ ...bootstrap(), MATTER_SOFTWARE_UPDATE_CHECK: value }),
          value,
        ).not.toThrow();
      }
      expect(
        () => loadConfig({ ...bootstrap(), MATTER_SOFTWARE_UPDATE_CHECK: 'sometimes' }),
        'and only those — a mode outside the list is refused, not quietly accepted',
      ).toThrow();
    });
  });

  describe('the matter.js log level — a diagnostic an operator cannot reach is not a diagnostic', () => {
    const parameter = workload.parameters.find(p => p.name === 'matterLogLevel');

    it('exposes the level as a parameter and maps it to the env', () => {
      expect(parameterNames).toContain('matterLogLevel');
      expect(envNames).toContain('MATTER_LOG_LEVEL');
    });

    it('defaults to notice to keep routine reads and subscriptions out of production logs', () => {
      expect(parameter?.default).toBe('notice');
    });

    it('offers every level the adapter accepts, and only those', () => {
      expect(parameter?.type).toBe('enum');
      for (const value of parameter?.enumValues ?? []) {
        expect(() => loadConfig({ ...bootstrap(), MATTER_LOG_LEVEL: value }), value).not.toThrow();
      }
      expect(parameter?.enumValues).toHaveLength(6);
    });
  });

  it('lets an operator override the image heap setting through the workload parameter', () => {
    const parameter = workload.parameters.find(p => p.name === 'nodeOptions');
    expect(parameter?.default).toBe('--max-old-space-size-percentage=33');
    expect(workload.env.find(entry => entry.name === 'NODE_OPTIONS')?.from).toBe('parameter:nodeOptions');
    const dockerfile = readFileSync(fileURLToPath(new URL('../Dockerfile', import.meta.url)), 'utf8');
    expect(/^ENV NODE_OPTIONS=(.+)$/m.exec(dockerfile)?.[1]).toBe(parameter?.default);
  });

  it('uses parameter types accepted by the host manifest parser', () => {
    const allowedTypes = new Set([
      'text', 'integer', 'boolean', 'password', 'enum', 'devicePath', 'nodeSelector', 'networkInterface',
      'storageSize', 'storageClass', 'hostPath', 'networkAttachment',
    ]);
    expect(workload.parameters.every(parameter => allowedTypes.has(parameter.type ?? ''))).toBe(true);
  });

  describe('the BLE proxy — a radio that is not on this node', () => {
    const endpoint = workload.parameters.find(p => p.name === 'bleProxyEndpoint');
    const token = workload.parameters.find(p => p.name === 'bleProxyToken');

    it('exposes the endpoint and the token, and maps both into the process', () => {
      expect(parameterNames).toContain('bleProxyEndpoint');
      expect(parameterNames).toContain('bleProxyToken');
      expect(envNames).toContain('MATTER_BLE_PROXY_ENDPOINT');
      expect(envNames).toContain('MATTER_BLE_PROXY_TOKEN');
    });

    it('ships both empty, because a default endpoint would point at a machine that is not there', () => {
      expect(endpoint?.default).toBe('');
      expect(token?.default).toBe('');
    });

    it('ships the TLS requirement in the proxy section and off, so plain ws:// keeps working', () => {
      const optIn = workload.parameters.find(p => p.name === 'bleProxyRequireTls');
      expect(optIn?.section).toBe(endpoint?.section);
      expect(workload.env.find(entry => entry.name === 'MATTER_BLE_PROXY_REQUIRE_TLS')?.from)
        .toBe('parameter:bleProxyRequireTls');
      const requireTlsWith = (value: unknown) => {
        const radio = loadConfig({
          ...bootstrap(),
          MATTER_BLE_SOURCE: 'bleProxy',
          MATTER_BLE_PROXY_ENDPOINT: 'ws://192.0.2.20:8460',
          MATTER_BLE_PROXY_TOKEN: 'x'.repeat(64),
          MATTER_BLE_PROXY_REQUIRE_TLS: String(value),
        }).bleRadio;
        return radio?.kind === 'proxy' ? radio.proxy.requireTls : undefined;
      };
      expect(requireTlsWith(optIn?.default)).toBe(false);
      expect(requireTlsWith(true)).toBe(true);
    });
  });


  describe('the ESP32 radio — the route with no machine in it', () => {
    const host = workload.parameters.find(p => p.name === 'esphomeRadioHost');
    const key = workload.parameters.find(p => p.name === 'esphomeRadioKey');

    it('exposes the host and the key, and maps both into the process', () => {
      expect(parameterNames).toContain('esphomeRadioHost');
      expect(parameterNames).toContain('esphomeRadioKey');
      expect(envNames).toContain('MATTER_BLE_ESPHOME_HOST');
      expect(envNames).toContain('MATTER_BLE_ESPHOME_KEY');
    });

    it('ships both empty, because a default host would point at a board that is not there', () => {
      expect(host?.default).toBe('');
      expect(key?.default).toBe('');
    });
  });

  describe('every operator parameter reaches code that reads it, and the reverse', () => {
    const read = new Set<string>();
    const recording = (values: Record<string, string>): NodeJS.ProcessEnv =>
      new Proxy({ ...bootstrap(), ...values } as NodeJS.ProcessEnv, {
        get(target, name) {
          if (typeof name === 'string') read.add(name);
          return target[name as string];
        },
      });
    loadConfig(recording({}));
    loadConfig(recording({ MATTER_THREAD_SOURCE: 'dataset', MATTER_THREAD_DATASET: 'dataset' }));
    loadConfig(recording({
      MATTER_THREAD_SOURCE: 'borderRouter',
      MATTER_THREAD_BORDER_ROUTER_URL: 'https://router.test',
    }));
    loadConfig(recording({
      MATTER_THREAD_SOURCE: 'borderRouterProxy',
      MATTER_THREAD_PROXY_URL: 'https://proxy.test',
      MATTER_THREAD_PROXY_HEADER_NAME: 'Authorization',
      MATTER_THREAD_PROXY_HEADER_VALUE: 'Bearer token',
    }));
    loadConfig(recording({
      MATTER_THREAD_SOURCE: 'borderRouterSsh',
      MATTER_THREAD_SSH_HOST: 'otbr.test',
      MATTER_THREAD_SSH_PORT: '22',
      MATTER_THREAD_SSH_USER: 'reeve-ot',
      MATTER_THREAD_SSH_KEY: 'key',
      MATTER_THREAD_SSH_HOST_KEY: 'SHA256:pin',
    }));
    loadConfig(recording({
      MATTER_BLE_SOURCE: 'bleProxy',
      MATTER_BLE_PROXY_ENDPOINT: 'wss://proxy.test:8460',
      MATTER_BLE_PROXY_TOKEN: 'x'.repeat(64),
    }));
    loadConfig(recording({
      MATTER_BLE_SOURCE: 'esphome',
      MATTER_BLE_ESPHOME_HOST: 'esp32.test',
      MATTER_BLE_ESPHOME_KEY: Buffer.alloc(32, 7).toString('base64'),
    }));
    loadConfig(recording({ MATTER_MDNS_SCOPE: 'interface', Matter__MdnsNetworkInterface: 'eth0' }));
    loadConfig(recording({ MATTER_MDNS_SCOPE: 'subnet', Matter__MdnsNetworkSubnet: '192.0.2.0/24' }));

    const parameterEnv = workload.env.filter(e => e.from?.startsWith('parameter:') && e.name !== 'NODE_OPTIONS');

    const INTERNAL = new Set<string>([
      ...Object.values(BootstrapEnvVars),
      'Matter__HealthIntervalMs',
      'Matter__NodeReachabilityIntervalMs',
      'Matter__StoragePath',
      'Matter__KvRequestTimeoutMs',
      'Matter__ControllerPort',
      'Matter__ThreadStatusIntervalSeconds',
    ]);

    it.each(parameterEnv.map(e => [e.name, e.from]))('%s (%s) is read by the adapter', name => {
      expect(read).toContain(name);
    });

    it('binds each env to a parameter the manifest declares', () => {
      for (const env of parameterEnv) expect(parameterNames).toContain(env.from!.slice('parameter:'.length));
    });

    it('lists as internal only what the adapter still reads', () => {
      expect([...INTERNAL].filter(name => !read.has(name))).toEqual([]);
    });

    it('offers the operator every env the adapter reads, bar the listed internal tunables', () => {
      const unbound = [...read].filter(name => !envNames.includes(name) && !INTERNAL.has(name));
      expect(unbound).toEqual([]);
    });
  });
});

function bootstrap(): NodeJS.ProcessEnv {
  return {
    [BootstrapEnvVars.GatewayUrl]: 'wss://reeve.example/ws/workloads/abc',
    [BootstrapEnvVars.WorkloadToken]: 'rwt_test',
    [BootstrapEnvVars.InstanceId]: 'abc',
    [BootstrapEnvVars.AppVersion]: '1.2.3',
    [BootstrapEnvVars.SpecHash]: 'deadbeef',
  };
}
