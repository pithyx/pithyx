import type { PithyxApp } from '@pithyx/sdk';
import { Button, Checkbox, Dialog, Select, TextField } from '@pithyx/ui';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { IconFolderOpen, IconShieldLock } from '../../ui/icons';
import {
  containersCall,
  type ContainerOverview,
  type ProjectCheck,
  type ProjectDetails,
} from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import { composeName, isProjectName, missingRights, projectName } from './model';
import { ConsentFields, useConsent } from './Rights';
import styles from './Containers.module.css';

const MAX_FILE = 1024 * 1024;

/**
 * Adds a project or changes its files in two steps: the Compose file with its variables, then what the box read from
 * it, with the consent for every right it asks for (D388). Nothing is saved before the second step is confirmed.
 */
export function ProjectDialog({
  app,
  overview,
  details,
  onClose,
  onSaved,
}: {
  app: PithyxApp;
  overview: ContainerOverview;
  /** The project to change; a new one when left out. */
  details?: ProjectDetails;
  onClose: () => void;
  onSaved: (name: string) => void;
}) {
  const { t } = useTranslation('containers');
  const formId = useId();
  const [name, setName] = useState(details?.project.name ?? '');
  const [compose, setCompose] = useState(details?.compose ?? '');
  const [environment, setEnvironment] = useState(details?.environment ?? '');
  const [named, setNamed] = useState(details !== undefined);
  const check = useMutation({
    mutationFn: () =>
      containersCall(app, 'internal.admin.containers.check', { name, compose, environment }),
  });
  // Until the user types a name, the one in the file is taken.
  const changeCompose = (text: string, fileName?: string) => {
    setCompose(text);
    if (!named) {
      const found = composeName(text) ?? (isGeneric(fileName) ? null : fileName);
      setName(found == null ? '' : projectName(found));
    }
  };
  const nameOk = isProjectName(name);
  const title =
    details === undefined
      ? t('form.addTitle')
      : t('form.editTitle', { name: details.project.name });
  if (check.data !== undefined) {
    return (
      <ReviewDialog
        app={app}
        title={title}
        overview={overview}
        check={check.data}
        files={{ name, compose, environment }}
        {...(details === undefined ? {} : { details })}
        onBack={() => {
          check.reset();
        }}
        onClose={onClose}
        onSaved={onSaved}
      />
    );
  }
  const ready = nameOk && compose.trim() !== '' && !check.isPending;
  return (
    <Dialog
      isOpen
      size="large"
      // A click beside the dialog must not throw away a pasted file.
      isDismissable={false}
      onOpenChange={(open) => {
        if (!open) {
          onClose();
        }
      }}
      title={title}
      actions={
        <>
          <Button onPress={onClose}>{t('form.cancel')}</Button>
          <Button variant="primary" type="submit" form={formId} isDisabled={!ready}>
            {t(check.isPending ? 'form.checking' : 'form.next')}
          </Button>
        </>
      }
    >
      <form
        id={formId}
        className={styles.form}
        onSubmit={(event) => {
          event.preventDefault();
          if (ready) {
            check.mutate();
          }
        }}
      >
        {details === undefined && (
          <TextField
            label={t('form.name')}
            description={t('form.nameHint')}
            value={name}
            onChange={(value) => {
              setNamed(value !== '');
              setName(value);
            }}
            isInvalid={name !== '' && !nameOk}
            errorMessage={t('form.nameInvalid')}
            autoComplete="off"
            autoCapitalize="none"
            spellCheck="false"
          />
        )}
        <FileText
          label={t('form.compose')}
          hint={t('form.composeHint')}
          open={t('form.openFile')}
          accept=".yaml,.yml"
          rows={16}
          value={compose}
          onChange={changeCompose}
        />
        <FileText
          label={t('form.environment')}
          hint={t('form.environmentHint')}
          open={t('form.openEnvironment')}
          rows={5}
          value={environment}
          onChange={setEnvironment}
        />
        {check.isError && <ErrorNotice error={describeProblem(check.error)} />}
      </form>
    </Dialog>
  );
}

/** Whether a file's name says nothing about the project. */
const isGeneric = (fileName: string | undefined) =>
  fileName === undefined || /^(docker-)?compose\b/i.test(fileName);

