import type { ServerNode } from '@matter/main';
import '@matter/node/behaviors/web-rtc-transport-requestor';
import '@matter/node/devices/camera-controller';
import { describe, expect, it } from 'vitest';

import { installWebRtcRequestor, relaySignal, type CameraSignalArrival } from '../src/matter/webrtcRequestor.js';

const THE_CAMERA = '7';
const A_BULB_ON_THE_SAME_FABRIC = '9';

function matterJsSessionCheck(sessionOwner: string, invoker: string): () => Promise<void> {
  return async () => {
    if (invoker !== sessionOwner) {
      throw new Error('WebRTC session 5 not found');
    }
  };
}

function invokedBy(nodeId: string): unknown {
  return { context: { session: { peerAddress: { nodeId } } } };
}

async function installedEndpoint() {
  const node = { add: async () => ({ number: 1 }) } as unknown as ServerNode;

  const forwarded: CameraSignalArrival[] = [];
  const logged: { level: string; message: string }[] = [];
  await installWebRtcRequestor({
    node,
    log: (level, message) => logged.push({ level, message }),
    onSignal: signal => forwarded.push(signal),
  });
  return { forwarded, logged };
}

describe('a signalling command from a node that does not own the session', () => {
  it('is not forwarded to the plugin, because the viewer would take it for the camera’s', async () => {
    const { forwarded } = await installedEndpoint();

    await expect(
      relaySignal(
        'answer',
        { webRtcSessionId: 5, sdp: 'v=0 from somebody else' },
        invokedBy(A_BULB_ON_THE_SAME_FABRIC),
        matterJsSessionCheck(THE_CAMERA, A_BULB_ON_THE_SAME_FABRIC),
      ),
    ).rejects.toThrow(/not found/);

    expect(forwarded, 'the refused signal never left the adapter').toEqual([]);
  });

  it('is reported at a level production prints, rather than dropped in silence', async () => {
    const { logged } = await installedEndpoint();

    await expect(
      relaySignal(
        'iceCandidates',
        { webRtcSessionId: 5, iceCandidates: [{ candidate: 'candidate:1 1 UDP' }] },
        invokedBy(A_BULB_ON_THE_SAME_FABRIC),
        matterJsSessionCheck(THE_CAMERA, A_BULB_ON_THE_SAME_FABRIC),
      ),
    ).rejects.toThrow();

    expect(logged.some(entry => entry.level === 'warn')).toBe(true);
  });

  it('costs one kept line however many times it is repeated, and the first one is kept', async () => {
    const { logged } = await installedEndpoint();

    for (let attempt = 0; attempt < 25; attempt++) {
      await expect(
        relaySignal(
          'end',
          { webRtcSessionId: 5 },
          invokedBy(A_BULB_ON_THE_SAME_FABRIC),
          matterJsSessionCheck(THE_CAMERA, A_BULB_ON_THE_SAME_FABRIC),
        ),
      ).rejects.toThrow();
    }

    expect(logged.filter(entry => entry.level === 'warn')).toHaveLength(1);
  });

  it('still lets the camera that DOES own the session through', async () => {
    const { forwarded } = await installedEndpoint();

    await relaySignal(
      'answer',
      { webRtcSessionId: 5, sdp: 'v=0 from the camera' },
      invokedBy(THE_CAMERA),
      matterJsSessionCheck(THE_CAMERA, THE_CAMERA),
    );

    expect(forwarded.map(signal => signal.command)).toEqual(['answer']);
    expect(forwarded[0]?.sdp).toBe('v=0 from the camera');
  });
});
