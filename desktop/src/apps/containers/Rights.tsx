import type { PithyxApp } from '@pithyx/sdk';
import { Checkbox, PasswordField, StatusBadge, TextField } from '@pithyx/ui';
import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { containersCall, type ProjectRight } from '../sdk/containers';
import { rightKind, type RiskTier } from './model';
import { usesTwoFactor } from './parts';
import styles from './Containers.module.css';

const TIER_TONES = { elevated: 'warning', high: 'warning', critical: 'danger' } as const;

/** Rights of a project, each with what it allows and its risk (D388). */
export function RightList({
  rights,
}: {
  rights: readonly { right: string; tier: RiskTier; services?: readonly string[] }[];
}) {
  const { t } = useTranslation('containers');
  return (
    <ul className={styles.rights}>
      {rights.map(({ right, tier, services }) => {
        const { kind, value } = rightKind(right);
        return (
          <li key={right} className={styles.right} data-tier={tier}>
            <span className={styles.rightTitle}>
              {t(`rights.kinds.${kind}.title`, { value })}
              <StatusBadge tone={TIER_TONES[tier]}>{t(`rights.tier.${tier}`)}</StatusBadge>
            </span>
            <span className={styles.muted}>{t(`rights.kinds.${kind}.risk`)}</span>
            {services !== undefined && services.length > 0 && (
              <span className={styles.muted}>
                {t('rights.services', { services: services.join(', ') })}
              </span>
            )}
          </li>
        );
      })}
    </ul>
  );
}

/** The part of a request that grants rights. */
export interface ConsentParams {
  rights?: string[];
  confirmCritical?: string;
  password?: string;
  totpCode?: string;
}

/**
 * The consent for the rights a file asks for and the project does not hold (D388): one sentence to agree to, for root
 * access the project's typed name, and the password when a right is of high risk. `params` is null until it is complete.
 */
export function useConsent(app: PithyxApp, name: string, missing: readonly ProjectRight[]) {
  const [understood, setUnderstood] = useState(false);
  const [typed, setTyped] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const critical = missing.some((right) => right.tier === 'critical');
  const needsStepUp = missing.some((right) => right.tier !== 'elevated');
  const twoFactor = usesTwoFactor(app);
  const stepUp = useQuery({
    queryKey: ['containers', 'stepUp'],
    queryFn: () => containersCall(app, 'internal.admin.auth.stepUp', {}),
    enabled: needsStepUp,
    staleTime: 0,
  });
  const held = stepUp.data != null;
  const asks = needsStepUp && !held;
  const complete =
    understood &&
    (!critical || typed.trim() === name) &&
    (!asks || (password !== '' && (!twoFactor || code.trim() !== '')));
  const params: ConsentParams | null =
    missing.length === 0
      ? {}
      : !complete
        ? null
        : {
            rights: missing.map((right) => right.right),
            ...(critical ? { confirmCritical: name } : {}),
            ...(asks ? { password, ...(twoFactor ? { totpCode: code.trim() } : {}) } : {}),
          };
  return {
    params,
    critical,
    needsStepUp,
    held,
    twoFactor,
    understood,
    setUnderstood,
    typed,
    setTyped,
    password,
    setPassword,
    code,
    setCode,
    /** Asks the box again whether a confirmation still holds, after it refused one. */
    refresh: () => stepUp.refetch(),
  };
}

/** The fields of {@link useConsent} below the rights it is about. */
export function ConsentFields({
  name,
  missing,
  consent,
}: {
  name: string;
  missing: readonly ProjectRight[];
  consent: ReturnType<typeof useConsent>;
}) {
  const { t } = useTranslation('containers');
  return (
    <section className={styles.consent} aria-labelledby="containers-rights">
      <h3 id="containers-rights" className={styles.subTitle}>
        {t('rights.title')}
      </h3>
      <RightList rights={missing} />
      {consent.critical && (
        <div className={styles.critical}>
          <h4 className={styles.subTitle}>{t('rights.criticalTitle', { name })}</h4>
          <p>{t('rights.criticalText')}</p>
          <TextField
            label={t('rights.typeName', { name })}
            value={consent.typed}
            onChange={consent.setTyped}
            autoComplete="off"
            autoCapitalize="none"
          />
        </div>
      )}
      <Checkbox isSelected={consent.understood} onChange={consent.setUnderstood}>
        {t('rights.understand')}
      </Checkbox>
      {consent.needsStepUp && consent.held && (
        <p className={styles.muted}>{t('rights.stepUpHeld')}</p>
      )}
      {consent.needsStepUp && !consent.held && (
        <>
          <p className={styles.muted}>
            {t('rights.stepUp', { twoFactor: String(consent.twoFactor) })}
          </p>
          <PasswordField
            label={t('rights.password')}
            value={consent.password}
            onChange={consent.setPassword}
            autoComplete="current-password"
          />
          {consent.twoFactor && (
            <TextField
              label={t('rights.code')}
              value={consent.code}
              onChange={consent.setCode}
              inputMode="numeric"
              autoComplete="one-time-code"
            />
          )}
        </>
      )}
    </section>
  );
}
