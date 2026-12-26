import type { PithyxApp } from '@pithyx/sdk';
import { Button, Checkbox, Dialog, Radio, RadioGroup, Select, TextField } from '@pithyx/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { formatBytes } from '../../desktop/format';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { useFormatLocale } from '../../i18n';
import {
  IconCloudUpload,
  IconDeviceDesktop,
  IconFolder,
  IconFolderShare,
  IconServer,
  IconServer2,
} from '../../ui/icons';
import {
  backupsCall,
  jobsKey,
  sourcesKey,
  type BackupJob,
  type BackupTarget,
} from '../sdk/backups';
import { manifestText } from '../installed';
import { describeProblem } from '../storage/shared';
import { AppPicker } from './AppPicker';
import { freeName, targetNameOf } from './guide';
import {
  closeOn,
  draftOf,
  NEW_SCHEDULE,
  repositoryFor,
  ScheduleField,
  settingsOf,
  type Draft,
} from './JobDialogs';
import type { Schedule } from './schedule';
import { parseShare } from './share';
import { ServerPassword, ShareFields, useReplaceTarget, useScan } from './TargetDialogs';
import styles from './Backup.module.css';

const STEPS = ['where', 'what', 'apps', 'when'] as const;
/** The steps to open a backup that is there already. */
const OPEN_STEPS = ['where', 'which'] as const;
type Step = (typeof STEPS)[number] | (typeof OPEN_STEPS)[number];

/** Where a backup goes: a target the box has, or a new place. */
type Place = 'existing' | 'share' | 'storage' | 'box' | 'server';

const PLACES = [
  ['share', <IconFolderShare key="share" size={28} stroke={1.5} />],
  ['storage', <IconCloudUpload key="storage" size={28} stroke={1.5} />],
  ['box', <IconDeviceDesktop key="box" size={28} stroke={1.5} />],
  ['server', <IconServer2 key="server" size={28} stroke={1.5} />],
] as const;

/** Rented storage often offers what the box needs on port 23 and something less on 22, so 23 is tried first. */
const PORTS: Record<Exclude<Place, 'existing' | 'share'>, readonly number[]> = {
  storage: [23, 22],
  box: [22],
  server: [22],
};

const PRESETS = ['daily', 'weekly', 'hourly', 'other'] as const;
type Preset = (typeof PRESETS)[number];

const PRESET_SCHEDULES: Record<Exclude<Preset, 'other'>, Schedule> = {
  daily: NEW_SCHEDULE,
  weekly: { kind: 'weekly', day: 0, time: '02:00' },
  hourly: { kind: 'hourly', minute: 0 },
};

/** A choice as a card with its icon; the cards of one `name` are one radio group. */
function ChoiceCard({
  name,
  icon,
  title,
  text,
  checked,
  onSelect,
}: {
  name: string;
  icon: ReactNode;
  title: string;
  text: string;
  checked: boolean;
  onSelect: () => void;
}) {
  return (
    <label className={`${styles.chooserCard} ${styles.guideCard}`}>
      <input
        type="radio"
        name={name}
        className={styles.visuallyHidden}
        checked={checked}
        onChange={onSelect}
      />
      <span className={styles.guideIcon} aria-hidden>
        {icon}
      </span>
      <span className={styles.chooserTitle}>{title}</span>
      <span className={styles.chooserText}>{text}</span>
    </label>
  );
}

/**
 * A new box backup in a few questions (#440, D427): where to, which folders, which apps (#468, D436) and when. A new place is set up with the user's
 * password there (D426); everything else has a default. **More settings** goes on in the full dialog with what was
 * answered so far. With `openExisting` it opens a backup that is there already, of another box or of this one before it was
 * installed again (D434): where it is, then which one of those the box finds there, with its key.
 */
