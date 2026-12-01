import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

import {
  BootstrapEnvVars,
  ConfigError,
  loadConfig,
  normalizeCredential,
} from '../src/config.js';

function baseEnv(): NodeJS.ProcessEnv {
  return {
    [BootstrapEnvVars.GatewayUrl]: 'wss://reeve.example/ws/workloads/abc',
    [BootstrapEnvVars.WorkloadToken]: 'rwt_test',
    [BootstrapEnvVars.InstanceId]: 'abc',
    [BootstrapEnvVars.AppVersion]: '1.2.3',
    [BootstrapEnvVars.SpecHash]: 'deadbeef',
  };
}

describe('loadConfig', () => {
  it('reads the bootstrap variables', () => {
    const config = loadConfig(baseEnv());
    expect(config.gatewayUrl).toBe('wss://reeve.example/ws/workloads/abc');
    expect(config.instanceId).toBe('abc');
    expect(config.appVersion).toBe('1.2.3');
    expect(config.specHash).toBe('deadbeef');
  });

  it.each([BootstrapEnvVars.GatewayUrl, BootstrapEnvVars.WorkloadToken])(
    'refuses to start without %s, naming it',
    missing => {
      const env = baseEnv();
      delete env[missing];
      expect(() => loadConfig(env)).toThrowError(new RegExp(missing));
      expect(() => loadConfig(env)).toThrowError(ConfigError);
    },
  );

  describe('attestationMode', () => {
    it('defaults to the manifest default, which is permissive', () => {
      expect(loadConfig(baseEnv()).attestationMode).toBe('test');
    });

    it('reads MATTER_ATTESTATION_MODE — the name the manifest maps the parameter to', () => {
      expect(loadConfig({ ...baseEnv(), MATTER_ATTESTATION_MODE: 'production' }).attestationMode).toBe(
        'production',
      );
      expect(loadConfig({ ...baseEnv(), MATTER_ATTESTATION_MODE: 'Production' }).attestationMode).toBe(
        'production',
      );
    });

    it('REFUSES an unrecognised value rather than falling back to permissive', () => {
      expect(() => loadConfig({ ...baseEnv(), MATTER_ATTESTATION_MODE: 'strict' })).toThrowError(
        ConfigError,
      );
      expect(() => loadConfig({ ...baseEnv(), MATTER_ATTESTATION_MODE: 'prod' })).toThrowError(
        /must be "test" or "production"/,
      );
    });
  });

  describe('softwareUpdateCheck — the outbound traffic an operator can refuse', () => {
    it('defaults to automatic, because a fabric that never checks never learns of a fix', () => {
      expect(loadConfig(baseEnv()).softwareUpdateCheck).toBe('automatic');
    });

    it('reads MATTER_SOFTWARE_UPDATE_CHECK — the name the manifest maps the parameter to', () => {
      expect(
        loadConfig({ ...baseEnv(), MATTER_SOFTWARE_UPDATE_CHECK: 'off' }).softwareUpdateCheck,
      ).toBe('off');
      expect(
        loadConfig({ ...baseEnv(), MATTER_SOFTWARE_UPDATE_CHECK: 'Off' }).softwareUpdateCheck,
      ).toBe('off');
    });

    it('REFUSES an unrecognised value rather than falling back to checking', () => {
      expect(() => loadConfig({ ...baseEnv(), MATTER_SOFTWARE_UPDATE_CHECK: 'disabled' })).toThrowError(
        ConfigError,
      );
      expect(() => loadConfig({ ...baseEnv(), MATTER_SOFTWARE_UPDATE_CHECK: 'no' })).toThrowError(
        /MATTER_SOFTWARE_UPDATE_CHECK/,
      );
    });
  });

  describe('the BLE proxy — a dongle lent by reeve-ble-proxy', () => {
    const withProxy = (extra: NodeJS.ProcessEnv) => loadConfig({ ...baseEnv(), MATTER_BLE_SOURCE: 'bleProxy', ...extra });
    it('is absent by default', () => expect(loadConfig(baseEnv()).bleRadio).toBeUndefined());
    it('reads endpoint and token together', () => {
      expect(withProxy({ MATTER_BLE_PROXY_ENDPOINT: 'wss://desk.example.net:8460', MATTER_BLE_PROXY_TOKEN: 'x'.repeat(32) }).bleRadio)
        .toEqual({ kind: 'proxy', proxy: { endpoint: 'wss://desk.example.net:8460', token: 'x'.repeat(32), transport: 'tls' } });
    });
    it('refuses a selected proxy with no endpoint', () => {
      expect(() => withProxy({})).toThrowError(/MATTER_BLE_SOURCE.*MATTER_BLE_PROXY_ENDPOINT/);
    });
    it('validates the selected proxy credentials and endpoint', () => {
      expect(() => withProxy({ MATTER_BLE_PROXY_ENDPOINT: 'wss://desk.example.net:8460' })).toThrowError(/MATTER_BLE_PROXY_TOKEN/);
      expect(() => withProxy({ MATTER_BLE_PROXY_ENDPOINT: 'wss://desk.example.net:8460', MATTER_BLE_PROXY_TOKEN: 'short' })).toThrowError(/at least/);
      expect(() => withProxy({ MATTER_BLE_PROXY_ENDPOINT: 'nope', MATTER_BLE_PROXY_TOKEN: 'x'.repeat(32) })).toThrowError(/MATTER_BLE_PROXY_ENDPOINT/);
    });

    describe('the transport, which the BLE install decides on', () => {
      const token = { MATTER_BLE_PROXY_TOKEN: 'x'.repeat(32) };
      const proxyOf = (endpoint: string, extra: NodeJS.ProcessEnv = {}) => {
        const radio = withProxy({ ...token, MATTER_BLE_PROXY_ENDPOINT: endpoint, ...extra }).bleRadio;
        return radio?.kind === 'proxy' ? radio.proxy : undefined;
      };

      it.each([
        'ws://192.0.2.20:8460',
        'WS://192.0.2.20:8460',
        'ws://localhost.evil.example:8460',
        'ws://localhost@evil.example:8460',
      ])('accepts %s as an address, and leaves the transport at TLS by default', endpoint => {
        expect(proxyOf(endpoint)).toEqual({ endpoint, token: 'x'.repeat(32), transport: 'tls' });
      });

      it.each(['', '  '])('reads "%s" as TLS', value => {
        expect(proxyOf('ws://192.0.2.20:8460', { MATTER_BLE_PROXY_TRANSPORT: value })?.transport).toBe('tls');
      });

      it.each([['tls', 'tls'], ['TLS', 'tls'], ['plain', 'plain'], ['Plain', 'plain']])('reads %s as %s', (value, transport) => {
        expect(proxyOf('ws://192.0.2.20:8460', { MATTER_BLE_PROXY_TRANSPORT: value })?.transport).toBe(transport);
      });

      it.each(['false', 'off', 'none', 'ws', 'insecure'])('refuses a transport of "%s" rather than guessing', value => {
        expect(() => proxyOf('wss://desk.example.net:8460', { MATTER_BLE_PROXY_TRANSPORT: value }))
          .toThrowError(/MATTER_BLE_PROXY_TRANSPORT must be one of tls, plain/);
      });

      it('no longer reads the 1.x TLS requirement, so it cannot turn TLS off', () => {
        expect(proxyOf('ws://192.0.2.20:8460', { MATTER_BLE_PROXY_REQUIRE_TLS: 'false' })?.transport).toBe('tls');
      });

      it('refuses an endpoint the URL parser cannot read', () => {
        expect(() => proxyOf('ws://[fe80::1%eth0]:8460')).toThrowError(/MATTER_BLE_PROXY_ENDPOINT must be a WebSocket URL/);
      });

      it('does not read the transport when the proxy is not the selected radio', () => {
        expect(() => loadConfig({ ...baseEnv(), MATTER_BLE_PROXY_TRANSPORT: 'yes' })).not.toThrow();
      });
    });
  });

  describe('captureReadPayloads — the corpus knob, and it must ship off', () => {
    it('defaults to OFF, which is the whole safety argument', () => {
      expect(loadConfig(baseEnv()).captureReadPayloads).toBe(false);
    });

    it('turns on only for an explicit affirmative', () => {
      expect(loadConfig({ ...baseEnv(), MATTER_CAPTURE_READ_PAYLOADS: 'true' }).captureReadPayloads).toBe(true);
      expect(loadConfig({ ...baseEnv(), MATTER_CAPTURE_READ_PAYLOADS: 'True' }).captureReadPayloads).toBe(true);
      expect(loadConfig({ ...baseEnv(), MATTER_CAPTURE_READ_PAYLOADS: '1' }).captureReadPayloads).toBe(true);
    });

    it('REFUSES an unrecognised value rather than guessing which way the operator meant it', () => {
      expect(() => loadConfig({ ...baseEnv(), MATTER_CAPTURE_READ_PAYLOADS: 'yes please' })).toThrowError(
        ConfigError,
      );
      expect(() => loadConfig({ ...baseEnv(), MATTER_CAPTURE_READ_PAYLOADS: 'flase' })).toThrowError(
        /must be "true" or "false"/,
      );
    });

    it('is reachable from the manifest, and the manifest default agrees with the adapter default', () => {
      const manifest = JSON.parse(
        readFileSync(fileURLToPath(new URL('../../../reeve-plugin.json', import.meta.url)), 'utf8'),
      ) as {
        deployment: {
          workloads: {
            id: string;
            env: { name: string; from: string }[];
            parameters?: { name: string; default?: unknown }[];
          }[];
        };
      };

      const workload = manifest.deployment.workloads.find(w => w.id === 'matter-adapter');
      expect(workload!.env).toContainEqual({
        name: 'MATTER_CAPTURE_READ_PAYLOADS',
        from: 'parameter:captureReadPayloads',
      });

      const parameter = workload!.parameters?.find(p => p.name === 'captureReadPayloads');
      expect(parameter, 'captureReadPayloads parameter not declared in reeve-plugin.json').toBeDefined();
      expect(loadConfig({ ...baseEnv(), MATTER_CAPTURE_READ_PAYLOADS: String(parameter!.default) })
        .captureReadPayloads).toBe(false);
    });

    it('reads an explicit false, and an empty value, as off', () => {
      expect(loadConfig({ ...baseEnv(), MATTER_CAPTURE_READ_PAYLOADS: 'false' }).captureReadPayloads).toBe(false);
      expect(loadConfig({ ...baseEnv(), MATTER_CAPTURE_READ_PAYLOADS: '' }).captureReadPayloads).toBe(false);
      expect(loadConfig({ ...baseEnv(), MATTER_CAPTURE_READ_PAYLOADS: '  ' }).captureReadPayloads).toBe(false);
    });
  });

  it('treats a whitespace-only required variable as missing', () => {
    const env = { ...baseEnv(), [BootstrapEnvVars.GatewayUrl]: '   ' };
    expect(() => loadConfig(env)).toThrowError(ConfigError);
  });

  it('defaults instanceId to "default", matching the C# adapter', () => {
    const env = baseEnv();
    delete env[BootstrapEnvVars.InstanceId];
    expect(loadConfig(env).instanceId).toBe('default');
  });

  it('omits apiSchema entirely when unset rather than sending an empty string', () => {
    expect('apiSchema' in loadConfig(baseEnv())).toBe(false);
    expect(loadConfig({ ...baseEnv(), [BootstrapEnvVars.ApiSchema]: 'v2' }).apiSchema).toBe('v2');
  });

  it('defaults the health cadence to exactly what the plugin manifest declares', () => {
    const manifest = JSON.parse(
      readFileSync(fileURLToPath(new URL('../../../reeve-plugin.json', import.meta.url)), 'utf8'),
    ) as { deployment: { workloads: { id: string; health: { mode: string; heartbeatSeconds: number } }[] } };
    const workload = manifest.deployment.workloads.find(w => w.id === 'matter-adapter');
    expect(workload, 'matter-adapter workload not found in reeve-plugin.json').toBeDefined();
    expect(workload!.health.mode).toBe('adapter-session');

    expect(loadConfig(baseEnv()).healthIntervalMs).toBe(workload!.health.heartbeatSeconds * 1000);
  });

  it('rejects a non-integer or negative numeric setting', () => {
    expect(() => loadConfig({ ...baseEnv(), Matter__HealthIntervalMs: 'eight' })).toThrowError(ConfigError);
    expect(() => loadConfig({ ...baseEnv(), Matter__HealthIntervalMs: '-1' })).toThrowError(ConfigError);
    expect(() => loadConfig({ ...baseEnv(), Matter__HealthIntervalMs: '8.5' })).toThrowError(ConfigError);
  });

  it.each(['0', '1', '999'])(
    'rejects a health cadence of %s — setInterval(fn, 0) is a ~1 kHz publish flood',
    tooSmall => {
      expect(() => loadConfig({ ...baseEnv(), Matter__HealthIntervalMs: tooSmall })).toThrowError(ConfigError);
    },
  );

  it('rejects a cadence past the 32-bit range setInterval honours', () => {
    expect(() => loadConfig({ ...baseEnv(), Matter__HealthIntervalMs: '2147483648' })).toThrowError(ConfigError);
  });

  it('accepts the floor itself', () => {
    expect(loadConfig({ ...baseEnv(), Matter__HealthIntervalMs: '1000' }).healthIntervalMs).toBe(1000);
  });

  it('reads mDNS settings only for the selected scope', () => {
    expect(loadConfig({ ...baseEnv(), MATTER_MDNS_SCOPE: 'interface', Matter__MdnsNetworkInterface: 'eth0.10' }).mdns)
      .toEqual({ kind: 'interface', interface: 'eth0.10' });
    expect(loadConfig({ ...baseEnv(), Matter__MdnsNetworkSubnet: '198.51.100.0/24' }).mdns).toEqual({ kind: 'all' });
    expect(loadConfig({ ...baseEnv(), MATTER_MDNS_SCOPE: 'subnet', Matter__MdnsNetworkSubnet: ' 198.51.100.0/24 ' }).mdns)
      .toEqual({ kind: 'subnet', subnet: '198.51.100.0/24' });
  });

  it('refuses a selected blank mDNS scope or malformed selected subnet', () => {
    expect(() => loadConfig({ ...baseEnv(), MATTER_MDNS_SCOPE: 'interface', Matter__MdnsNetworkInterface: '  ' }))
      .toThrowError(/MATTER_MDNS_SCOPE is interface but Matter__MdnsNetworkInterface is empty/);
    expect(() => loadConfig({ ...baseEnv(), MATTER_MDNS_SCOPE: 'subnet' }))
      .toThrowError(/MATTER_MDNS_SCOPE is subnet but Matter__MdnsNetworkSubnet is empty/);
    expect(() => loadConfig({ ...baseEnv(), MATTER_MDNS_SCOPE: 'subnet', Matter__MdnsNetworkSubnet: '198.51.100.0/33' })).toThrowError(ConfigError);
  });

  it('ignores a malformed subnet unless subnet scope is selected', () => {
    const env = { ...baseEnv(), Matter__MdnsNetworkSubnet: '198.51.100.0/33', Matter__MdnsNetworkInterface: 'eth0.10' };
    expect(loadConfig(env).mdns).toEqual({ kind: 'all' });
    expect(loadConfig({ ...env, MATTER_MDNS_SCOPE: 'interface' }).mdns).toEqual({ kind: 'interface', interface: 'eth0.10' });
  });

  it('sends the blobs to the cache mount', () => {
    const manifest = JSON.parse(
      readFileSync(fileURLToPath(new URL('../../../reeve-plugin.json', import.meta.url)), 'utf8'),
    ) as {
      deployment: {
        workloads: {
          id: string;
          volumes: { id: string; mountPath: string }[];
          env: { name: string }[];
        }[];
      };
    };
    const workload = manifest.deployment.workloads.find(w => w.id === 'matter-adapter')!;
    const otaImages = workload.volumes.find(v => v.id === 'ota-images');
    expect(otaImages, 'the matter-adapter workload declares no ota-images volume').toBeDefined();

    const config = loadConfig(baseEnv());
    expect(config.storagePath).toBe(otaImages!.mountPath);

    expect(
      workload.env.some(e => e.name === 'Matter__StoragePath'),
      'the manifest now ships Matter__StoragePath — re-check whether this default is still load-bearing',
    ).toBe(false);
  });

  it('an explicit storage path still wins', () => {
    expect(loadConfig({ ...baseEnv(), Matter__StoragePath: '/mnt/x' }).storagePath).toBe('/mnt/x');
  });

  it('defaults the controller port to 5550 and accepts 0 as the ephemeral escape hatch', () => {
    expect(loadConfig(baseEnv()).controllerPort).toBe(5550);

    expect(loadConfig({ ...baseEnv(), Matter__ControllerPort: '0' }).controllerPort).toBe(0);
    expect(loadConfig({ ...baseEnv(), Matter__ControllerPort: '5560' }).controllerPort).toBe(5560);

    expect(() => loadConfig({ ...baseEnv(), Matter__ControllerPort: '65536' })).toThrowError(ConfigError);
    expect(() => loadConfig({ ...baseEnv(), Matter__ControllerPort: '-1' })).toThrowError(ConfigError);
    expect(() => loadConfig({ ...baseEnv(), Matter__ControllerPort: 'http' })).toThrowError(ConfigError);
  });
});

