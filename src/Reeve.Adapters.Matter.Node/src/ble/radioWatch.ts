import type { LogSink } from '../matter/environment.js';
import type { ProxyRadioState } from './proxyProtocol.js';
import { radioFaultHint } from './radioFault.js';

export interface RadioWatchOptions {
  readonly log: LogSink;
  readonly state: () => ProxyRadioState;
  readonly timeoutMs: number;
  readonly adapter: string;
}

export interface RadioWatch {
  observe(state: ProxyRadioState): void;
  stop(): void;
}

export function watchRadioStartup(options: RadioWatchOptions): RadioWatch {
  const { log, state, timeoutMs, adapter } = options;
  let done = state() === 'poweredOn';
  let timer: ReturnType<typeof setTimeout> | undefined;

  const complain = (current: ProxyRadioState, waitedMs: number | undefined): void => {
    log('error', 'the Bluetooth radio is not powered on — this proxy cannot scan or connect', {
      state: current,
      adapter,
      cause: radioFaultHint(current),
      ...(waitedMs === undefined ? {} : { waitedMs }),
    });
  };

  if (!done) {
    timer = setTimeout(() => {
      if (done) return;
      done = true;
      complain(state(), timeoutMs);
    }, timeoutMs);
    timer.unref();
  }

  return {
    observe(next) {
      if (next === 'poweredOn') {
        done = true;
        clearTimeout(timer);
        return;
      }
      if (!done && (next === 'unauthorized' || next === 'unsupported')) {
        done = true;
        clearTimeout(timer);
        complain(next, undefined);
      }
    },
    stop() {
      done = true;
      clearTimeout(timer);
    },
  };
}
