import { describe, expect, it } from 'vitest';
import { commandOutput, commandReason } from './commandOutput';

describe('the message of a failed command', () => {
  it.each([
    ['wipefs: error: /dev/sdb1: probing initialization failed: Device or resource busy', 'busy'],
    ["cannot export 'tank': pool is busy", 'busy'],
    ['cannot create snapshot: out of space', 'noSpace'],
    ["cannot create 'tank/a': pool is read-only", 'readOnly'],
    ['cannot open /dev/sdb: Input/output error', 'disk'],
    ["cannot open 'tank': no such pool", undefined],
  ])('%s', (output, reason) => {
    expect(commandReason(output)).toBe(reason);
  });

  it('is empty without one', () => {
    expect(commandOutput({ stderr: ' busy\n' })).toBe('busy');
    expect(commandOutput({ exitCode: 1 })).toBe('');
  });
});