/** A text in the code font that can also be read from a file of the device. */
function FileText({
  label,
  hint,
  open,
  accept,
  rows,
  value,
  onChange,
}: {
  label: string;
  hint: string;
  open: string;
  accept?: string;
  rows: number;
  value: string;
  onChange: (text: string, fileName?: string) => void;
}) {
  const { t } = useTranslation('containers');
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const [tooLarge, setTooLarge] = useState(false);
  return (
    <div className={styles.field}>
      <div className={styles.fieldHead}>
        <label htmlFor={id} className={styles.fieldLabel}>
          {label}
        </label>
        <Button
          size="sm"
          onPress={() => {
            input.current?.click();
          }}
        >
          <IconFolderOpen size={16} stroke={1.75} aria-hidden />
          {open}
        </Button>
        <input
          ref={input}
          className="visually-hidden"
          type="file"
          {...(accept === undefined ? {} : { accept })}
          tabIndex={-1}
          aria-label={open}
          onChange={(event) => {
            const file = event.target.files?.[0];
            event.target.value = '';
            if (file === undefined) {
              return;
            }
            setTooLarge(file.size > MAX_FILE);
            if (file.size <= MAX_FILE) {
              void file.text().then((text) => {
                onChange(text, file.name);
              });
            }
          }}
        />
      </div>
      <textarea
        id={id}
        className={styles.textarea}
        rows={rows}
        value={value}
        wrap="off"
        spellCheck={false}
        autoCapitalize="none"
        aria-describedby={`${id}-hint`}
        onChange={(event) => {
          onChange(event.target.value);
        }}
      />
      <p id={`${id}-hint`} className={styles.muted}>
        {hint}
      </p>
      {tooLarge && (
        <p className={styles.warning} role="alert">
          {t('form.fileTooLarge')}
        </p>
      )}
    </div>
  );
}