describe('the Thread source settings', () => {
  const base = { [BootstrapEnvVars.GatewayUrl]: 'ws://gw.test/ws/workloads/m', [BootstrapEnvVars.WorkloadToken]: 'rwt_test' };

  it('reads only the selected Thread source and keeps a selected blank setting', () => {
    expect(loadConfig({ ...base, MATTER_THREAD_SOURCE: 'borderRouter', MATTER_THREAD_BORDER_ROUTER_URL: ' http://otbr.test:8081 ' }).thread.source)
      .toEqual({ kind: 'borderRouter', borderRouterUrl: 'http://otbr.test:8081' });
    expect(loadConfig({ ...base, MATTER_THREAD_SOURCE: 'dataset', MATTER_THREAD_DATASET: 'abcd' }).thread.source)
      .toEqual({ kind: 'dataset', dataset: 'abcd' });
    for (const dataset of [undefined, '', '  ']) {
      expect(loadConfig({ ...base, MATTER_THREAD_SOURCE: 'dataset', ...(dataset === undefined ? {} : { MATTER_THREAD_DATASET: dataset }) }).thread.source)
        .toEqual({ kind: 'dataset', dataset: '' });
    }
    for (const url of [undefined, '', '  ']) {
      expect(loadConfig({ ...base, MATTER_THREAD_SOURCE: 'borderRouter', ...(url === undefined ? {} : { MATTER_THREAD_BORDER_ROUTER_URL: url }) }).thread.source)
        .toEqual({ kind: 'borderRouter', borderRouterUrl: '' });
    }
  });
});

