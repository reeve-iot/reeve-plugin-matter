import type { ServerNode } from '@matter/main';

import type { LogSink } from './environment.js';
import { endReasonName } from './webrtcEndReasons.js';

const WEB_RTC_TRANSPORT_REQUESTOR = 0x0554;

export interface InboundSignal {
  readonly command: 'offer' | 'answer' | 'iceCandidates' | 'end';
  readonly sessionId: number | undefined;
  readonly peerNodeId: string | undefined;
  readonly atUtc: string;
}

export interface ArrivedCandidate {
  readonly candidate: string;
  readonly sdpMid: string | null;
  readonly sdpMLineIndex: number | null;
}

export interface CameraSignalArrival {
  readonly command: InboundSignal['command'];
  readonly sessionId: number | undefined;
  readonly peerNodeId: string | undefined;
  readonly sdp?: string;
  readonly candidates?: readonly ArrivedCandidate[];
  readonly reason?: string;
  readonly atUtc: string;
}

export const INBOUND_SIGNAL_LIMIT = 64;

export function appendBounded<T>(list: T[], entry: T): void {
  list.push(entry);
  if (list.length > INBOUND_SIGNAL_LIMIT) list.splice(0, list.length - INBOUND_SIGNAL_LIMIT);
}

let sink: { log: LogSink; seen: InboundSignal[] } | undefined;

export function inboundSignals(): readonly InboundSignal[] {
  return sink?.seen ?? [];
}

function sessionIdOf(request: unknown): number | undefined {
  const id = (request as { webRtcSessionId?: unknown } | undefined)?.webRtcSessionId;
  return typeof id === 'number' ? id : undefined;
}

function callerOf(behavior: unknown): string | undefined {
  const address = (behavior as { context?: { session?: { peerAddress?: { nodeId?: unknown } } } })
    .context?.session?.peerAddress?.nodeId;
  return address === undefined || address === null ? undefined : String(address as bigint | number | string);
}

export function describeSignal(
  command: InboundSignal['command'],
  request: unknown,
  behavior: unknown,
): CameraSignalArrival {
  const fields = (request ?? {}) as Record<string, unknown>;
  const sdp = fields['sdp'];
  return {
    command,
    sessionId: sessionIdOf(request),
    peerNodeId: callerOf(behavior),
    ...(typeof sdp === 'string' ? { sdp } : {}),
    ...(command === 'iceCandidates' ? { candidates: candidatesOf(fields['iceCandidates']) } : {}),
    ...(command === 'end' ? { reason: endReasonName(fields['reason']) } : {}),
    atUtc: new Date().toISOString(),
  };
}

function candidatesOf(value: unknown): ArrivedCandidate[] {
  if (!Array.isArray(value)) return [];
  return value.flatMap(entry => {
    const held = (entry ?? {}) as Record<string, unknown>;
    const candidate = held['candidate'];
    if (typeof candidate !== 'string') return [];
    const mid = held['sdpMid'];
    const line = held['sdpMLineIndex'];
    return [{
      candidate,
      sdpMid: typeof mid === 'string' ? mid : null,
      sdpMLineIndex: typeof line === 'number' ? line : null,
    }];
  });
}

export function orderedSink(
  deliver: (signal: CameraSignalArrival) => Promise<void>,
  onError?: (error: unknown) => void,
): ((signal: CameraSignalArrival) => void) & { drained: () => Promise<void> } {
  let tail = Promise.resolve();
  const push = (signal: CameraSignalArrival): void => {
    tail = tail.then(async () => {
      try {
        await deliver(signal);
      } catch (error) {
        onError?.(error);
      }
    });
  };
  push.drained = () => tail;
  return push;
}

function note(command: InboundSignal['command'], request: unknown, behavior: unknown): CameraSignalArrival {
  const signal = describeSignal(command, request, behavior);
  if (sink !== undefined) {
    appendBounded(sink.seen, {
      command: signal.command,
      sessionId: signal.sessionId,
      peerNodeId: signal.peerNodeId,
      atUtc: signal.atUtc,
    });
  }
  sink?.log('info', 'a camera invoked our WebRTC requestor', {
    command: signal.command,
    sessionId: signal.sessionId,
    peerNodeId: signal.peerNodeId,
    atUtc: signal.atUtc,
  });
  return signal;
}

const REFUSAL_LOG_INTERVAL_MS = 60_000;

let refusalLog = { lastAtMs: Number.NEGATIVE_INFINITY, sinceLastLine: 0 };

function logRefusal(signal: CameraSignalArrival, error: unknown): void {
  const now = Date.now();
  if (now - refusalLog.lastAtMs < REFUSAL_LOG_INTERVAL_MS) {
    refusalLog.sinceLastLine += 1;
    return;
  }
  const { sinceLastLine } = refusalLog;
  refusalLog = { lastAtMs: now, sinceLastLine: 0 };
  sink?.log('warn', 'a camera signal was refused and not forwarded', {
    command: signal.command,
    sessionId: signal.sessionId,
    peerNodeId: signal.peerNodeId,
    error: String(error),
    ...(sinceLastLine === 0 ? {} : { alsoRefusedSinceLastLine: sinceLastLine }),
  });
}

