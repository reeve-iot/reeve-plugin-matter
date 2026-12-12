import { execFile } from 'node:child_process';
import { promisify } from 'node:util';

import { inject } from 'vitest';

import { CHIP_CONTAINER_LABEL, CHIP_IMAGE_PLATFORM, CHIP_RUN_ID, chipImage } from './chipImage.js';

const run = promisify(execFile);

const CHIP_TOOL = '/root/apps/chip-tool';
const STORAGE_DIRECTORY = '/root/reeve-chip-tool';
const ANSI = /\x1b\[[0-9;]*m/g;
const COMMAND_TIMEOUT_MS = 180_000;
const CLIENT_GRACE_MS = 10_000;
const MAX_OUTPUT_BYTES = 64 * 1024 * 1024;
const OUTPUT_TAIL_CHARS = 4_000;

const DNS_SD_SETUP = [
  'mkdir -p /run/dbus "$1"',
  'dbus-daemon --system --fork',
  'printf "[server]\\nuse-ipv6=yes\\n[publish]\\ndisable-publishing=yes\\n" > /etc/avahi/avahi-daemon.conf',
  'avahi-daemon --daemonize --no-drop-root --no-chroot',
].join(' && ');

let allocated = 0;

export class ChipToolFailure extends Error {
  constructor(readonly args: readonly string[], readonly output: string) {
    super(`chip-tool ${args.join(' ')} failed. Output tail:\n${output.slice(-OUTPUT_TAIL_CHARS)}`);
    this.name = 'ChipToolFailure';
  }
}

export class ChipTool {
  private constructor(readonly container: string) {}

  static async start(): Promise<ChipTool> {
    const runId = inject(CHIP_RUN_ID);
    allocated += 1;
    const container = `reeve-chip-tool-${runId}-${process.pid}-${allocated}`;
    try {
      await run('docker', [
        'run', '--detach', '--name', container,
        '--label', `${CHIP_CONTAINER_LABEL}=${runId}`,
        '--platform', CHIP_IMAGE_PLATFORM,
        '--network', 'host',
        '--entrypoint', 'sleep',
        chipImage(),
        'infinity',
      ]);
      await run('docker', ['exec', container, 'sh', '-c', DNS_SD_SETUP, 'sh', STORAGE_DIRECTORY]);
    } catch (error) {
      await run('docker', ['rm', '--force', container]).catch(() => undefined);
      throw error;
    }
    return new ChipTool(container);
  }

  async run(args: readonly string[], timeoutMs = COMMAND_TIMEOUT_MS): Promise<string> {
    const full = [...args, '--storage-directory', STORAGE_DIRECTORY];
    try {
      const { stdout, stderr } = await run(
        'docker',
        ['exec', this.container, 'timeout', '--foreground', '--signal=KILL', String(Math.ceil(timeoutMs / 1000)), CHIP_TOOL, ...full],
        { timeout: timeoutMs + CLIENT_GRACE_MS, maxBuffer: MAX_OUTPUT_BYTES },
      );
      return `${stdout}${stderr}`.replace(ANSI, '');
    } catch (error) {
      const { stdout, stderr, message } = error as { stdout?: string; stderr?: string; message?: string };
      throw new ChipToolFailure(args, [stdout, stderr, message].filter(Boolean).join('\n').replace(ANSI, ''));
    }
  }

  async pairCode(nodeId: number, code: string): Promise<string> {
    return this.run(['pairing', 'code', String(nodeId), code, '--bypass-attestation-verifier', 'true']);
  }

  async remove(): Promise<void> {
    await run('docker', ['rm', '--force', this.container]).catch(() => undefined);
  }
}
