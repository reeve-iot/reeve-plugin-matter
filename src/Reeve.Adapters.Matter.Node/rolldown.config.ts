import { defineConfig, type Plugin } from 'rolldown';
import { bundledPackages } from './scripts/third-party-notices.ts';

const BUN_STUB = '\0bun-stub';

const stubBunBuiltins: Plugin = {
  name: 'stub-bun-builtins',
  resolveId: id => (id.startsWith('bun:') ? BUN_STUB : null),
  load: id => (id === BUN_STUB ? 'export const Database = undefined; export const constants = {};' : null),
};

export default defineConfig([
  {
    input: 'src/main.ts',
    platform: 'node',
    external: [/^node:/],
    plugins: [stubBunBuiltins, bundledPackages('packages.json')],
    output: { file: 'bundle/main.mjs', format: 'esm', codeSplitting: false, keepNames: true },
  },
  {
    // Run by entrypoint.sh before the adapter. It bundles only the adapter's own code, so it adds no third-party notice.
    input: 'src/nodeFlagsMain.ts',
    platform: 'node',
    external: [/^node:/, /^[^./]/],
    output: { file: 'bundle/node-flags.mjs', format: 'esm', codeSplitting: false },
  },
]);
