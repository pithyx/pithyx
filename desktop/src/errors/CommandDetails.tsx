import { useTranslation } from 'react-i18next';
import { commandOutput, commandReason } from './commandOutput';
import type { DescribedError } from './describe';
import styles from './ErrorNotice.module.css';

/** For a failed command: the reason in plain words, what the command said, and the way to the docs. */
export function CommandDetails({ error }: { error: DescribedError }) {
  const { t, i18n } = useTranslation();
  const output = commandOutput(error.params);
  if (output === '') {
    return null;
  }
  const reason = commandReason(output);
  const locale = i18n.language.startsWith('de') ? 'de/' : '';
  return (
    <div className={styles.command}>
      {reason !== undefined && <p>{t(`error.command.${reason}`)}</p>}
      <p className={styles.outputLabel}>{t('error.command.output')}</p>
      <pre className={styles.output} lang="en">
        {output}
      </pre>
      <a
        href={`https://pithyx.org/${locale}docs/reference/errors/#${error.code}`}
        target="_blank"
        rel="noreferrer"
      >
        {t('error.command.docs')}
      </a>
    </div>
  );
}