describe('source switches', () => {
  it('defaults absent and blank switches, ignoring configured fields', () => {
    for (const blank of [undefined, '', '  ']) {
      const env: NodeJS.ProcessEnv = { ...baseEnv(), MATTER_THREAD_DATASET: 'bad', MATTER_BLE_PROXY_ENDPOINT: 'bad', MATTER_MDNS_SCOPE: blank };
      if (blank !== undefined) { env.MATTER_THREAD_SOURCE = blank; env.MATTER_BLE_SOURCE = blank; }
      const config = loadConfig(env);
      expect(config.thread.source).toEqual({ kind: 'none' });
      expect(config.bleRadio).toBeUndefined();
      expect(config.mdns).toEqual({ kind: 'all' });
    }
  });
  it('accepts case-insensitive, trimmed values and rejects unknown switches', () => {
    const config = loadConfig({ ...baseEnv(), MATTER_THREAD_SOURCE: ' BorderRouter ', MATTER_BLE_SOURCE: 'ESPHOME', MATTER_BLE_ESPHOME_HOST: 'esp.example.net', MATTER_MDNS_SCOPE: 'Subnet', Matter__MdnsNetworkSubnet: '10.0.0.0/8' });
    expect(config.thread.source.kind).toBe('borderRouter');
    expect(config.bleRadio?.kind).toBe('esphome');
    expect(config.mdns.kind).toBe('subnet');
    for (const name of ['MATTER_THREAD_SOURCE', 'MATTER_BLE_SOURCE', 'MATTER_MDNS_SCOPE']) {
      expect(() => loadConfig({ ...baseEnv(), [name]: 'auto' })).toThrowError(new RegExp(`${name} must be one of`));
    }
  });
  it('reads the proxy source with its header value untrimmed, so a stray newline reaches the validator', () => {
    const proxy = { MATTER_THREAD_PROXY_URL: ' https://proxy.test/otbr ', MATTER_THREAD_PROXY_HEADER_NAME: ' X-Auth ', MATTER_THREAD_PROXY_HEADER_VALUE: 'Bearer t\n' };
    expect(loadConfig({ ...baseEnv(), ...proxy, MATTER_THREAD_SOURCE: 'borderRouterProxy' }).thread.source)
      .toEqual({ kind: 'borderRouterProxy', proxyUrl: 'https://proxy.test/otbr', proxyHeaderName: 'X-Auth', proxyHeaderValue: 'Bearer t\n' });
    expect(loadConfig({ ...baseEnv(), MATTER_THREAD_SOURCE: 'borderRouterProxy' }).thread.source)
      .toEqual({ kind: 'borderRouterProxy', proxyUrl: '', proxyHeaderName: 'Authorization', proxyHeaderValue: '' });
    expect(loadConfig({ ...baseEnv(), ...proxy, MATTER_THREAD_SOURCE: 'borderRouter', MATTER_THREAD_BORDER_ROUTER_URL: 'http://otbr.test:8081' }).thread.source)
      .toEqual({ kind: 'borderRouter', borderRouterUrl: 'http://otbr.test:8081' });
  });

  it('reads the SSH source as text, so a bad setting is reported by the source and never stops the adapter', () => {
    const ssh = {
      MATTER_THREAD_SSH_HOST: ' otbr.example.net ', MATTER_THREAD_SSH_PORT: ' 2222 ', MATTER_THREAD_SSH_USER: ' reeve-ot ',
      MATTER_THREAD_SSH_KEY: '-----BEGIN X-----\nAAAA\n-----END X-----\n', MATTER_THREAD_SSH_HOST_KEY: ' SHA256:abc ',
    };
    expect(loadConfig({ ...baseEnv(), ...ssh, MATTER_THREAD_SOURCE: 'borderRouterSsh' }).thread.source).toEqual({
      kind: 'borderRouterSsh', host: 'otbr.example.net', port: '2222', user: 'reeve-ot',
      privateKey: '-----BEGIN X-----\nAAAA\n-----END X-----\n', hostKey: 'SHA256:abc',
    });
    expect(loadConfig({ ...baseEnv(), MATTER_THREAD_SOURCE: 'borderRouterSsh', MATTER_THREAD_SSH_PORT: 'not a port' }).thread.source)
      .toEqual({ kind: 'borderRouterSsh', host: '', port: 'not a port', user: '', privateKey: '', hostKey: '' });
    expect(loadConfig({ ...baseEnv(), ...ssh, MATTER_THREAD_SOURCE: 'borderRouter', MATTER_THREAD_BORDER_ROUTER_URL: 'http://otbr.test:8081' }).thread.source)
      .toEqual({ kind: 'borderRouter', borderRouterUrl: 'http://otbr.test:8081' });
  });

  it('selects only the requested Thread, BLE and mDNS fields', () => {
    const bothThread = { MATTER_THREAD_DATASET: 'abcd', MATTER_THREAD_BORDER_ROUTER_URL: 'http://otbr.test:8081' };
    expect(loadConfig({ ...baseEnv(), ...bothThread, MATTER_THREAD_SOURCE: 'dataset' }).thread.source)
      .toEqual({ kind: 'dataset', dataset: 'abcd' });
    expect(loadConfig({ ...baseEnv(), ...bothThread, MATTER_THREAD_SOURCE: 'borderRouter' }).thread.source)
      .toEqual({ kind: 'borderRouter', borderRouterUrl: 'http://otbr.test:8081' });

    const bothBle = {
      MATTER_BLE_PROXY_ENDPOINT: 'wss://proxy.test', MATTER_BLE_PROXY_TOKEN: 'x'.repeat(32),
      MATTER_BLE_ESPHOME_HOST: 'board.test',
    };
    expect(loadConfig({ ...baseEnv(), ...bothBle, MATTER_BLE_SOURCE: 'bleProxy' }).bleRadio?.kind).toBe('proxy');
    expect(loadConfig({ ...baseEnv(), ...bothBle, MATTER_BLE_SOURCE: 'esphome' }).bleRadio?.kind).toBe('esphome');

    const bothMdns = { Matter__MdnsNetworkInterface: 'eth0.10', Matter__MdnsNetworkSubnet: '198.51.100.0/24' };
    expect(loadConfig({ ...baseEnv(), ...bothMdns, MATTER_MDNS_SCOPE: 'interface' }).mdns)
      .toEqual({ kind: 'interface', interface: 'eth0.10' });
    expect(loadConfig({ ...baseEnv(), ...bothMdns, MATTER_MDNS_SCOPE: 'subnet' }).mdns)
      .toEqual({ kind: 'subnet', subnet: '198.51.100.0/24' });
  });

  it('ignores invalid unselected BLE settings', () => {
    const broken = {
      MATTER_BLE_PROXY_ENDPOINT: 'bad', MATTER_BLE_PROXY_TOKEN: 'short',
      MATTER_BLE_ESPHOME_HOST: 'http://bad', MATTER_BLE_ESPHOME_KEY: 'c2hvcnQ=',
    };
    expect(loadConfig({ ...baseEnv(), ...broken }).bleRadio).toBeUndefined();
  });
});