const offersInFlight = new Map<string, Set<Promise<void>>>();

export function offerInFlight(peerNodeId: bigint): () => void {
  const key = String(peerNodeId);
  let settle!: () => void;
  const settled = new Promise<void>(resolve => {
    settle = resolve;
  });
  const pending = offersInFlight.get(key) ?? new Set<Promise<void>>();
  pending.add(settled);
  offersInFlight.set(key, pending);
  return () => {
    settle();
    pending.delete(settled);
    if (pending.size === 0 && offersInFlight.get(key) === pending) offersInFlight.delete(key);
  };
}

async function offersFromSettled(peerNodeId: string | undefined): Promise<void> {
  const pending = peerNodeId === undefined ? undefined : offersInFlight.get(peerNodeId);
  if (pending !== undefined) await Promise.all(pending);
}

export async function relaySignal(
  command: InboundSignal['command'],
  request: unknown,
  behavior: unknown,
  accept: () => unknown,
): Promise<void> {
  const signal = note(command, request, behavior);
  await offersFromSettled(signal.peerNodeId);
  try {
    await accept();
  } catch (error) {
    logRefusal(signal, error);
    throw error;
  }
  emit?.(signal);
}

let emit: ((signal: CameraSignalArrival) => void) | undefined;

export interface TrackedSession {
  readonly id: number;
  readonly peerNodeId: bigint;
  readonly peerEndpointId: number;
  readonly streamUsage: number;
  readonly videoStreams?: readonly number[];
  readonly audioStreams?: readonly number[];
}

export interface CameraSignalling {
  requestorEndpoint(): number | undefined;
  offerInFlight(peerNodeId: bigint): () => void;
  trackSession(session: TrackedSession): Promise<void>;
}

let installed: { node: ServerNode; endpoint: { number: number }; behaviour: unknown } | undefined;

export function cameraSignalling(): CameraSignalling {
  return {
    requestorEndpoint: () => installed?.endpoint.number,
    offerInFlight,
    trackSession: async session => {
      const here = installed;
      if (here === undefined) {
        throw new Error('the camera callback endpoint is not installed');
      }
      const { FabricManager } = await import('@matter/protocol');
      const { EndpointNumber, NodeId } = await import('@matter/types');
      const fabric = [...(here.node.env.get(FabricManager).fabrics ?? [])][0];
      if (fabric === undefined) {
        throw new Error('the controller holds no fabric, so a session cannot be scoped to one');
      }
      await (here.endpoint as unknown as { act: (fn: (agent: never) => void) => Promise<void> }).act(
        agent => {
          const behaviour = (agent as unknown as { get: (type: unknown) => { upsertSession: (s: unknown) => void } })
            .get(here.behaviour);
          behaviour.upsertSession({
            id: session.id,
            peerNodeId: NodeId(session.peerNodeId),
            peerEndpointId: EndpointNumber(session.peerEndpointId),
            streamUsage: session.streamUsage,
            metadataEnabled: false,
            ...(session.videoStreams?.length ? { videoStreams: [...session.videoStreams] } : {}),
            ...(session.audioStreams?.length ? { audioStreams: [...session.audioStreams] } : {}),
            fabricIndex: fabric.fabricIndex,
          });
        },
      );
    },
  };
}

export async function installWebRtcRequestor(options: {
  readonly node: ServerNode;
  readonly log: LogSink;
  readonly onSignal?: (signal: CameraSignalArrival) => void;
}): Promise<number | undefined> {
  const { WebRtcTransportRequestorServer } = await import(
    '@matter/node/behaviors/web-rtc-transport-requestor'
  );
  const { CameraControllerDevice } = await import('@matter/node/devices/camera-controller');

  sink = { log: options.log, seen: sink?.seen ?? [] };
  emit = options.onSignal;
  refusalLog = { lastAtMs: Number.NEGATIVE_INFINITY, sinceLastLine: 0 };

  type Requestor = InstanceType<typeof WebRtcTransportRequestorServer>;

  class ObservedRequestor extends WebRtcTransportRequestorServer {
    static override readonly lockOnInvoke = false;

    override async offer(request: Parameters<Requestor['offer']>[0]) {
      await relaySignal('offer', request, this, () => super.offer(request));
    }

    override async answer(request: Parameters<Requestor['answer']>[0]) {
      await relaySignal('answer', request, this, () => super.answer(request));
    }

    override async iceCandidates(request: Parameters<Requestor['iceCandidates']>[0]) {
      await relaySignal('iceCandidates', request, this, () => super.iceCandidates(request));
    }

    override async end(request: Parameters<Requestor['end']>[0]) {
      await relaySignal('end', request, this, () => super.end(request));
    }
  }

  const endpoint = await options.node.add(
    CameraControllerDevice.with(ObservedRequestor),
    { id: 'webrtc-requestor' },
  );

  installed = { node: options.node, endpoint, behaviour: ObservedRequestor };

  const number = endpoint.number;
  options.log('info', 'camera callback endpoint installed', {
    endpoint: number,
    cluster: WEB_RTC_TRANSPORT_REQUESTOR,
  });
  return number;
}
