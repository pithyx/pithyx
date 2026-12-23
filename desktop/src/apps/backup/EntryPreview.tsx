import type { PithyxApp } from '@pithyx/sdk';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { formatBytes } from '../../desktop/format';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { useFormatLocale } from '../../i18n';
import { backupsCall, browseKey } from '../sdk/backups';
import { fetchText } from '../sdk/viewerInternal';
import { describeProblem } from '../storage/shared';
import { FileContent } from '../viewer/FileContent';
import { viewKindOf } from '../viewer/kinds';
import styles from './Backup.module.css';

/** Images and PDFs are read whole, from a target that may be slow; text only ever in its first megabyte. */
const MAX_PREVIEW_BYTES = 20 * 1024 * 1024;

/**
 * The selected file as it was in the version (#416, D425): an image, a PDF or text, shown as the viewer shows it.
 * Anything else is only downloaded. Another selection ends the read of the one before.
 */
export function EntryPreview({
  app,
  jobId,
  versionId,
  path,
  name,
  size,
}: {
  app: PithyxApp;
  jobId: number;
  versionId: number;
  path: string;
  name: string;
  size: number;
}) {
  const { t } = useTranslation('backup');
  const locale = useFormatLocale();
  const kind = viewKindOf(name);
  const shown = kind === 'image' || kind === 'pdf' || kind === 'text';
  const tooLarge = kind !== 'text' && size > MAX_PREVIEW_BYTES;
  const key = [...browseKey(jobId), 'preview', versionId, path];
  const source = useQuery({
    queryKey: key,
    queryFn: () =>
      backupsCall(app, 'internal.admin.backups.preview', { id: jobId, versionId, path }),
    enabled: shown && !tooLarge,
    // The session may have ended since the file was looked at last.
    gcTime: 0,
    retry: false,
  });
  if (!shown) {
    return null;
  }
  if (tooLarge) {
    return (
      <p className={styles.muted}>
        {t('restore.previewTooLarge', { size: formatBytes(MAX_PREVIEW_BYTES, locale) })}
      </p>
    );
  }
  if (source.isError) {
    return <ErrorNotice error={describeProblem(source.error)} />;
  }
  const url = source.data?.url;
  return (
    // A scrolling region must be reachable with the keyboard.
    <div className={styles.preview} role="region" aria-label={t('restore.preview')} tabIndex={0}>
      {url === undefined ? (
        <p className={styles.muted}>{t('restore.loading')}</p>
      ) : (
        <FileContent
          key={url}
          kind={kind}
          url={url}
          name={name}
          textKey={[...key, 'text']}
          readText={(signal) => fetchText(url, signal)}
        />
      )}
    </div>
  );
}
