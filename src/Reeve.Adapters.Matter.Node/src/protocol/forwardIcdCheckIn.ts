import { MatterDataKind } from './matterSessionFrames.js';
import { buildIcdCheckinPayload } from './icdCheckinPayload.js';

export interface IcdCheckInForwarding {
  readonly subscriptions: { isReestablishing(nodeId: bigint): boolean };
  readonly send: (payload: Record<string, unknown>, dataKind: string) => Promise<boolean>;
  readonly log: (level: 'warn', message: string, fields?: Record<string, unknown>) => void;
}

export function forwardIcdCheckIn(
  deps: IcdCheckInForwarding,
  checkIn: { nodeId: bigint; icdCounter: number },
): void {
  void deps
    .send(
      buildIcdCheckinPayload(
        { ...checkIn, subscriptionReestablishing: deps.subscriptions.isReestablishing(checkIn.nodeId) },
        new Date().toISOString(),
      ),
      MatterDataKind.IcdCheckin,
    )
    .then(delivered => {
      if (!delivered) {
        deps.log('warn', 'ICD check-in dropped: no live session', { nodeId: String(checkIn.nodeId) });
      }
    })
    .catch(error => deps.log('warn', 'ICD check-in could not be emitted', { error: String(error) }));
}
