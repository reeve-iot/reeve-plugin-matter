export const END_REASONS: Readonly<Record<string, number>> = {
  iceFailed: 0,
  iceTimeout: 1,
  userHangup: 2,
  userBusy: 3,
  replaced: 4,
  noUserMedia: 5,
  inviteTimeout: 6,
  answeredElsewhere: 7,
  outOfResources: 8,
  mediaTimeout: 9,
  lowPower: 10,
  privacyMode: 11,
  unknownReason: 12,
};

const BY_NUMBER = new Map(Object.entries(END_REASONS).map(([name, id]) => [id, name]));

export function endReasonName(value: unknown): string {
  return (typeof value === 'number' ? BY_NUMBER.get(value) : undefined) ?? 'unknownReason';
}
