const ENVELOPE_KEYS = new Set(['ts', 'level', 'message']);

export function logLine(
  level: 'debug' | 'info' | 'warn' | 'error',
  message: string,
  fields: Record<string, unknown> = {},
): string {
  const safe: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(fields)) {
    safe[ENVELOPE_KEYS.has(key) ? `field.${key}` : key] = value;
  }
  return JSON.stringify({ ts: new Date().toISOString(), level, message, ...safe });
}
