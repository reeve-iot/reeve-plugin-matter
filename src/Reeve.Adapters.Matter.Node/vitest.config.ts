import { defineConfig } from 'vitest/config';

const SOCKET_SEAM = 'test/mdnsSocket.test.ts';

export default defineConfig({
  test: {
    testTimeout: 10_000,
    environment: 'node',
    coverage: {
      reporter: ['text', ['lcov', { projectRoot: '../..' }]],
      include: ['src/**/*.ts'],
    },
    projects: [
      {
        extends: true,
        test: { name: 'unit', include: ['test/**/*.test.ts'], exclude: ['test/e2e/**', 'test/chip/**', SOCKET_SEAM] },
      },
      {
        extends: true,
        test: { name: 'socket-seam', include: [SOCKET_SEAM], server: { deps: { inline: ['@matter/nodejs'] } } },
      },
    ],
  },
});
