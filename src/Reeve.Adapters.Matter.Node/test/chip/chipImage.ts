export const CHIP_IMAGE_ENV = 'MATTER_CHIP_IMAGE';

export const PINNED_CHIP_IMAGE =
  'connectedhomeip/chip-cert-bins:5de501020570e0d9d3fd1facd65e0775790e2b44'
  + '@sha256:3778a97b2a340dadabe79a7983e30ee6d13c564adef17c9d3084eaab508ff86c';

export const CHIP_IMAGE_PLATFORM = 'linux/arm64';

export const CHIP_CONTAINER_LABEL = 'dev.reeve.matter.chip-harness';

export const CHIP_RUN_ID = 'chipRunId';

declare module 'vitest' {
  export interface ProvidedContext {
    chipRunId: string;
  }
}

export function chipImage(env: NodeJS.ProcessEnv = process.env): string {
  const override = env[CHIP_IMAGE_ENV];
  return override === undefined || override === '' ? PINNED_CHIP_IMAGE : override;
}
