import { defineConfig } from 'vitest/config';

const discriminatorBase = ((): number => {
  const explicit = Number(process.env['MATTER_E2E_DISCRIMINATOR_BASE']);
  if (Number.isInteger(explicit) && explicit >= 0) return explicit % 4096;
  const jobId = Number(process.env['GITHUB_RUN_ID']);
  if (Number.isInteger(jobId) && jobId > 0) return jobId % 4096;
  return Math.floor(Math.random() * 4096);
})();

export default defineConfig({
  test: {
    include: ['test/e2e/**/*.test.ts'],
    environment: 'node',
    fileParallelism: false,
    env: { MATTER_E2E_DISCRIMINATOR_BASE: String(discriminatorBase) },
    testTimeout: 90_000,
    hookTimeout: 90_000,
    retry: 2,
    silent: 'passed-only',
  },
});
