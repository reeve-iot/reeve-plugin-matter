import type { BorderRouterPayload } from './meshcop.js';
import type { RouteDiagnostic } from './routeCheck.js';

export type ThreadSourceKind = 'none' | 'dataset' | 'imported' | 'border-router';

export interface ThreadHeartbeat {
  readonly source: ThreadSourceKind;
  readonly transport?: string;
  readonly isOnline: boolean;
  readonly networkName?: string;
  readonly role?: string;
  readonly routerCount?: number;
  readonly childCount?: number;
  readonly otbrVersion?: string;
  readonly error?: string;
  readonly errorReason?: string;
  readonly borderRouters?: readonly BorderRouterPayload[];
  readonly configuredExtendedPanId?: string;
  readonly configuredBorderAgentId?: string;
  readonly routeDiagnostic?: RouteDiagnostic;
}

export interface ThreadStatusPayload {
  readonly isOnline: boolean;
  readonly source: ThreadSourceKind;
  readonly transport?: string;
  readonly error?: string;
  readonly errorReason?: string;
  readonly networkName?: string;
  readonly otbrVersion?: string;
  readonly routerCount?: number;
  readonly childCount?: number;
  readonly role?: string;
  readonly borderRouters?: readonly BorderRouterPayload[];
  readonly configuredExtendedPanId?: string;
  readonly configuredBorderAgentId?: string;
  readonly routeDiagnostic?: RouteDiagnostic;
  readonly timestamp: string;
}

export function toThreadStatusPayload(heartbeat: ThreadHeartbeat, timestampIso: string): ThreadStatusPayload {
  return {
    isOnline: heartbeat.isOnline,
    source: heartbeat.source,
    ...(heartbeat.transport === undefined ? {} : { transport: heartbeat.transport }),
    ...(heartbeat.error === undefined ? {} : { error: heartbeat.error }),
    ...(heartbeat.errorReason === undefined ? {} : { errorReason: heartbeat.errorReason }),
    ...(heartbeat.networkName === undefined ? {} : { networkName: heartbeat.networkName }),
    ...(heartbeat.otbrVersion === undefined ? {} : { otbrVersion: heartbeat.otbrVersion }),
    ...(heartbeat.routerCount === undefined ? {} : { routerCount: heartbeat.routerCount }),
    ...(heartbeat.childCount === undefined ? {} : { childCount: heartbeat.childCount }),
    ...(heartbeat.role === undefined ? {} : { role: heartbeat.role }),
    ...(heartbeat.borderRouters === undefined ? {} : { borderRouters: heartbeat.borderRouters }),
    ...(heartbeat.configuredExtendedPanId === undefined
      ? {}
      : { configuredExtendedPanId: heartbeat.configuredExtendedPanId }),
    ...(heartbeat.configuredBorderAgentId === undefined
      ? {}
      : { configuredBorderAgentId: heartbeat.configuredBorderAgentId }),
    ...(heartbeat.routeDiagnostic === undefined ? {} : { routeDiagnostic: heartbeat.routeDiagnostic }),
    timestamp: timestampIso,
  };
}
