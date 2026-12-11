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

function hexProblem(hex: string): string | undefined {
  if (hex.length === 0) return 'empty';
  if (!/^[0-9a-f]+$/.test(hex)) return 'not hex';
  if (hex.length % 2 !== 0) return 'odd number of hex digits';
  if (hex.length / 2 > MAX_DATASET_BYTES) return `longer than ${MAX_DATASET_BYTES} bytes`;
  return undefined;
}

function readTlvs(bytes: Buffer): { readonly tlvs: ReadonlyMap<number, Buffer> } | { readonly problem: string } {
  const tlvs = new Map<number, Buffer>();
  for (let offset = 0; offset < bytes.length; ) {
    if (offset + 2 > bytes.length) return { problem: 'truncated TLV' };
    const length = bytes[offset + 1]!;
    if (length === EXTENDED_LENGTH) return { problem: 'extended TLV length is not supported' };
    const end = offset + 2 + length;
    if (end > bytes.length) return { problem: 'truncated TLV' };
    tlvs.set(bytes[offset]!, bytes.subarray(offset + 2, end));
    offset = end;
  }
  return { tlvs };
}

const REQUIRED_TLVS: readonly { readonly type: number; readonly length: number; readonly problem: string }[] = [
  { type: TLV_NETWORK_KEY, length: 16, problem: 'no network key' },
  { type: TLV_EXTENDED_PAN_ID, length: 8, problem: 'no extended PAN id' },
  { type: TLV_CHANNEL, length: 3, problem: 'no channel' },
];

export function validateDataset(raw: string): DatasetValidation {
  const hex = normalise(raw);
  const problem = hexProblem(hex);
  if (problem !== undefined) return { valid: false, problem };

  const read = readTlvs(Buffer.from(hex, 'hex'));
  if ('problem' in read) return { valid: false, problem: read.problem };
  const { tlvs } = read;

  const missing = REQUIRED_TLVS.find(required => tlvs.get(required.type)?.length !== required.length);
  if (missing !== undefined) return { valid: false, problem: missing.problem };

  const name = tlvs.get(TLV_NETWORK_NAME);
  const networkName = name === undefined || name.length === 0 ? undefined : name.toString('utf8');
  const extendedPanId = tlvs.get(TLV_EXTENDED_PAN_ID)!.toString('hex');
  return { valid: true, hex, extendedPanId, ...(networkName === undefined ? {} : { networkName }) };
}
