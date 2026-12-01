import { LogLevel, Logger } from '@matter/main';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { REDACTION_EXCLUDED_MARKERS, bridgedLevelOf, installLogBridge, levelNameOf, redactSecrets } from '../src/matter/environment.js';

describe('levelNameOf', () => {
  it('maps FATAL to error, not to info', () => {
    expect(levelNameOf(LogLevel.FATAL)).toBe('error');
    expect(levelNameOf(LogLevel.ERROR)).toBe('error');
  });

  it('maps the middle and lower levels honestly', () => {
    expect(levelNameOf(LogLevel.WARN)).toBe('warn');
    expect(levelNameOf(LogLevel.NOTICE)).toBe('info');
    expect(levelNameOf(LogLevel.INFO)).toBe('info');
    expect(levelNameOf(LogLevel.DEBUG)).toBe('info');
  });

  it('defaults to info rather than throwing when matter.js hands over no level', () => {
    expect(levelNameOf(undefined)).toBe('info');
  });

  it('does not read severity out of the message text', () => {
    expect(levelNameOf(LogLevel.INFO)).toBe('info');
  });
});

describe('bridgedLevelOf', () => {
  const retransmit = (cause: string, errno = 'ENETUNREACH'): string =>
    `MessageExchange Error retransmitting •unsecured#ddd6d63ebd65f6c6⇵d525✉038a74d7: [${cause}] send ${errno} fda1::1:5540`;

  it('demotes a retransmit that fails on an unroutable address to debug', () => {
    expect(bridgedLevelOf(LogLevel.WARN, retransmit('network-unreachable'))).toBe('debug');
    expect(bridgedLevelOf(LogLevel.WARN, retransmit('address-unreachable', 'EHOSTUNREACH'))).toBe('debug');
  });

  it('keeps any other retransmit failure, and any other warning, at warn', () => {
    expect(bridgedLevelOf(LogLevel.WARN, retransmit('permission-denied'))).toBe('warn');
    expect(bridgedLevelOf(LogLevel.WARN, 'PeerConnection General connection error: [network-unreachable]')).toBe('warn');
  });

  it('never lowers an error', () => {
    expect(bridgedLevelOf(LogLevel.ERROR, retransmit('network-unreachable'))).toBe('error');
  });
});

describe('redactSecrets', () => {
  it('drops a line carrying fabric key material', () => {
    for (const secret of [
      'commissioning options { identityProtectionKey: 0x0011… }',
      'operationalIdentityProtectionKey=deadbeef',
      'rootKeyPair loaded',
      'icd checkInKey rotated',
      'privateKey imported',
    ]) {
      expect(redactSecrets(secret), secret).toContain('redacted');
      expect(redactSecrets(secret), secret).not.toContain('deadbeef');
    }
  });

  it('drops a line carrying setup or network credentials', () => {
    for (const secret of [
      'passcode=20202021',
      'setupPin generated',
      'pakePasscodeVerifier computed',
      'wifiCredentials { ssid: home }',
      'wifiPassphrase=hunter2',
      'passphrase accepted',
      'networkKey rotated',
      'operationalDataset=0e080000…',
    ]) {
      expect(redactSecrets(secret), secret).toContain('redacted');
      expect(redactSecrets(secret), secret).not.toContain('hunter2');
    }
  });

  it('does NOT drop benign lines that merely mention an excluded marker', () => {
    const benign = [
      'OperationalCredentialsServer addNoc success, adminVendorId 65521',
      'removing fabric credentials for index 2',
      'WiFi network configured on endpoint 0',
      'wifi scan produced 4 results',
      'dataset configured, pending dataset cleared',
      'Thread dataset committed',
    ];
    for (const line of benign) {
      expect(redactSecrets(line), line).toBe(line);
    }
  });

  it('keeps the exclusion list honest — each excluded marker must appear in a benign line', () => {
    for (const marker of REDACTION_EXCLUDED_MARKERS) {
      const line = `a benign line mentioning ${marker} and nothing secret`;
      expect(redactSecrets(line), marker).toBe(line);
    }
  });

  it('names which marker fired, so the drop can be diagnosed without the payload', () => {
    expect(redactSecrets('identityProtectionKey here')).toContain('identityprotectionkey');
  });

  it('no marker collides with a matter.js LOG FACILITY name', () => {
    const facilities = [
      'OperationalCredentials',
      'OperationalCredentialsServer',
      'GeneralCommissioning',
      'CommissioningClient',
      'CommissioningServer',
      'NetworkCommissioning',
      'WiFiNetworkCommissioning',
      'ThreadNetworkCommissioning',
      'FabricManager',
      'FabricAuthority',
      'CertificateAuthority',
      'GroupKeyManagement',
      'IcdClient',
      'IcdManagement',
      'MdnsService',
      'SessionManager',
      'ExchangeManager',
    ];
    for (const facility of facilities) {
      const line = `${facility} something ordinary happened`;
      expect(redactSecrets(line), facility).toBe(line);
    }
  });
});

