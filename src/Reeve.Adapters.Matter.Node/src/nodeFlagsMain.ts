/**
 * Run by the image's entrypoint before the adapter: prints the one heap flag the adapter is started with on stdout and
 * logs on stderr. A `maxOldSpaceMb` that is out of range exits with 78, like any other configuration the adapter refuses.
 */
import { decideHeapFlag, HeapConfigError } from './nodeHeap.js';
import { logLine } from './logLine.js';

try {
  const decision = decideHeapFlag(process.env);
  for (const warning of decision.warnings) process.stderr.write(`${logLine('warn', warning.message, warning.fields)}\n`);
  process.stdout.write(`${decision.flag}\n`);
} catch (error) {
  if (!(error instanceof HeapConfigError)) throw error;
  process.stderr.write(`${logLine('error', 'refusing to start', { reason: error.message })}\n`);
  process.exitCode = 78;
}
