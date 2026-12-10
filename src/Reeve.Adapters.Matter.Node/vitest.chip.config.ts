import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    include: ['test/chip/**/*.chip.test.ts'],
    globalSetup: ['test/chip/globalSetup.ts'],
    environment: 'node',
    fileParallelism: false,
    testTimeout: 120_000,
    hookTimeout: 240_000,
    silent: 'passed-only',
  },
});
