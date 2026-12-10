import { execFile } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { promisify } from 'node:util';

import type { TestProject } from 'vitest/node';

import { CHIP_CONTAINER_LABEL, CHIP_IMAGE_ENV, CHIP_IMAGE_PLATFORM, CHIP_RUN_ID, chipImage } from './chipImage.js';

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

async function removeContainersOf(runId: string): Promise<void> {
  const { stdout } = await run('docker', ['ps', '--all', '--quiet', '--filter', `label=${CHIP_CONTAINER_LABEL}=${runId}`]);
  const ids = stdout.split(/\s+/).filter(Boolean);
  if (ids.length > 0) await run('docker', ['rm', '--force', ...ids]);
}

export default async function setup(project: TestProject): Promise<() => Promise<void>> {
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
  const runId = randomUUID().slice(0, 8);
  project.provide(CHIP_RUN_ID, runId);
  return () => removeContainersOf(runId);
}
