import type { useTranslation } from 'react-i18next';
import type { BackupTarget } from '../sdk/backups';

/** Where a folder shared over SMB is; the port left out for 445, the path empty for the share itself. */
export interface ShareAddress {
  host: string;
  port?: number;
  share: string;
  path: string;
}

/**
 * The address of a shared folder as people have it at hand: `\\nas\backup\pithyx`, `//nas/backup` or
 * `smb://nas:4450/backup`. Undefined without a server or a share; the daemon checks the rest.
 */
export function parseShare(text: string): ShareAddress | undefined {
  const typed = text.trim();
  const url = /^smb:/i.test(typed);
  let plain = typed.replace(/^smb:/i, '').replaceAll('\\', '/');
  if (url) {
    try {
      plain = decodeURIComponent(plain);
    } catch {
      // A percent sign that is none of a URL stays as typed.
    }
  }
  const [server = '', share = '', ...path] = plain.split('/').filter((part) => part !== '');
  const match = /^(?:[^@]*@)?(\[[^\]]+\]|[^:]+)(?::(\d{1,5}))?$/.exec(server);
  const host = match?.[1];
  if (host === undefined || share === '') {
    return undefined;
  }
  return {
    host: host.replace(/^\[|\]$/g, ''),
    ...(match?.[2] === undefined ? {} : { port: Number(match[2]) }),
    share,
    path: path.join('/'),
  };
}

/** The address of a target's shared folder, as {@link parseShare} reads it. */
export function shareText(target: Pick<BackupTarget, 'host' | 'port' | 'share' | 'path'>): string {
  const host = target.host.includes(':') ? `[${target.host}]` : target.host;
  const parts = [target.share ?? '', ...target.path.split('/').filter((part) => part !== '')];
  return target.port === 445
    ? `\\\\${[host, ...parts].join('\\')}`
    : `smb://${host}:${String(target.port)}/${parts.map(encodeURIComponent).join('/')}`;
}

/** Where a target is, in one line. */
export function targetAddress(
  t: ReturnType<typeof useTranslation<'backup'>>['t'],
  target: BackupTarget,
): string {
  return target.kind === 'smb'
    ? t('targets.shareAddress', { address: shareText(target), user: target.user })
    : t('targets.address', { user: target.user, host: target.host, port: target.port });
}
