import { describe, expect, it } from 'vitest';

import {
  OT_CTL_COMMANDS,
  isOtCtlCommand,
  parseCount,
  parseExtendedPanId,
  parseHexLine,
  parseOtCtlOutput,
  parseRole,
  parseTextLine,
} from '../src/thread/otCtlOutput.js';

describe('reading what ot-ctl printed', () => {
  it('takes the lines before a closing Done', () => {
    expect(parseOtCtlOutput('leader\nDone\n', 0)).toEqual({ kind: 'done', lines: ['leader'] });
    expect(parseOtCtlOutput('Done\n', 0)).toEqual({ kind: 'done', lines: [] });
  });

  it('reads a prompt marker at the start of the answer the same way before a Done and before an Error', () => {
    expect(parseOtCtlOutput('> Done\n', 0)).toEqual({ kind: 'done', lines: [] });
    expect(parseOtCtlOutput('> Error 23: NotFound\n', 0)).toEqual({ kind: 'error', code: 23, message: 'NotFound' });
    expect(parseOtCtlOutput('> Error 23: NotFound\r\n', 1)).toEqual({ kind: 'error', code: 23, message: 'NotFound' });
  });

  it('accepts the carriage returns ot-ctl prints and a prompt marker at the start of a line', () => {
    expect(parseOtCtlOutput('> 8 24 \r\nDone\r\n', 0)).toEqual({ kind: 'done', lines: ['8 24'] });
  });

  it('accepts a missing final line break after Done', () => {
    expect(parseOtCtlOutput('leader\nDone', 0)).toEqual({ kind: 'done', lines: ['leader'] });
  });

  it.each([
    ['no Done at all', 'leader\n'],
    ['nothing', ''],
    ['output cut before Done', 'leader\nDo'],
    ['Done in the middle', 'Done\nleader\n'],
    ['text after Done', 'leader\nDone\nmore\n'],
    ['Done with trailing text', 'leader\nDone, thanks\n'],
    ['a lower-case done', 'leader\ndone\n'],
    ['a Done that is a prefix of a longer word', 'leader\nDoneness\n'],
  ])('is malformed for %s', (_what, stdout) => {
    expect(parseOtCtlOutput(stdout, 0)).toEqual({ kind: 'malformed' });
  });

  it('is malformed when Done comes with a non-zero or unknown exit status', () => {
    expect(parseOtCtlOutput('leader\nDone\n', 1)).toEqual({ kind: 'malformed' });
    expect(parseOtCtlOutput('leader\nDone\n', undefined)).toEqual({ kind: 'malformed' });
  });

  it('reads an Error ending as the router\'s own answer, whatever the exit status', () => {
    expect(parseOtCtlOutput('Error 23: NotFound\n', 0)).toEqual({ kind: 'error', code: 23, message: 'NotFound' });
    expect(parseOtCtlOutput('Error 23: NotFound\r\n', 1)).toEqual({ kind: 'error', code: 23, message: 'NotFound' });
    expect(parseOtCtlOutput('Error 7: InvalidArgs', 0)).toEqual({ kind: 'error', code: 7, message: 'InvalidArgs' });
  });

  it('reads Error as the router\'s only when the line starts with it', () => {
    expect(parseOtCtlOutput('failed: Error 23: NotFound\n', 0)).toEqual({ kind: 'malformed' });
    expect(parseOtCtlOutput('see Error 23: NotFound\nDone\n', 0)).toEqual({ kind: 'done', lines: ['see Error 23: NotFound'] });
  });

  it.each([
    ['an Error with no number', 'Error NotFound\n'],
    ['an Error followed by Done', 'Error 23: NotFound\nDone\n'],
    ['an Error followed by more text', 'Error 23: NotFound\nleader\n'],
    ['an Error after other lines', 'leader\nError 5: Failed\n'],
    ['an Error with a huge code', `Error ${'9'.repeat(30)}: NotFound\n`],
  ])('is malformed for %s', (_what, stdout) => {
    expect(parseOtCtlOutput(stdout, 0)).toEqual({ kind: 'malformed' });
  });
});

describe('the value each command answers with', () => {
  it('reads a Thread role, lower-cased, from exactly one line', () => {
    expect(parseRole(['Leader'])).toBe('leader');
    for (const role of ['disabled', 'detached', 'child', 'router', 'leader']) expect(parseRole([role])).toBe(role);
    expect(parseRole(['leader', 'router'])).toBeUndefined();
    expect(parseRole([])).toBeUndefined();
    expect(parseRole(['bossy'])).toBeUndefined();
  });

  it('reads an extended PAN id as 16 hex digits', () => {
    expect(parseExtendedPanId(['DEAD00BEEF00CAFE'])).toBe('dead00beef00cafe');
    expect(parseExtendedPanId(['dead00beef00caf'])).toBeUndefined();
    expect(parseExtendedPanId(['dead00beef00cafe', 'dead00beef00cafe'])).toBeUndefined();
    expect(parseExtendedPanId(['zzzz00beef00cafe'])).toBeUndefined();
  });

  it('reads hex from exactly one line', () => {
    expect(parseHexLine(['0e08AB'])).toBe('0e08AB');
    expect(parseHexLine(['0e08', 'ab'])).toBeUndefined();
    expect(parseHexLine(['0e08 ab'])).toBeUndefined();
    expect(parseHexLine(['not hex'])).toBeUndefined();
    expect(parseHexLine([])).toBeUndefined();
  });

  it('reads the border agent id as 32 hex digits, lower-cased', () => {
    expect(parseHexLine(['00112233445566778899AABBCCDDEEFF'], 32)).toBe('00112233445566778899aabbccddeeff');
    expect(parseHexLine(['0011'], 32)).toBeUndefined();
  });

  it('reads one printable text line, cut to its limit, and refuses control characters', () => {
    expect(parseTextLine(['OpenThread-1234'], 16)).toBe('OpenThread-1234');
    expect(parseTextLine(['x'.repeat(40)], 16)).toBe('x'.repeat(16));
    expect(parseTextLine(['two', 'lines'], 16)).toBeUndefined();
    expect(parseTextLine([''], 16)).toBeUndefined();
    expect(parseTextLine(['bad\u001b[31m'], 16)).toBeUndefined();
  });

  it('counts the ids of a router or child list, which may be empty', () => {
    expect(parseCount(['8 24 50'])).toBe(3);
    expect(parseCount([])).toBe(0);
    expect(parseCount(['  8  '])).toBe(1);
    expect(parseCount(['8 24', '50'])).toBeUndefined();
    expect(parseCount(['8 two'])).toBeUndefined();
  });
});

describe('the command list', () => {
  it('recognises each command it lists', () => {
    expect(OT_CTL_COMMANDS.length).toBeGreaterThan(0);
    for (const command of OT_CTL_COMMANDS) expect(isOtCtlCommand(command)).toBe(true);
  });

  it.each([
    'dataset active', 'dataset active -x ', ' state', 'STATE', 'state\n', 'state; reboot', 'state && id', 'factoryreset',
    'dataset set active 0e08', 'ba id\nreset', '', 'state\u0000', 'dataset  active -x', 'toString', '__proto__', 'constructor',
  ])('refuses %j', command => {
    expect(isOtCtlCommand(command)).toBe(false);
  });
});
