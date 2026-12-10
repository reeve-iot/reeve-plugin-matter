import { execFile, spawn, type ChildProcess } from 'node:child_process';
import { createSocket } from 'node:dgram';
import { promisify } from 'node:util';

import { CHIP_CONTAINER_LABEL, CHIP_IMAGE_PLATFORM, chipImage } from './chipImage.js';

const run = promisify(execFile);

const DISCRIMINATOR_SPACE = 4096;
const DEFAULT_PASSCODE = 20202021;
const PIPE_PATH = '/tmp/reeve-chip-pipe';
const KVS_PATH = '/tmp/reeve-chip-kvs';
const READY_TIMEOUT_MS = 60_000;
const LOG_TAIL_CHARS = 4_000;
const ANSI = /\x1b\[[0-9;]*m/g;
const QR_LINE = /SetupQRCode: \[(MT:[^\]]+)\]/;

export interface ChipDeviceSpec {
  readonly app: string;
  readonly args?: readonly string[];
  readonly pipe?: boolean;
}

let allocated = 0;
const discriminatorBase = Math.floor(Math.random() * DISCRIMINATOR_SPACE);

function nextDiscriminator(): number {
  const discriminator = (discriminatorBase + allocated) % DISCRIMINATOR_SPACE;
  allocated += 1;
  return discriminator;
}

async function freeUdpPort(): Promise<number> {
  const socket = createSocket({ type: 'udp6' });
  await new Promise<void>((resolve, reject) => {
    socket.once('error', reject);
    socket.bind(0, '::', () => resolve());
  });
  const { port } = socket.address();
  await new Promise<void>(resolve => socket.close(() => resolve()));
  return port;
}

export class ChipDevice {
  readonly #follower: ChildProcess;
  #output = '';
  #exited = false;
  readonly #waiters = new Set<() => void>();

  private constructor(
    readonly container: string,
    readonly discriminator: number,
    readonly passcode: number,
    readonly port: number,
    readonly hasPipe: boolean,
  ) {
    this.#follower = spawn('docker', ['logs', '--follow', container], { stdio: ['ignore', 'pipe', 'pipe'] });
    const append = (chunk: Buffer): void => {
      this.#output += chunk.toString('utf8').replace(ANSI, '');
      this.#notify();
    };
    this.#follower.stdout!.on('data', append);
    this.#follower.stderr!.on('data', append);
    this.#follower.once('exit', () => {
      this.#exited = true;
      this.#notify();
    });
  }

  static async start(spec: ChipDeviceSpec): Promise<ChipDevice> {
    const discriminator = nextDiscriminator();
    const port = await freeUdpPort();
    const container = `reeve-chip-${process.pid}-${allocated}`;
    const hasPipe = spec.pipe ?? false;
    await run('docker', [
      'run', '--detach', '--name', container,
      '--label', CHIP_CONTAINER_LABEL,
      '--platform', CHIP_IMAGE_PLATFORM,
      '--network', 'host',
      '--entrypoint', `/root/apps/${spec.app}`,
      chipImage(),
      ...(spec.args ?? []),
      '--discriminator', String(discriminator),
      '--passcode', String(DEFAULT_PASSCODE),
      '--secured-device-port', String(port),
      '--KVS', KVS_PATH,
      ...(hasPipe ? ['--app-pipe', PIPE_PATH] : []),
    ]);
    const device = new ChipDevice(container, discriminator, DEFAULT_PASSCODE, port, hasPipe);
    try {
      await device.waitForLog(QR_LINE, 'the device to print its setup payload', READY_TIMEOUT_MS);
    } catch (error) {
      await device.remove();
      throw error;
    }
    return device;
  }

  get qrPayload(): string {
    const match = QR_LINE.exec(this.#output);
    if (match === null) throw new Error(`${this.container} printed no setup QR payload`);
    return match[1]!;
  }

  log(): string {
    return this.#output;
  }

  async waitForLog(pattern: RegExp, what: string, timeoutMs: number): Promise<RegExpExecArray> {
    const deadline = Date.now() + timeoutMs;
    for (;;) {
      const match = pattern.exec(this.#output);
      if (match !== null) return match;
      if (this.#exited) {
        throw new Error(`${this.container} stopped before ${what}. Log tail:\n${this.#tail()}`);
      }
      const remaining = deadline - Date.now();
      if (remaining <= 0) {
        throw new Error(`timed out waiting for ${what} on ${this.container}. Log tail:\n${this.#tail()}`);
      }
      await this.#nextOutput(remaining);
    }
  }

  async pipe(command: Readonly<Record<string, unknown>>): Promise<void> {
    if (!this.hasPipe) throw new Error(`${this.container} was started without an app pipe`);
    await run('docker', [
      'exec', this.container, 'sh', '-c', `printf '%s\\n' "$1" > ${PIPE_PATH}`, 'sh', JSON.stringify(command),
    ]);
  }

  async remove(): Promise<void> {
    await run('docker', ['rm', '--force', this.container]).catch(() => undefined);
    this.#follower.kill();
  }

  #tail(): string {
    return this.#output.slice(-LOG_TAIL_CHARS);
  }

  #notify(): void {
    for (const wake of [...this.#waiters]) wake();
  }

  #nextOutput(timeoutMs: number): Promise<void> {
    return new Promise(resolve => {
      const wake = (): void => {
        clearTimeout(timer);
        this.#waiters.delete(wake);
        resolve();
      };
      const timer = setTimeout(wake, timeoutMs);
      this.#waiters.add(wake);
    });
  }
}
