import { describe, expect, it } from 'vitest';

import { END_REASONS } from '../src/matter/webrtcEndReasons.js';
import { describeSignal, orderedSink } from '../src/matter/webrtcRequestor.js';

const CANDIDATE = 'candidate:1 1 UDP 1 192.0.2.1 1 typ host';

const caller = (nodeId: string | undefined) => ({
  context: { session: { peerAddress: { nodeId } } },
});

describe('a signal from the camera', () => {
  it('carries the answer, not just the fact of one', () => {
    const signal = describeSignal('answer', { webRtcSessionId: 42, sdp: 'v=0 from the camera' }, caller('7'));

    expect(signal.command).toBe('answer');
    expect(signal.sessionId).toBe(42);
    expect(signal.peerNodeId).toBe('7');
    expect(signal.sdp).toBe('v=0 from the camera');
  });

  it('carries every candidate the camera trickled', () => {
    const signal = describeSignal(
      'iceCandidates',
      {
        webRtcSessionId: 42,
        iceCandidates: [
          { candidate: CANDIDATE, sdpMid: '0', sdpMLineIndex: 0 },
          { candidate: `${CANDIDATE} 2`, sdpMid: null, sdpMLineIndex: null },
        ],
      },
      caller('7'),
    );

    expect(signal.candidates).toEqual([
      { candidate: CANDIDATE, sdpMid: '0', sdpMLineIndex: 0 },
      { candidate: `${CANDIDATE} 2`, sdpMid: null, sdpMLineIndex: null },
    ]);
  });

  it('names the reason the camera hung up', () => {
    const signal = describeSignal('end', { webRtcSessionId: 42, reason: END_REASONS['userBusy'] }, caller('7'));

    expect(signal.reason).toBe('userBusy');
  });

  it('says nothing it cannot read rather than guessing', () => {
    const signal = describeSignal('end', { webRtcSessionId: 42, reason: 250 }, caller(undefined));

    expect(signal.reason).toBe('unknownReason');
    expect(signal.peerNodeId).toBeUndefined();
  });
});

describe('the sink the endpoint feeds', () => {
  it('delivers in arrival order however slowly the transport drains', async () => {
    const delivered: string[] = [];
    let release: (() => void) | undefined;
    const gate = new Promise<void>(resolve => {
      release = resolve;
    });
    let first = true;
    const sink = orderedSink(async signal => {
      if (first) {
        first = false;
        await gate;
      }
      delivered.push(signal.command);
    });

    sink({ command: 'answer', sessionId: 1, peerNodeId: '7', atUtc: 'now' });
    sink({ command: 'iceCandidates', sessionId: 1, peerNodeId: '7', atUtc: 'now' });
    sink({ command: 'end', sessionId: 1, peerNodeId: '7', atUtc: 'now' });
    release!();
    await sink.drained();

    expect(delivered).toEqual(['answer', 'iceCandidates', 'end']);
  });

  it('keeps going when one delivery fails', async () => {
    const delivered: string[] = [];
    const sink = orderedSink(async signal => {
      if (signal.command === 'answer') throw new Error('the socket went away');
      delivered.push(signal.command);
    });

    sink({ command: 'answer', sessionId: 1, peerNodeId: '7', atUtc: 'now' });
    sink({ command: 'end', sessionId: 1, peerNodeId: '7', atUtc: 'now' });
    await sink.drained();

    expect(delivered).toEqual(['end']);
  });
});
