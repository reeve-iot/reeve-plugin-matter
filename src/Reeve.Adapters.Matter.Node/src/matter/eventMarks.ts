import type { StorageManager } from '@matter/general';

import type { LogSink } from './environment.js';

const CONTEXT = 'reeve-event-marks';
const KEY = 'forwarded';
const WRITE_WINDOW_MS = 45_000;

export interface EventMarkStore {
  get(nodeId: bigint): bigint | undefined;
  set(nodeId: bigint, eventNumber: bigint): void;
  delete(nodeId: bigint): void;
  close?(): Promise<void>;
}

export function inMemoryEventMarkStore(): EventMarkStore {
  const marks = new Map<bigint, bigint>();
  return {
    get: nodeId => marks.get(nodeId),
    set: (nodeId, eventNumber) => {
      marks.set(nodeId, eventNumber);
    },
    delete: nodeId => marks.delete(nodeId),
    close: async () => undefined,
  };
}

export async function createEventMarkStore(
  storage: StorageManager,
  log: LogSink,
): Promise<EventMarkStore> {
  const context = storage.createContext(CONTEXT);
  const marks = new Map<bigint, bigint>();

  try {
    const stored = await context.get<string>(KEY, '');
    if (stored !== '') {
      for (const [node, mark] of Object.entries(JSON.parse(stored) as Record<string, string>)) {
        marks.set(BigInt(node), BigInt(mark));
      }
    }
  } catch (error) {
    log('warn', 'the forwarded-event marks could not be read; starting from none', {
      error: String(error),
      consequence: 'each node may replay its buffered events once',
    });
  }

  let writeTimer: NodeJS.Timeout | undefined;

  const flush = async (): Promise<void> => {
    if (writeTimer === undefined) return;
    clearTimeout(writeTimer);
    writeTimer = undefined;
    const snapshot: Record<string, string> = {};
    for (const [node, mark] of marks) snapshot[node.toString()] = mark.toString();
    try {
      await context.set(KEY, JSON.stringify(snapshot));
    } catch (error) {
      log('warn', 'the forwarded-event marks could not be written', { error: String(error) });
    }
  };

  const schedule = (): void => {
    if (writeTimer === undefined) {
      writeTimer = setTimeout(() => void flush(), WRITE_WINDOW_MS);
      writeTimer.unref();
    }
  };

  return {
    get: nodeId => marks.get(nodeId),
    set: (nodeId, eventNumber) => {
      const seen = marks.get(nodeId);
      if (seen !== undefined && eventNumber <= seen) {
        return;
      }
      marks.set(nodeId, eventNumber);
      schedule();
    },
    delete: nodeId => {
      if (marks.delete(nodeId)) schedule();
    },
    close: flush,
  };
}