describe('normalizeCredential', () => {
  it('trims, so a token with a trailing newline is not presented untrimmed on the wire', () => {
    expect(normalizeCredential('rwt_abc\n')).toBe('rwt_abc');
    expect(normalizeCredential('  rwt_abc  ')).toBe('rwt_abc');
  });

  it('treats an empty or whitespace-only value as ABSENT, not as a credential', () => {
    expect(normalizeCredential('')).toBeUndefined();
    expect(normalizeCredential('   ')).toBeUndefined();
    expect(normalizeCredential(undefined)).toBeUndefined();
  });

  it('leaves a normal token untouched', () => {
    expect(normalizeCredential('rwt_GMY6I8')).toBe('rwt_GMY6I8');
  });
});

describe('an ESP32 as the radio', () => {
  function esphome(extra: NodeJS.ProcessEnv) {
    const radio = loadConfig({ ...baseEnv(), MATTER_BLE_SOURCE: 'esphome', ...extra }).bleRadio;
    return radio?.kind === 'esphome' ? radio.esphome : undefined;
  }
  it('parses the selected host and default port', () => {
    expect(esphome({ MATTER_BLE_ESPHOME_HOST: 'esp32-ble.example.net' })).toEqual({ host: 'esp32-ble.example.net', port: 6053 });
  });
  it('parses host and port and decodes the encryption key', () => {
    expect(esphome({ MATTER_BLE_ESPHOME_HOST: '192.0.2.31:6054', MATTER_BLE_ESPHOME_KEY: 'c2VudGluZWwtZm9yLU1BVFRFUl9CTEVfRVNQSE9NRV8=' }))
      .toMatchObject({ host: '192.0.2.31', port: 6054, encryptionKey: expect.any(Uint8Array) });
  });
  it('refuses malformed selected host, key or missing host', () => {
    expect(() => esphome({ MATTER_BLE_ESPHOME_HOST: 'http://esp32/api' })).toThrowError(/MATTER_BLE_ESPHOME_HOST/);
    expect(() => esphome({ MATTER_BLE_ESPHOME_HOST: 'esp32', MATTER_BLE_ESPHOME_KEY: 'c2hvcnQ=' })).toThrowError(/32 bytes/);
    expect(() => esphome({})).toThrowError(/MATTER_BLE_SOURCE.*MATTER_BLE_ESPHOME_HOST/);
  });
});

