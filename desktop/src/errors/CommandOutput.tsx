import { useTranslation } from 'react-i18next';
import { commandReason } from './commandReason';
import styles from './CommandOutput.module.css';

/** The reason in plain words, what the command said, and the way to the docs. */
export function CommandOutput({ code, output }: { code: string; output: string }) {
  const { t, i18n } = useTranslation();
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
        href={`https://pithyx.org/${locale}docs/reference/errors/#${code}`}
        target="_blank"
        rel="noreferrer"
      >
        {t('error.command.docs')}
      </a>
    </div>
  );
}
