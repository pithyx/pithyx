import { describe, expect, it } from 'vitest';
import { parseShare, shareText } from './share';

describe('parseShare', () => {
  it.each([
    ['\\\\nas\\backup', { host: 'nas', share: 'backup', path: '' }],
    [' \\\\nas\\backup\\pithyx\\box\\ ', { host: 'nas', share: 'backup', path: 'pithyx/box' }],
    ['//192.168.1.20/My Files', { host: '192.168.1.20', share: 'My Files', path: '' }],
    ['nas/backup', { host: 'nas', share: 'backup', path: '' }],
    [
      'smb://nas:4450/My%20Files/100%25',
      { host: 'nas', port: 4450, share: 'My Files', path: '100%' },
    ],
    ['SMB://anna@nas/backup', { host: 'nas', share: 'backup', path: '' }],
    ['smb://nas/50%', { host: 'nas', share: '50%', path: '' }],
    ['\\\\[fd00::1]\\backup', { host: 'fd00::1', share: 'backup', path: '' }],
    ['//[fd00::1]:4450/backup', { host: 'fd00::1', port: 4450, share: 'backup', path: '' }],
  ])('reads %s', (text, address) => {
    expect(parseShare(text)).toEqual(address);
  });

  it.each(['', '\\\\', 'nas', '\\\\nas\\', 'smb://', '//na:s:1/backup'])('refuses %j', (text) => {
    expect(parseShare(text)).toBeUndefined();
  });
});

describe('shareText', () => {
  it.each([
    { host: 'nas', port: 445, share: 'backup', path: '' },
    { host: 'nas', port: 445, share: 'My Files', path: 'pithyx/box' },
    { host: 'nas', port: 4450, share: 'My Files', path: '100%/a' },
    { host: 'fd00::1', port: 445, share: 'backup', path: '' },
    { host: 'fd00::1', port: 4450, share: 'backup', path: 'a' },
  ])('writes what parseShare reads: %j', (target) => {
    expect({ port: 445, ...parseShare(shareText(target)) }).toEqual(target);
  });

  it('looks like the address people know', () => {
    expect(shareText({ host: 'nas', port: 445, share: 'backup', path: 'a/b' })).toBe(
      '\\\\nas\\backup\\a\\b',
    );
  });
});
