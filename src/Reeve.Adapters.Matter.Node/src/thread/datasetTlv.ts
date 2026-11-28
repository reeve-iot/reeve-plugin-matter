const TLV_CHANNEL = 0x00;
const TLV_EXTENDED_PAN_ID = 0x02;
const TLV_NETWORK_NAME = 0x03;
const TLV_NETWORK_KEY = 0x05;
const EXTENDED_LENGTH = 0xff;
const MAX_DATASET_BYTES = 254;

export type DatasetValidation =
  | { readonly valid: true; readonly hex: string; readonly extendedPanId: string; readonly networkName?: string }
  | { readonly valid: false; readonly problem: string };

function normalise(raw: string): string {
  let text = raw.replace(/\s+/g, '');
  if (text.endsWith('Done')) text = text.slice(0, -'Done'.length);
  if (/^0x/i.test(text)) text = text.slice(2);
  return text.toLowerCase();
}

export function validateDataset(raw: string): DatasetValidation {
  const hex = normalise(raw);
  if (hex.length === 0) return { valid: false, problem: 'empty' };
  if (!/^[0-9a-f]+$/.test(hex)) return { valid: false, problem: 'not hex' };
  if (hex.length % 2 !== 0) return { valid: false, problem: 'odd number of hex digits' };

  if (hex.length / 2 > MAX_DATASET_BYTES) return { valid: false, problem: `longer than ${MAX_DATASET_BYTES} bytes` };

  const bytes = Buffer.from(hex, 'hex');
  const tlvs = new Map<number, Buffer>();
  for (let offset = 0; offset < bytes.length; ) {
    if (offset + 2 > bytes.length) return { valid: false, problem: 'truncated TLV' };
    const length = bytes[offset + 1]!;
    if (length === EXTENDED_LENGTH) return { valid: false, problem: 'extended TLV length is not supported' };
    const end = offset + 2 + length;
    if (end > bytes.length) return { valid: false, problem: 'truncated TLV' };
    tlvs.set(bytes[offset]!, bytes.subarray(offset + 2, end));
    offset = end;
  }

  if (tlvs.get(TLV_NETWORK_KEY)?.length !== 16) return { valid: false, problem: 'no network key' };
  if (tlvs.get(TLV_EXTENDED_PAN_ID)?.length !== 8) return { valid: false, problem: 'no extended PAN id' };
  if (tlvs.get(TLV_CHANNEL)?.length !== 3) return { valid: false, problem: 'no channel' };

  const name = tlvs.get(TLV_NETWORK_NAME);
  const networkName = name === undefined || name.length === 0 ? undefined : name.toString('utf8');
  const extendedPanId = tlvs.get(TLV_EXTENDED_PAN_ID)!.toString('hex');
  return { valid: true, hex, extendedPanId, ...(networkName === undefined ? {} : { networkName }) };
}