export function GuideDialog({
  app,
  jobs,
  targets,
  openExisting = false,
  onClose,
  onCreated,
  onMore,
}: {
  app: PithyxApp;
  jobs: readonly BackupJob[];
  targets: readonly BackupTarget[];
  openExisting?: boolean;
  onClose: () => void;
  /** A new backup with its key, or one that was opened, without. */
  onCreated: (job: BackupJob, key: string | null) => void;
  onMore: (draft: Partial<Draft>) => void;
}) {
  const { t, i18n } = useTranslation('backup');
  const locale = useFormatLocale();
  const queryClient = useQueryClient();
  const placeName = useId();
  const [step, setStep] = useState<Step>('where');
  const [place, setPlace] = useState<Place>(targets.length > 0 ? 'existing' : 'share');
  const [targetId, setTargetId] = useState<number | null>(targets[0]?.id ?? null);
  const [host, setHost] = useState('');
  const [share, setShare] = useState('');
  const [user, setUser] = useState('');
  const [password, setPassword] = useState('');
  const [folders, setFolders] = useState<ReadonlySet<number>>(new Set());
  const [apps, setApps] = useState<string[]>([]);
  const [preset, setPreset] = useState<Preset>('daily');
  const [other, setOther] = useState<Schedule>(NEW_SCHEDULE);
  const [name, setName] = useState<string | null>(null);
  const [repository, setRepository] = useState<string | null>(null);
  const [key, setKey] = useState('');
  const afterPlace: Step = openExisting ? 'which' : 'what';

  // The server that answered, whose fingerprint waits to be confirmed.
  const { scan, chosen } = useScan(app);
  const [port, setPort] = useState<number | null>(null);
  const replace = useReplaceTarget();
  const find = useMutation({
    mutationFn: async () => {
      const ports = place === 'existing' || place === 'share' ? [] : PORTS[place];
      for (const candidate of ports) {
        try {
          await scan.mutateAsync({ host: host.trim(), port: candidate });
          return candidate;
        } catch (error) {
          if (candidate === ports.at(-1)) {
            throw error;
          }
        }
      }
      return 22;
    },
    onSuccess: setPort,
  });
  const shared = parseShare(share);
  const connect = useMutation({
    mutationFn: () => {
      const server =
        place === 'share'
          ? { kind: 'smb' as const, ...(shared ?? { host: '' }) }
          : { kind: 'sftp' as const, host: host.trim(), port: port ?? 22, hostKey: chosen };
      return backupsCall(app, 'internal.admin.backups.create', {
        ...server,
        name: freeName(
          targetNameOf(server.host),
          targets.map((target) => target.name),
        ),
        user: user.trim(),
        purpose: 'target',
        password,
      });
    },
    onSuccess: (target) => {
      setPassword('');
      replace(target);
      setTargetId(target.id);
      // A folder that cannot be used or a refused key: the step stays and says so.
      if (target.lastTest?.succeeded === true) {
        setPlace('existing');
        setPort(null);
        setStep(afterPlace);
      }
    },
  });
  const failedTest = connect.data?.lastTest?.succeeded === false ? connect.data.lastTest : null;

  const sources = useQuery({
    queryKey: sourcesKey,
    queryFn: () => backupsCall(app, 'internal.admin.backups.sources', {}),
  });
  const list = sources.data?.sources ?? [];
  const appOptions = sources.data?.apps ?? [];
  // Without an installed app there is nothing to ask.
  const steps: readonly Step[] = openExisting
    ? OPEN_STEPS
    : STEPS.filter((entry) => entry !== 'apps' || appOptions.length > 0);
  const picked = list.filter((source) => folders.has(source.shareId));
  const pickedApps = appOptions.filter((option) => apps.includes(option.id));
  const appNames = pickedApps.map(
    (option) => manifestText(option.name, i18n.language) || option.id,
  );
  const sizeOf = (entries: readonly { sizeBytes?: number | null }[]) =>
    entries.reduce((total, entry) => total + (entry.sizeBytes ?? 0), 0);
  const bytes = sizeOf(picked);
  const target = targets.find((entry) => entry.id === targetId) ?? connect.data;
  const schedule = preset === 'other' ? other : PRESET_SCHEDULES[preset];
  const suggested = freeName(
    picked.length + pickedApps.length === 1
      ? (picked[0]?.name.split('/').at(-1) ?? appNames[0] ?? '')
      : t('guide.name'),
    jobs.map((job) => job.settings.name),
  );
  const jobName = name ?? suggested;
  const answers: Partial<Draft> = {
    name: jobName,
    repository: repositoryFor(jobName) || 'backup',
    targetId: target?.id ?? null,
    sources: picked.map(({ shareId }) => ({ shareId, path: '' })),
    apps: pickedApps.map(({ id }) => id),
    schedule,
  };
  const settings = settingsOf({ ...draftOf(undefined, targets), ...answers });
  const create = useMutation({
    mutationFn: async () => {
      if (settings === undefined || target === undefined) {
        return undefined;
      }
      const created = await backupsCall(app, 'internal.admin.backups.createJob', {
        targetId: target.id,
        repository: answers.repository ?? '',
        existingKey: null,
        settings,
      });
      // The backup is there now: a first run that cannot start shows on it, not here.
      await backupsCall(app, 'internal.admin.backups.start', {
        id: created.job.id,
        kind: 'run',
      }).catch(() => undefined);
      return created;
    },
    onSuccess: async (created) => {
      await queryClient.invalidateQueries({ queryKey: jobsKey });
      if (created?.key != null) {
        onCreated(created.job, created.key);
      } else {
        onClose();
      }
    },
  });

  const found = useQuery({
    queryKey: ['backups', 'repositories', target?.id],
    queryFn: () => backupsCall(app, 'internal.admin.backups.repositories', { id: target?.id ?? 0 }),
    enabled: step === 'which' && target !== undefined,
    retry: false,
  });
  const repositories = found.data?.repositories ?? [];
  const openable = repositories.filter((entry) => entry.jobId === null);
  const chosenRepository = repository ?? openable[0]?.repository ?? null;
  const openBackup = useMutation({
    mutationFn: () =>
      backupsCall(app, 'internal.admin.backups.createJob', {
        targetId: target?.id ?? 0,
        repository: chosenRepository ?? '',
        existingKey: key.trim(),
        settings: {
          name: freeName(
            chosenRepository?.split('/').at(-1) ?? '',
            jobs.map((job) => job.settings.name),
          ),
          // Without folders and switched off: it is only there to restore from.
          sources: [],
          apps: [],
          schedule: '0 2 * * *',
          enabled: false,
          retention: { last: 0, hourly: 0, daily: 0, weekly: 0, monthly: 0, yearly: 0 },
          checkSchedule: null,
          checkReadPercent: 0,
          testSchedule: null,
          testLimitGib: 0,
          uploadLimitKib: 0,
          downloadLimitKib: 0,
          overdueHours: null,
          excludes: [],
        },
      }),
    onSuccess: async (created) => {
      await queryClient.invalidateQueries({ queryKey: jobsKey });
      onCreated(created.job, null);
    },
  });

  const confirming = step === 'where' && port !== null;
  const isNew = place !== 'existing';
  const filled =
    (place === 'share' ? shared !== undefined : host.trim() !== '') &&
    user.trim() !== '' &&
    password !== '';
  const back = () => {
    connect.reset();
    create.reset();
    openBackup.reset();
    if (step === 'where') {
      setPort(null);
    } else {
      setStep(steps[steps.indexOf(step) - 1] ?? 'where');
    }
  };

  const next =
    step === 'which' ? (
      <Button
        variant="primary"
        isDisabled={chosenRepository === null || key.trim() === '' || openBackup.isPending}
        onPress={() => {
          openBackup.mutate();
        }}
      >
        {t('guide.open')}
      </Button>
    ) : step === 'when' ? (
      <Button
        variant="primary"
        isDisabled={settings === undefined || create.isPending}
        onPress={() => {
          create.mutate();
        }}
      >
        {t('guide.create')}
      </Button>
    ) : step === 'what' || step === 'apps' ? (
      <Button
        variant="primary"
        // Only apps is fine too, so the folders may stay empty while the apps are still to come.
        isDisabled={
          picked.length + pickedApps.length === 0 && !(step === 'what' && steps.includes('apps'))
        }
        onPress={() => {
          setStep(steps[steps.indexOf(step) + 1] ?? 'when');
        }}
      >
        {t('form.next')}
      </Button>
    ) : confirming ? (
      <Button
        variant="primary"
        isDisabled={chosen === '' || connect.isPending || failedTest !== null}
        onPress={() => {
          connect.mutate();
        }}
      >
        {t('add.confirm')}
      </Button>
    ) : isNew ? (
      <Button
        variant="primary"
        isDisabled={!filled || find.isPending || connect.isPending}
        onPress={() => {
          if (place === 'share') {
            connect.mutate();
          } else {
            find.mutate();
          }
        }}
      >
        {t('guide.connect')}
      </Button>
    ) : (
      <Button
        variant="primary"
        isDisabled={target === undefined}
        onPress={() => {
          setStep(afterPlace);
        }}
      >
        {t('form.next')}
      </Button>
    );

  // On a small screen the answer of the server appears below the fields, out of sight.
  const content = useRef<HTMLDivElement>(null);
  const answered = [connect, find, found, openBackup, create].some((call) => call.isError);
  const waiting = connect.isPending || find.isPending;
  useEffect(() => {
    if (answered || waiting) {
      content.current
        ?.querySelector(answered ? '[role=alert]' : '[role=status]')
        ?.scrollIntoView({ block: 'nearest' });
    }
  }, [answered, waiting]);

  return (
    <Dialog
      isOpen
      onOpenChange={closeOn(onClose)}
      title={t(
        confirming
          ? 'guide.confirm.title'
          : openExisting && step === 'where'
            ? 'guide.which.whereTitle'
            : `guide.${step}.title`,
      )}
      size="large"
      actions={
        <>
          {step === 'where' && !confirming ? (
            <Button onPress={onClose}>{t('form.cancel')}</Button>
          ) : (
            <Button isDisabled={connect.isPending || create.isPending} onPress={back}>
              {t('form.back')}
            </Button>
          )}
          {next}
        </>
      }
    >
      <div ref={content} className={styles.form}>
        <ol className={styles.guideSteps} aria-label={t('guide.steps')}>
          {steps.map((entry, index) => (
            <li
              key={entry}
              data-state={
                entry === step ? 'current' : index < steps.indexOf(step) ? 'done' : undefined
              }
              aria-current={entry === step ? 'step' : undefined}
            >
              <span className={styles.guideNumber} aria-hidden>
                {index + 1}
              </span>
              {t(
                openExisting && entry === 'where' ? 'guide.which.whereStep' : `guide.${entry}.step`,
              )}
            </li>
          ))}
        </ol>
        {!confirming && (
          <p className={styles.muted}>
            {t(openExisting && step === 'where' ? 'guide.which.whereText' : `guide.${step}.text`)}
          </p>
        )}

        {step === 'where' && !confirming && (
          <>
            <fieldset className={styles.chooser}>
              <legend className={styles.visuallyHidden}>{t('guide.where.title')}</legend>
              {targets.length > 0 && (
                <ChoiceCard
                  name={placeName}
                  icon={<IconServer size={28} stroke={1.5} />}
                  title={t('guide.place.existing.title')}
                  text={t('guide.place.existing.text')}
                  checked={place === 'existing'}
                  onSelect={() => {
                    setPlace('existing');
                  }}
                />
              )}
              {PLACES.map(([id, icon]) => (
                <ChoiceCard
                  key={id}
                  name={placeName}
                  icon={icon}
                  title={t(`guide.place.${id}.title`)}
                  text={t(`guide.place.${id}.text`)}
                  checked={place === id}
                  onSelect={() => {
                    connect.reset();
                    find.reset();
                    setPlace(id);
                  }}
                />
              ))}
            </fieldset>
            {place === 'share' ? (
              <>
                <ShareFields share={share} user={user} onShare={setShare} onUser={setUser} />
                <ServerPassword
                  value={password}
                  hint={t('share.passwordHint')}
                  onChange={setPassword}
                />
                {connect.isPending && (
                  <p className={styles.muted} role="status">
                    {t('share.connecting')}
                  </p>
                )}
                {connect.isError && <ErrorNotice error={describeProblem(connect.error)} />}
              </>
            ) : isNew ? (
              <>
                <div className={styles.inline}>
                  <TextField
                    label={t('guide.address')}
                    value={host}
                    onChange={setHost}
                    autoCapitalize="none"
                    autoComplete="off"
                    isRequired
                  />
                  <TextField
                    label={t('form.user')}
                    value={user}
                    onChange={setUser}
                    autoCapitalize="none"
                    autoComplete="off"
                    isRequired
                  />
                </div>
                <ServerPassword value={password} hint={t('password.hint')} onChange={setPassword} />
                {place === 'box' && <p className={styles.hint}>{t('guide.place.box.hint')}</p>}
              </>
            ) : (
              <Select
                label={t('jobForm.target')}
                options={targets.map((entry) => ({ id: String(entry.id), label: entry.name }))}
                value={targetId === null ? null : String(targetId)}
                onChange={(id) => {
                  setTargetId(id === null ? null : Number(id));
                }}
              />
            )}
            {find.isPending && (
              <p className={styles.muted} role="status">
                {t('guide.finding')}
              </p>
            )}
            {find.isError && <ErrorNotice error={describeProblem(find.error)} />}
          </>
        )}

        {confirming && (
          <>
            <p>{t('add.found', { host: host.trim() })}</p>
            <p className={`${styles.mono} ${styles.breakable}`}>
              {scan.data?.keys.find((key) => key.key === chosen)?.fingerprint}
            </p>
            <details className={styles.more}>
              <summary>{t('add.fingerprintHelp')}</summary>
              <p className={styles.muted}>{t('add.fingerprints')}</p>
            </details>
            {connect.isPending && (
              <p className={styles.muted} role="status">
                {t('add.settingUp')}
              </p>
            )}
            {connect.isError && <ErrorNotice error={describeProblem(connect.error)} />}
            {failedTest?.errorCode != null && (
              <>
                <ErrorNotice
                  error={describeProblem({
                    code: failedTest.errorCode,
                    params: (failedTest.errorParams ?? {}) as Record<string, unknown>,
                    requestId: '',
                  })}
                />
                <p className={styles.muted}>{t('guide.savedAnyway')}</p>
              </>
            )}
          </>
        )}

        {step === 'which' && (
          <>
            {found.isPending && (
              <p className={styles.muted} role="status">
                {t('guide.which.searching')}
              </p>
            )}
            {found.isError && <ErrorNotice error={describeProblem(found.error)} />}
            {found.isSuccess && openable.length === 0 && (
              <p role="status">
                {t(repositories.length === 0 ? 'guide.which.none' : 'guide.which.allOpen')}
              </p>
            )}
            {openable.length > 0 && (
              <>
                <RadioGroup
                  label={t('guide.which.found', { target: target?.name ?? '' })}
                  value={chosenRepository ?? ''}
                  onChange={setRepository}
                >
                  {openable.map((entry) => (
                    <Radio key={entry.repository} value={entry.repository}>
                      {t('guide.which.entry', {
                        name: entry.repository,
                        count: entry.versions,
                      })}
                    </Radio>
                  ))}
                </RadioGroup>
                <TextField
                  label={t('jobForm.existingKey')}
                  description={t('guide.which.keyHint')}
                  autoCapitalize="none"
                  autoComplete="off"
                  spellCheck="false"
                  value={key}
                  onChange={setKey}
                  isRequired
                />
                {openBackup.isPending && (
                  <p className={styles.muted} role="status">
                    {t('guide.which.opening')}
                  </p>
                )}
                {openBackup.isError && <ErrorNotice error={describeProblem(openBackup.error)} />}
              </>
            )}
          </>
        )}

        {step === 'what' && (
          <>
            {sources.isError && <ErrorNotice error={describeProblem(sources.error)} />}
            <ul className={styles.guideFolders} aria-label={t('jobForm.sources')}>
              {list.map((source) => {
                const usable = source.supported && source.available;
                return (
                  <li key={source.shareId}>
                    <Checkbox
                      isSelected={folders.has(source.shareId)}
                      isDisabled={!usable}
                      onChange={(on) => {
                        const chosenFolders = new Set(folders);
                        if (on) {
                          chosenFolders.add(source.shareId);
                        } else {
                          chosenFolders.delete(source.shareId);
                        }
                        setFolders(chosenFolders);
                      }}
                    >
                      <span className={styles.guideFolder}>
                        <IconFolder size={18} stroke={1.75} aria-hidden />
                        {source.home
                          ? t('guide.home', { name: source.name.split('/').at(-1) })
                          : source.name}
                      </span>
                    </Checkbox>
                    <span className={styles.muted}>
                      {!source.supported
                        ? t('guide.unsupported')
                        : !source.available
                          ? t('guide.unavailable')
                          : source.sizeBytes == null
                            ? ''
                            : formatBytes(source.sizeBytes, locale)}
                    </span>
                  </li>
                );
              })}
            </ul>
            <p className={styles.muted} role="status">
              {t('guide.picked', { count: picked.length, size: formatBytes(bytes, locale) })}
            </p>
          </>
        )}

        {step === 'apps' && (
          <>
            <AppPicker options={appOptions} picked={apps} onChange={setApps} />
            <p className={styles.muted} role="status">
              {t('apps.picked', {
                count: pickedApps.length,
                size: formatBytes(sizeOf(pickedApps), locale),
              })}
            </p>
          </>
        )}

        {step === 'when' && (
          <>
            <RadioGroup
              label={t('guide.when.step')}
              value={preset}
              onChange={(value) => {
                setPreset(PRESETS.find((entry) => entry === value) ?? 'daily');
              }}
            >
              {PRESETS.map((entry) => (
                <Radio key={entry} value={entry}>
                  {t(`guide.every.${entry}`)}
                </Radio>
              ))}
            </RadioGroup>
            {preset === 'other' && (
              <ScheduleField
                label={t('jobForm.schedule')}
                hint={t('jobForm.scheduleHint')}
                value={other}
                onChange={setOther}
              />
            )}
            <TextField label={t('guide.nameLabel')} value={jobName} onChange={setName} isRequired />
            <dl className={styles.guideSummary}>
              <dt>{t('guide.where.step')}</dt>
              <dd>{target?.name}</dd>
              {picked.length > 0 && (
                <>
                  <dt>{t('guide.what.step')}</dt>
                  <dd>
                    {picked.map((source) => source.name).join(', ')} ({formatBytes(bytes, locale)})
                  </dd>
                </>
              )}
              {pickedApps.length > 0 && (
                <>
                  <dt>{t('guide.apps.step')}</dt>
                  <dd>
                    {appNames.join(', ')} ({formatBytes(sizeOf(pickedApps), locale)})
                  </dd>
                </>
              )}
              <dt>{t('guide.versions')}</dt>
              <dd>{t('guide.versionsValue')}</dd>
            </dl>
            <p className={styles.muted}>{t('guide.keyNote')}</p>
            <div className={styles.row}>
              <Button
                size="sm"
                variant="quiet"
                isDisabled={create.isPending}
                onPress={() => {
                  onMore(answers);
                }}
              >
                {t('jobForm.advanced')}
              </Button>
            </div>
            {create.isError && <ErrorNotice error={describeProblem(create.error)} />}
          </>
        )}
      </div>
    </Dialog>
  );
}
