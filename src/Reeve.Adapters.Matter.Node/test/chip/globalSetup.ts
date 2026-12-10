import { execFile } from 'node:child_process';
import { promisify } from 'node:util';

import { CHIP_IMAGE_ENV, CHIP_IMAGE_PLATFORM, chipImage } from './chipImage.js';

const run = promisify(execFile);

export class ChipHarnessUnavailableError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ChipHarnessUnavailableError';
  }
}

function outputOf(error: unknown): string {
  const { stderr, stdout, message } = error as { stderr?: string; stdout?: string; message?: string };
  return [stderr, stdout, message].filter(Boolean).join('\n');
}

export default async function setup(): Promise<void> {
  const image = chipImage();
  try {
    await run('docker', ['version', '--format', '{{.Server.Version}}']);
  } catch (error) {
    throw new ChipHarnessUnavailableError(
      `the CHIP device suite needs a running Docker daemon reachable by the docker CLI: ${outputOf(error)}`,
    );
  }
  try {
    await run('docker', ['run', '--rm', '--platform', CHIP_IMAGE_PLATFORM, '--entrypoint', '/bin/true', image], {
      maxBuffer: 16 * 1024 * 1024,
    });
  } catch (error) {
    const output = outputOf(error);
    if (/exec format error/i.test(output)) {
      throw new ChipHarnessUnavailableError(
        `${image} is built for ${CHIP_IMAGE_PLATFORM} only and this machine cannot run it. On an amd64 machine register `
          + 'the arm64 emulator once per boot with: docker run --privileged --rm tonistiigi/binfmt --install arm64',
      );
    }
    throw new ChipHarnessUnavailableError(
      `could not start ${image} (set ${CHIP_IMAGE_ENV} to use another image): ${output}`,
    );
  }
}
