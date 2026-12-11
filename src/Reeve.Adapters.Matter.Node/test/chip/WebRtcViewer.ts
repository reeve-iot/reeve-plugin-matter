import { RTCPeerConnection, RTCRtpCodecParameters } from 'werift';

export type MediaKind = 'video' | 'audio';

export interface Candidate {
  readonly candidate: string;
  readonly sdpMid: string | null;
  readonly sdpMLineIndex: number | null;
}

const H264 = new RTCRtpCodecParameters({
  mimeType: 'video/H264',
  clockRate: 90_000,
  rtcpFeedback: [{ type: 'nack' }, { type: 'nack', parameter: 'pli' }],
  parameters: 'level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f',
});
const OPUS = new RTCRtpCodecParameters({ mimeType: 'audio/opus', clockRate: 48_000, channels: 2 });

export class WebRtcViewer {
  readonly #connection = new RTCPeerConnection({ iceServers: [], codecs: { video: [H264], audio: [OPUS] } });
  readonly #packets: Record<MediaKind, number> = { video: 0, audio: 0 };
  readonly #waiters = new Set<() => void>();
  readonly #candidates: Candidate[] = [];
  #gathered = false;

  constructor() {
    this.#connection.onTrack.subscribe(track => {
      track.onReceiveRtp.subscribe(() => {
        this.#packets[track.kind as MediaKind] += 1;
        this.#wake();
      });
    });
    this.#connection.onIceCandidate.subscribe(candidate => {
      if (candidate === undefined) return;
      const { candidate: line, sdpMid, sdpMLineIndex } = candidate.toJSON();
      this.#candidates.push({ candidate: line, sdpMid: sdpMid ?? null, sdpMLineIndex: sdpMLineIndex ?? null });
      this.#wake();
    });
    this.#connection.iceGatheringStateChange.subscribe(state => {
      if (state !== 'complete') return;
      this.#gathered = true;
      this.#wake();
    });
    this.#connection.addTransceiver('video', { direction: 'recvonly' });
    this.#connection.addTransceiver('audio', { direction: 'recvonly' });
  }

  async offerWithCandidates(): Promise<string> {
    await this.#connection.setLocalDescription(await this.#connection.createOffer());
    await this.#until(() => this.#gathered, 'the viewer to gather its candidates');
    return this.#connection.localDescription!.sdp;
  }

  async offerToTrickle(): Promise<{ sdp: string; candidates: () => Promise<Candidate[]> }> {
    const offer = await this.#connection.createOffer();
    await this.#connection.setLocalDescription(offer);
    return {
      sdp: offer.sdp,
      candidates: async () => {
        await this.#until(() => this.#gathered, 'the viewer to gather its candidates');
        return [...this.#candidates];
      },
    };
  }

  async accept(answerSdp: string): Promise<void> {
    await this.#connection.setRemoteDescription({ type: 'answer', sdp: answerSdp });
  }

  async addCandidate(candidate: Candidate): Promise<void> {
    await this.#connection.addIceCandidate({
      candidate: candidate.candidate,
      ...(candidate.sdpMid === null ? {} : { sdpMid: candidate.sdpMid }),
      ...(candidate.sdpMLineIndex === null ? {} : { sdpMLineIndex: candidate.sdpMLineIndex }),
    });
  }

  packets(kind: MediaKind): number {
    return this.#packets[kind];
  }

  async receives(kind: MediaKind, count: number): Promise<void> {
    await this.#until(() => this.#packets[kind] >= count, `${count} ${kind} packets`);
  }

  async close(): Promise<void> {
    await this.#connection.close();
  }

  #wake(): void {
    for (const wake of this.#waiters) wake();
  }

  async #until(done: () => boolean, what: string, timeoutMs = 60_000): Promise<void> {
    const deadline = Date.now() + timeoutMs;
    while (!done()) {
      const remaining = deadline - Date.now();
      if (remaining <= 0) throw new Error(`timed out waiting for ${what}`);
      await new Promise<void>(resolve => {
        const wake = (): void => {
          clearTimeout(timer);
          this.#waiters.delete(wake);
          resolve();
        };
        const timer = setTimeout(wake, remaining);
        this.#waiters.add(wake);
      });
    }
  }
}
