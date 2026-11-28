export const DATASET_TLVS = {
  activeTimestamp: '0e080000000000010000',
  channel: '0003000019',
  channelMask: '35060004001fffe0',
  extPanId: '02081111111122222222',
  meshLocalPrefix: '0708fd00000000000000',
  networkKey: '051000112233445566778899aabbccddeeff',
  networkName: '030f4f70656e5468726561642d31323334',
  panId: '01021234',
  securityPolicy: '0c0402a0f7f8',
} as const;

export function datasetWithout(...omit: (keyof typeof DATASET_TLVS)[]): string {
  return Object.entries(DATASET_TLVS)
    .filter(([name]) => !omit.includes(name as keyof typeof DATASET_TLVS))
    .map(([, tlv]) => tlv)
    .join('');
}

export const NETWORK_KEY_HEX = DATASET_TLVS.networkKey.slice(4);

export const VALID_DATASET = datasetWithout();
export const VALID_NETWORK_NAME = 'OpenThread-1234';
