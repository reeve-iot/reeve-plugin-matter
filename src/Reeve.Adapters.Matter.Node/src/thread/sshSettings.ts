import type { ThreadSourceSetting } from '../config.js';
import { createKeySupplier, readPrivateKey, type SshCredentialSupplier } from './sshCredentials.js';
import { parseHostKeyPin } from './sshHostKey.js';

type SshSetting = Extract<ThreadSourceSetting, { kind: 'borderRouterSsh' }>;

export interface SshTarget {
  readonly host: string;
  readonly port: number;
  readonly username: string;
  readonly hostKeyPin: string;
  readonly credentials: SshCredentialSupplier;
}

export type SshSettingsRead = { readonly ok: true; readonly target: SshTarget } | { readonly ok: false; readonly error: string };

const DEFAULT_PORT = 22;
const HOST = /^(?!-)[A-Za-z0-9._:-]+$/;
const USER = /^[^\s\u0000-\u001f\u007f@]+$/;

export function readSshSettings(setting: SshSetting): SshSettingsRead {
  const refuse = (error: string): SshSettingsRead => ({ ok: false, error });

  if (setting.host === '') return refuse('threadBorderRouterSshHost is not set');
  const host = setting.host.replace(/^\[(.*)\]$/, '$1');
  if (!HOST.test(host)) return refuse('threadBorderRouterSshHost is not a host name or address');

  const port = setting.port === '' ? DEFAULT_PORT : /^\d{1,5}$/.test(setting.port) ? Number(setting.port) : 0;
  if (port < 1 || port > 65_535) return refuse('threadBorderRouterSshPort is not a port');

  if (setting.user === '') return refuse('threadBorderRouterSshUser is not set');
  if (!USER.test(setting.user)) return refuse('threadBorderRouterSshUser is not a user name');

  if (setting.privateKey.trim() === '') return refuse('threadBorderRouterSshPrivateKey is not set');
  const key = readPrivateKey(setting.privateKey);
  if (!key.ok) return refuse(key.reason);

  if (setting.hostKey === '') return refuse('threadBorderRouterSshHostKey is not set; the host key fingerprint is required');
  const hostKeyPin = parseHostKeyPin(setting.hostKey);
  if (hostKeyPin === undefined) return refuse('threadBorderRouterSshHostKey is not a SHA256:<base64> fingerprint');

  return { ok: true, target: { host, port, username: setting.user, hostKeyPin, credentials: createKeySupplier(key.pem) } };
}