/** The second step: what the file starts, which shared folders it uses, what it wants beyond the isolation. */
function ReviewDialog({
  app,
  title,
  overview,
  check,
  files,
  details,
  onBack,
  onClose,
  onSaved,
}: {
  app: PithyxApp;
  title: string;
  overview: ContainerOverview;
  check: ProjectCheck;
  files: { name: string; compose: string; environment: string };
  details?: ProjectDetails;
  onBack: () => void;
  onClose: () => void;
  onSaved: (name: string) => void;
}) {
  const { t } = useTranslation('containers');
  const formId = useId();
  const [start, setStart] = useState(true);
  const [boxAccess, setBoxAccess] = useState(details?.project.boxAccess ?? false);
  const [pool, setPool] = useState<string | null>(null);
  const held = details?.project.rights ?? [];
  const missing = missingRights(check.rights, held);
  const consent = useConsent(app, files.name, missing);
  const needsPool = overview.pool === null;
  const pools = useQuery({
    queryKey: ['containers', 'pools'],
    queryFn: () => containersCall(app, 'internal.admin.containers.pools', {}),
    enabled: needsPool,
  });
  const choices = (pools.data?.pools ?? [])
    .filter((entry) => (entry.state === 'ONLINE' || entry.state === 'DEGRADED') && !entry.readOnly)
    .map((entry) => entry.name)
    .sort((a, b) => a.localeCompare(b, 'en'));
  const chosenPool = pool ?? choices[0] ?? null;
  const save = useMutation({
    mutationFn: () =>
      details === undefined
        ? containersCall(app, 'internal.admin.containers.create', {
            ...files,
            ...consent.params,
            boxAccess,
            outputToLogs: false,
            start,
            ...(needsPool && chosenPool !== null ? { pool: chosenPool } : {}),
          })
        : containersCall(app, 'internal.admin.containers.update', {
            id: details.project.id,
            compose: files.compose,
            environment: files.environment,
            groups: details.groups,
            boxAccess,
            outputMb: details.project.outputMb,
            outputToLogs: details.project.outputToLogs,
            ...consent.params,
          }),
    onSuccess: () => {
      onSaved(files.name);
    },
    onError: () => consent.refresh(),
  });
  const ready = consent.params !== null && (!needsPool || chosenPool !== null) && !save.isPending;
  const known = check.rights.length - missing.length;
  return (
    <Dialog
      isOpen
      size="large"
      isDismissable={false}
      onOpenChange={(open) => {
        if (!open) {
          onClose();
        }
      }}
      title={title}
      actions={
        <>
          <Button onPress={onBack} isDisabled={save.isPending}>
            {t('form.back')}
          </Button>
          <Button
            variant={consent.critical ? 'danger' : 'primary'}
            type="submit"
            form={formId}
            isDisabled={!ready}
          >
            {t(
              details === undefined
                ? start
                  ? 'form.create'
                  : 'form.createOnly'
                : details.project.wanted
                  ? 'form.saveRestart'
                  : 'form.save',
            )}
          </Button>
        </>
      }
    >
      <form
        id={formId}
        className={styles.form}
        onSubmit={(event) => {
          event.preventDefault();
          if (ready) {
            save.mutate();
          }
        }}
      >
        <section className={styles.group} aria-labelledby={`${formId}-services`}>
          <h3 id={`${formId}-services`} className={styles.subTitle}>
            {t('form.services', { count: check.services.length })}
          </h3>
          <ul className={styles.rows}>
            {check.services.map((service) => {
              const ports = service.ports.flatMap((port) => port.hostPort ?? []);
              return (
                <li key={service.name} className={styles.row}>
                  <span className={styles.name}>{service.name}</span>
                  <span className={styles.mono}>{service.image}</span>
                  <span className={styles.muted}>
                    {ports.length === 0
                      ? t('form.noPorts')
                      : t('form.publishes', { ports: [...new Set(ports)].join(', ') })}
                  </span>
                </li>
              );
            })}
          </ul>
        </section>
        <section className={styles.group} aria-labelledby={`${formId}-shares`}>
          <h3 id={`${formId}-shares`} className={styles.subTitle}>
            {t('form.shares')}
          </h3>
          {check.shares.length === 0 ? (
            <p className={styles.muted}>{t('form.noShares')}</p>
          ) : (
            <ul className={styles.rows}>
              {check.shares.map((mount) => (
                <li key={`${mount.service}:${mount.target}`} className={styles.row}>
                  <span className={styles.name}>{mount.service}</span>
                  <span>
                    {t('form.shareMount', {
                      share: mount.path === '' ? mount.share : `${mount.share}/${mount.path}`,
                      target: mount.target,
                    })}
                  </span>
                  {mount.readOnly && <span className={styles.muted}>{t('form.readOnly')}</span>}
                </li>
              ))}
            </ul>
          )}
        </section>
        {check.missingVariables.length > 0 && (
          <p className={styles.warning}>
            {t('form.missing', {
              count: check.missingVariables.length,
              names: check.missingVariables.join(', '),
            })}
          </p>
        )}
        {missing.length > 0 ? (
          <ConsentFields name={files.name} missing={missing} consent={consent} />
        ) : (
          check.rights.length === 0 && (
            <p className={styles.good}>
              <IconShieldLock size={18} stroke={1.75} aria-hidden />
              {t('form.isolated')}
            </p>
          )
        )}
        {known > 0 && <p className={styles.muted}>{t('rights.held', { count: known })}</p>}
        <div className={styles.field}>
          <Checkbox isSelected={boxAccess} onChange={setBoxAccess}>
            {t('form.boxAccess')}
          </Checkbox>
          <p className={styles.muted}>{t('form.boxAccessHint')}</p>
        </div>
        {details === undefined && (
          <Checkbox isSelected={start} onChange={setStart}>
            {t('form.start')}
          </Checkbox>
        )}
        {needsPool && pools.isPending && <p className={styles.muted}>{t('form.loadingPools')}</p>}
        {needsPool && pools.isError && <ErrorNotice error={describeProblem(pools.error)} />}
        {needsPool && pools.data !== undefined && choices.length === 0 && (
          <p className={styles.warning}>{t('form.noPools')}</p>
        )}
        {needsPool && choices.length > 0 && (
          <Select
            label={t('form.pool')}
            description={t('form.poolHint')}
            options={choices.map((choice) => ({ id: choice, label: choice }))}
            value={chosenPool}
            onChange={(key) => {
              setPool(key === null ? null : String(key));
            }}
          />
        )}
        {save.isError && <ErrorNotice error={describeProblem(save.error)} />}
      </form>
    </Dialog>
  );
}
