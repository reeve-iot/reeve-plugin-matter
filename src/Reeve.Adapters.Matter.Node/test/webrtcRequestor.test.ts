import type { ServerNode } from '@matter/main';
import '@matter/node/behaviors/web-rtc-transport-requestor';
import '@matter/node/devices/camera-controller';
import { describe, expect, it } from 'vitest';

import { installWebRtcRequestor } from '../src/matter/webrtcRequestor.js';

const WEB_RTC_TRANSPORT_REQUESTOR = 0x0554;

function recordingNode(assignedNumber: number) {
  const added: { type: { behaviors: Record<string, { cluster?: { id: number } }> }; options: unknown }[] = [];
  const node = {
    add: async (type: (typeof added)[number]['type'], options: unknown) => {
      added.push({ type, options });
      return { number: assignedNumber };
    },
  } as unknown as ServerNode;
  return { node, added };
}

describe('the endpoint a camera calls back into', () => {
  it('adds a device that carries the requestor cluster the camera invokes, and reports the number the node gave it', async () => {
    const { node, added } = recordingNode(7);

    const number = await installWebRtcRequestor({ node, log: () => {} });

    expect(number).toBe(7);
    expect(added).toHaveLength(1);
    const clusters = Object.values(added[0]!.type.behaviors).map(behavior => behavior.cluster?.id);
    expect(clusters).toContain(WEB_RTC_TRANSPORT_REQUESTOR);
  });
});