describe('MATTER_LOG_LEVEL — the knob that decides whether a failed commissioning can be read at all', () => {
  it('defaults to notice to keep routine Matter traffic out of production logs', () => {
    expect(loadConfig(baseEnv()).matterLogLevel).toBe('notice');
  });

  it('reads MATTER_LOG_LEVEL, case-insensitively, as the sibling knobs do', () => {
    expect(loadConfig({ ...baseEnv(), MATTER_LOG_LEVEL: 'debug' }).matterLogLevel).toBe('debug');
    expect(loadConfig({ ...baseEnv(), MATTER_LOG_LEVEL: 'DEBUG' }).matterLogLevel).toBe('debug');
    expect(loadConfig({ ...baseEnv(), MATTER_LOG_LEVEL: 'Warn' }).matterLogLevel).toBe('warn');
  });

  it('accepts every level matter.js actually has, so the knob cannot promise one it drops', () => {
    for (const level of ['debug', 'info', 'notice', 'warn', 'error', 'fatal'] as const) {
      expect(loadConfig({ ...baseEnv(), MATTER_LOG_LEVEL: level }).matterLogLevel).toBe(level);
    }
  });

  it('treats an empty value as the default, because an unset parameter arrives as ""', () => {
    expect(loadConfig({ ...baseEnv(), MATTER_LOG_LEVEL: '' }).matterLogLevel).toBe('notice');
  });

  it('refuses a level it does not recognise, naming the variable', () => {
    expect(() => loadConfig({ ...baseEnv(), MATTER_LOG_LEVEL: 'verbose' })).toThrowError(/MATTER_LOG_LEVEL/);
    expect(() => loadConfig({ ...baseEnv(), MATTER_LOG_LEVEL: 'trace' })).toThrowError(ConfigError);
  });
});
