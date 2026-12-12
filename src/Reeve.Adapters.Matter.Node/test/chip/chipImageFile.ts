import { execFile } from 'node:child_process';
import { promisify } from 'node:util';

import { CHIP_IMAGE_PLATFORM, chipImage } from './chipImage.js';

const run = promisify(execFile);

const MAX_FILE_BYTES = 16 * 1024 * 1024;

export async function readChipImageFile(path: string): Promise<Uint8Array<ArrayBuffer>> {
  const { stdout } = await run(
    'docker',
    ['run', '--rm', '--platform', CHIP_IMAGE_PLATFORM, '--entrypoint', 'cat', chipImage(), path],
    { encoding: 'buffer', maxBuffer: MAX_FILE_BYTES },
  );
  return new Uint8Array(stdout);
}