describe('installLogBridge — the level an operator can now choose', () => {
  const lines: { level: string; message: string }[] = [];
  const sink = ((level: string, message: string) => lines.push({ level, message })) as never;

  beforeEach(() => {
    lines.length = 0;
  });

  afterEach(() => {
    installLogBridge(sink, 'info');
  });

  it('maps every name the config accepts onto matter.js own level', () => {
    for (const [name, level] of [
      ['debug', LogLevel.DEBUG],
      ['info', LogLevel.INFO],
      ['notice', LogLevel.NOTICE],
      ['warn', LogLevel.WARN],
      ['error', LogLevel.ERROR],
      ['fatal', LogLevel.FATAL],
    ] as const) {
      installLogBridge(sink, name);
      expect(Logger.level, name).toBe(level);
    }
  });

  it('allows the quieter NOTICE level for routine Matter traffic', () => {
    installLogBridge(sink, 'notice');
    expect(Logger.level).toBe(LogLevel.NOTICE);
  });

  it('says so, at warn, when the level is raised past INFO', () => {
    installLogBridge(sink, 'debug');

    const raised = lines.filter(line => line.level === 'warn' && /MATTER_LOG_LEVEL/.test(line.message));
    expect(raised).toHaveLength(1);
  });

  it('routes the unreachable-peer retransmit warning of matter.js to debug and leaves other warnings alone', () => {
    installLogBridge(sink, 'info');
    lines.length = 0;

    const logger = Logger.get('MessageExchange');
    logger.warn('Error retransmitting •unsecured#ddd6d63ebd65f6c6⇵d525: [network-unreachable] send ENETUNREACH fda1::1:5540');
    logger.warn('Some other warning');

    expect(lines.find(line => line.message.includes('Error retransmitting'))?.level).toBe('debug');
    expect(lines.find(line => line.message.includes('Some other warning'))?.level).toBe('warn');
  });

  it('withholds the fields of every Invoke and Write matter.js logs, named or raw', () => {
    installLogBridge(sink, 'info');
    lines.length = 0;

    const logger = Logger.get('ClientInteraction');
    logger.info('Invoke', '»', '0.networkCommissioning.addOrUpdateWiFiNetwork with ssid: 686f6d65 credentials: 68756e7465723270617373');
    logger.info('Write', '»', { attributes: [{ value: '313233343536' }] });
    Logger.get('InteractionServer').info('Invoke (final)', 'doorLock.setCredential credentialData: 31323334');
    logger.info('Read', '»', 'basicInformation.vendorName');

    const text = lines.map(line => line.message).join('\n');
    expect(text).not.toContain('68756e7465723270617373');
    expect(text).not.toContain('313233343536');
    expect(text).not.toContain('31323334');
    expect(text).toContain('ClientInteraction Invoke (its paths and fields are withheld');
    expect(text).toContain('ClientInteraction Write (its paths and fields are withheld');
    expect(text).toContain('InteractionServer Invoke (final) (its paths and fields are withheld');
    expect(text).toContain('basicInformation.vendorName');
  });

  it('withholds a command line matter.js logs lazily, and a written attribute value', () => {
    installLogBridge(sink, 'debug');
    lines.length = 0;

    Logger.get('InteractionServer').info(() => ['Write', '«', 'networkCommissioning.wiFi value: 68756e74657232']);
    Logger.get('AttributeWriteResponse').debug(() => 'Writing attribute 0/accessControl/acl=[{"secret":"68756e74657232"}]');
    Logger.get('InteractionServer').info(() => ['Read', '«', 'basicInformation.vendorName']);

    const text = lines.map(line => line.message).join('\n');
    expect(text).not.toContain('68756e74657232');
    expect(text).toContain('InteractionServer Write (its paths and fields are withheld');
    expect(text).toContain('AttributeWriteResponse Writing attribute (its path and value are withheld');
    expect(text).toContain('basicInformation.vendorName');
  });

  it('leaves lines that only start like a command alone', () => {
    installLogBridge(sink, 'debug');
    lines.length = 0;

    Logger.get('ClientInteraction').debug('Invoke request for timed interaction on', 'exchange 7');

    expect(lines.map(line => line.message).join('\n')).toContain('Invoke request for timed interaction on');
  });

  it('says nothing at INFO or quieter, so an ordinary boot gains no new line', () => {
    for (const name of ['info', 'notice', 'warn', 'error', 'fatal'] as const) {
      lines.length = 0;
      installLogBridge(sink, name);
      expect(lines.filter(line => /MATTER_LOG_LEVEL/.test(line.message)), name).toHaveLength(0);
    }
  });
});
