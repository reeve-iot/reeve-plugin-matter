import { describe, expect, it, vi } from 'vitest';

import { logLine } from '../src/logLine.js';

describe('the log envelope wins over caller fields', () => {
  it('keeps the severity the caller asked for, even when a field is called level', () => {
    const line = JSON.parse(logLine('warn', 'raised', { level: 'debug' })) as Record<string, unknown>;
    expect(line['level']).toBe('warn');
  });

  it('keeps the message and timestamp for the same reason', () => {
    const line = JSON.parse(logLine('info', 'the real message', { message: 'spoofed', ts: 'not-a-time' })) as Record<string, unknown>;
    expect(line['message']).toBe('the real message');
    expect(line['ts']).not.toBe('not-a-time');
  });

  it('still carries ordinary fields through untouched', () => {
    const line = JSON.parse(logLine('info', 'x', { device: 'board-1', flags: 63 })) as Record<string, unknown>;
    expect(line['device']).toBe('board-1');
    expect(line['flags']).toBe(63);
  });

  it('renames a colliding field rather than silently dropping it', () => {
    const line = JSON.parse(logLine('warn', 'raised', { level: 'debug' })) as Record<string, unknown>;
    expect(line['level']).toBe('warn');
    expect(line['field.level']).toBe('debug');
  });

  it('emits a real ISO timestamp', () => {
    vi.useFakeTimers();
    try {
      vi.setSystemTime(new Date('2026-01-01T00:00:00.000Z'));
      const line = JSON.parse(logLine('info', 'x')) as Record<string, unknown>;
      expect(line['ts']).toBe('2026-01-01T00:00:00.000Z');
    } finally {
      vi.useRealTimers();
    }
  });
});
