export const OT_CTL_COMMANDS = [
  'dataset active -x', 'state', 'networkname', 'extpanid', 'ba id', 'version', 'router list', 'child list',
] as const;
export type OtCtlCommand = (typeof OT_CTL_COMMANDS)[number];

const ALLOWED: ReadonlySet<string> = new Set(OT_CTL_COMMANDS);

export const isOtCtlCommand = (command: string): command is OtCtlCommand => ALLOWED.has(command);

export type OtCtlAnswer =
  | { readonly kind: 'done'; readonly lines: readonly string[] }
  | { readonly kind: 'error'; readonly code: number; readonly message: string }
  | { readonly kind: 'malformed' };

const MALFORMED: OtCtlAnswer = { kind: 'malformed' };
const ERROR_LINE = /^Error (\d{1,4}): ?(.*)$/;
const ROLES = new Set(['disabled', 'detached', 'child', 'router', 'leader']);
const HEX = /^[0-9a-fA-F]+$/;
const CONTROL = /[\u0000-\u001f\u007f]/;

export function parseOtCtlOutput(stdout: string, exitStatus: number | undefined): OtCtlAnswer {
  const lines = stdout.split(/\r?\n/);
  while (lines.length > 0 && lines[lines.length - 1] === '') lines.pop();
  if (lines.length === 0) return MALFORMED;
  if (lines[0]!.startsWith('> ')) lines[0] = lines[0]!.slice(2);

  const last = lines[lines.length - 1]!;
  const error = ERROR_LINE.exec(last);
  if (error !== null) {
    return lines.length === 1 ? { kind: 'error', code: Number(error[1]), message: error[2]! } : MALFORMED;
  }
  if (last !== 'Done' || exitStatus !== 0) return MALFORMED;

  const body = lines.slice(0, -1).map(line => line.trim());
  return body.some(line => line === 'Done' || ERROR_LINE.test(line)) ? MALFORMED : { kind: 'done', lines: body };
}

const onlyLine = (lines: readonly string[]): string | undefined => (lines.length === 1 ? lines[0] : undefined);

export function parseRole(lines: readonly string[]): string | undefined {
  const role = onlyLine(lines)?.toLowerCase();
  return role !== undefined && ROLES.has(role) ? role : undefined;
}

export function parseExtendedPanId(lines: readonly string[]): string | undefined {
  return parseHexLine(lines, 16);
}

export function parseHexLine(lines: readonly string[], length?: number): string | undefined {
  const line = onlyLine(lines);
  if (line === undefined || !HEX.test(line)) return undefined;
  if (length === undefined) return line;
  return line.length === length ? line.toLowerCase() : undefined;
}

export function parseTextLine(lines: readonly string[], limit: number): string | undefined {
  const line = onlyLine(lines);
  if (line === undefined || line === '' || CONTROL.test(line)) return undefined;
  return line.slice(0, limit);
}

export function parseCount(lines: readonly string[]): number | undefined {
  if (lines.length === 0) return 0;
  const line = onlyLine(lines);
  if (line === undefined) return undefined;
  const ids = line.split(/\s+/).filter(token => token !== '');
  return ids.every(id => /^\d+$/.test(id)) ? ids.length : undefined;
}
