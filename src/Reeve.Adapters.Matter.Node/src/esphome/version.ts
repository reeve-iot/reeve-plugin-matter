export type EsphomeVersion = readonly [number, number, number];

export const MINIMUM_ESPHOME_VERSION: EsphomeVersion = [2026, 6, 0];

export function parseEsphomeVersion(serverInfo: string): EsphomeVersion | undefined {
  const match = /esphome\s+v?(\d+)\.(\d+)(?:\.(\d+))?/i.exec(serverInfo) ?? /^v?(\d+)\.(\d+)(?:\.(\d+))?$/.exec(serverInfo.trim());
  if (match === null) return undefined;
  return [Number(match[1]), Number(match[2]), Number(match[3] ?? 0)];
}

export function esphomeVersionIsBelow(version: EsphomeVersion, floor: EsphomeVersion): boolean {
  for (let i = 0; i < 3; i++) {
    if (version[i] !== floor[i]) return version[i] < floor[i];
  }
  return false;
}

export const formatEsphomeVersion = (version: EsphomeVersion): string => version.join('.');

type Sink = (level: 'info' | 'warn', message: string, fields: Record<string, unknown>) => void;

export function reportEsphomeVersion(serverInfo: string, log: Sink): void {
  const version = parseEsphomeVersion(serverInfo);
  const minimum = formatEsphomeVersion(MINIMUM_ESPHOME_VERSION);
  if (version === undefined) {
    log('warn', 'could not read the ESPHome version from this board, so its BLE support is unknown', {
      serverInfo,
      minimum,
    });
    return;
  }
  if (!esphomeVersionIsBelow(version, MINIMUM_ESPHOME_VERSION)) return;
  log('warn', 'this ESPHome board predates Matter BLE commissioning support and is expected to fail it', {
    version: formatEsphomeVersion(version),
    minimum,
    hint: 'BLE sensors and advertisements still work; it is the GATT commissioning path that needs the newer firmware',
  });
}
