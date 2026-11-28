export type BorderRouterFailure = 'unreachable' | 'unauthorized' | 'unexpected-response' | 'untrusted';

export type BorderRouterResult<T> =
  | { readonly ok: true; readonly value: T }
  | { readonly ok: false; readonly failure: BorderRouterFailure };

export interface BorderRouterNodeState {
  readonly role: string;
  readonly networkName?: string;
  readonly routerCount?: number;
  readonly childCount?: number;
  readonly version?: string;
  readonly borderAgentId?: string;
  readonly extendedPanId?: string;
}

export type BorderRouterTransport = 'rest' | 'https' | 'proxy' | 'ssh';

export interface BorderRouterClient {
  readonly transport: BorderRouterTransport;
  activeDataset(): Promise<BorderRouterResult<string | undefined>>;
  nodeState(): Promise<BorderRouterResult<BorderRouterNodeState>>;
  borderAgentId(): Promise<BorderRouterResult<string>>;
}
