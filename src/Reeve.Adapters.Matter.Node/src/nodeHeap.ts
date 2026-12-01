/**
 * The one Node.js option the adapter's configuration can influence: the size of V8's old space.
 *
 * Node applies `NODE_OPTIONS` before any adapter code runs, and it accepts `--require`, `--import`, `--inspect` and other
 * options that run code or open a debugger. So the adapter takes no Node options from its configuration at all. The
 * `maxOldSpaceMb` workload parameter is a number, and the image's entrypoint turns the flag decided here into the single
 * `--max-old-space-size` argument it starts the adapter with.
 *
 * The `nodeOptions` parameter of releases before 2.0.0 still reaches the adapter, as `MATTER_LEGACY_NODE_OPTIONS`, so a
 * stored `--max-old-space-size=N` can be carried over. Nothing else in it is ever passed to Node.
 */

export const MAX_OLD_SPACE_ENV = 'MATTER_MAX_OLD_SPACE_MB';

export const LEGACY_NODE_OPTIONS_ENV = 'MATTER_LEGACY_NODE_OPTIONS';

export const MIN_OLD_SPACE_MB = 128;

export const MAX_OLD_SPACE_MB = 8192;

/** Old space follows the container memory limit, as the image's `NODE_OPTIONS` default did before 2.0.0. */
export const AUTOMATIC_HEAP_FLAG = '--max-old-space-size-percentage=33';

/** The default of the `nodeOptions` parameter before 2.0.0, which means the same as the automatic setting. */
const LEGACY_DEFAULT = '--max-old-space-size-percentage=33';

const LEGACY_HEAP_SIZE = /^--max-old-space-size=(\d{1,6})$/;

export class HeapConfigError extends Error {}

export interface HeapWarning {
  readonly message: string;
  readonly fields: Record<string, unknown>;
}

export interface HeapDecision {
  /** Exactly `--max-old-space-size=<n>` or {@link AUTOMATIC_HEAP_FLAG}; never anything taken from the environment. */
  readonly flag: string;
  readonly source: 'automatic' | 'maxOldSpaceMb' | 'nodeOptions';
  readonly warnings: readonly HeapWarning[];
}

export function heapFlagFor(megabytes: number): string {
  if (!Number.isInteger(megabytes) || megabytes < MIN_OLD_SPACE_MB || megabytes > MAX_OLD_SPACE_MB) {
    throw new HeapConfigError(`an old space of ${megabytes} MiB is outside ${MIN_OLD_SPACE_MB}..${MAX_OLD_SPACE_MB}`);
  }
  return `--max-old-space-size=${megabytes}`;
}

function configuredMegabytes(env: NodeJS.ProcessEnv): number | undefined {
  const raw = env[MAX_OLD_SPACE_ENV]?.trim() ?? '';
  if (raw === '' || raw === '0') return undefined;
  const parsed = /^\d{1,6}$/.test(raw) ? Number(raw) : Number.NaN;
  if (!Number.isInteger(parsed) || parsed < MIN_OLD_SPACE_MB || parsed > MAX_OLD_SPACE_MB) {
    throw new HeapConfigError(
      `${MAX_OLD_SPACE_ENV} (maxOldSpaceMb) must be 0 for automatic or a whole number of MiB from ${MIN_OLD_SPACE_MB} ` +
        `to ${MAX_OLD_SPACE_MB}, got "${raw}"`,
    );
  }
  return parsed;
}

/**
 * Names the options in an ignored `nodeOptions` value for the log, without their values: a value can be a path, code
 * passed to `--eval`, or anything else an operator pasted.
 */
function optionNames(legacy: string): string[] {
  return legacy
    .split(/\s+/)
    .filter(token => token.startsWith('-'))
    .map(token => /^-{1,2}[A-Za-z0-9][A-Za-z0-9_-]{0,63}/.exec(token)?.[0] ?? '(unreadable)')
    .slice(0, 16);
}

export function decideHeapFlag(env: NodeJS.ProcessEnv): HeapDecision {
  const configured = configuredMegabytes(env);
  const legacy = env[LEGACY_NODE_OPTIONS_ENV]?.trim() ?? '';
  const warnings: HeapWarning[] = [];

  if (legacy !== '' && legacy !== LEGACY_DEFAULT) {
    const carried = LEGACY_HEAP_SIZE.exec(legacy);
    const megabytes = carried === null ? undefined : Number(carried[1]);
    if (megabytes === undefined) {
      warnings.push({
        message:
          'nodeOptions is no longer passed to Node.js and its value is ignored — set maxOldSpaceMb for the heap size ' +
          'and clear nodeOptions',
        fields: { ignoredOptions: optionNames(legacy), length: legacy.length },
      });
    } else if (configured !== undefined) {
      warnings.push({
        message: 'nodeOptions is ignored because maxOldSpaceMb is set — clear nodeOptions',
        fields: { maxOldSpaceMb: configured, ignoredOptions: ['--max-old-space-size'] },
      });
    } else if (megabytes < MIN_OLD_SPACE_MB || megabytes > MAX_OLD_SPACE_MB) {
      warnings.push({
        message:
          `nodeOptions asks for an old space outside ${MIN_OLD_SPACE_MB}..${MAX_OLD_SPACE_MB} MiB, so it is ignored and ` +
          'the heap follows the container memory limit — set maxOldSpaceMb and clear nodeOptions',
        fields: { requestedMb: megabytes },
      });
    } else {
      warnings.push({
        message:
          'carrying the --max-old-space-size of nodeOptions over — set maxOldSpaceMb to the same value and clear ' +
          'nodeOptions, which a later release removes',
        fields: { maxOldSpaceMb: megabytes },
      });
      return { flag: heapFlagFor(megabytes), source: 'nodeOptions', warnings };
    }
  }

  if (configured !== undefined) return { flag: heapFlagFor(configured), source: 'maxOldSpaceMb', warnings };
  return { flag: AUTOMATIC_HEAP_FLAG, source: 'automatic', warnings };
}
