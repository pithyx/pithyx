import { Checkbox } from '@pithyx/ui';
import { useTranslation } from 'react-i18next';
import { formatBytes } from '../../desktop/format';
import { useFormatLocale } from '../../i18n';
import { AppIcon } from '../../shell/AppIcon';
import { manifestText } from '../installed';
import type { BackupAppOption } from '../sdk/backups';
import styles from './Backup.module.css';

/** The installed apps to tick for a backup (#468, D436). One that is chosen but gone stays in the list to untick. */
export function AppPicker({
  options,
  picked,
  onChange,
}: {
  options: readonly BackupAppOption[];
  picked: readonly string[];
  onChange: (picked: string[]) => void;
}) {
  const { t, i18n } = useTranslation('backup');
  const locale = useFormatLocale();
  const rows = [
    ...options.map((option) => ({
      id: option.id,
      name: manifestText(option.name, i18n.language) || option.id,
      icon: option.icon,
      note: !option.available
        ? t('guide.unavailable')
        : option.sizeBytes == null
          ? ''
          : formatBytes(option.sizeBytes, locale),
    })),
    ...picked
      .filter((id) => !options.some((option) => option.id === id))
      .map((id) => ({ id, name: id, icon: '', note: t('apps.gone') })),
  ];
  return (
    <ul className={styles.guideFolders} aria-label={t('apps.label')}>
      {rows.map((row) => (
        <li key={row.id}>
          <Checkbox
            isSelected={picked.includes(row.id)}
            onChange={(on) => {
              onChange(on ? [...picked, row.id] : picked.filter((id) => id !== row.id));
            }}
          >
            <span className={styles.guideFolder}>
              <AppIcon app={{ icon: row.icon, tone: 'graphite' }} size={20} />
              {row.name}
            </span>
          </Checkbox>
          <span className={styles.muted}>{row.note}</span>
        </li>
      ))}
    </ul>
  );
}
