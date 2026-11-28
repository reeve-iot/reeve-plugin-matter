export const BLE_CHANNEL_FACILITY = 'BleChannel';

export interface BleChannelAttempt {
  sawChannelActivity(): boolean;
}

export interface BleChannelWitness {
  observe(message: string): void;
  beginAttempt(): BleChannelAttempt;
}

export function createBleChannelWitness(): BleChannelWitness {
  let seen = 0;

  return {
    observe(message: string): void {
      if (message.includes(BLE_CHANNEL_FACILITY)) seen += 1;
    },
    beginAttempt(): BleChannelAttempt {
      const before = seen;
      return { sawChannelActivity: () => seen > before };
    },
  };
}
