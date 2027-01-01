import type { PithyxApp } from '@pithyx/sdk';
import { Button, ProgressBar, Select, StatusBadge } from '@pithyx/ui';
import { useTranslation } from 'react-i18next';
import { formatBytes } from '../../desktop/format';
import { AppIcon } from '../../shell/AppIcon';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { useFormatLocale } from '../../i18n';
import {
  IconExternalLink,
  IconPlayerPlay,
  IconPlayerStop,
  IconRefresh,
  IconStack2,
} from '../../ui/icons';
import type { ContainerInfo, PowerAction, ProjectSummary } from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import type { Job } from './data';
import {
  CONTAINER_TONES,
  PROJECT_TONES,
  containerState,
  projectState,
  toneOf,
  type WebAddress,
} from './model';
import { SYMBOLS } from './symbols';
import styles from './Containers.module.css';

/** A project's tile: its picture, its symbol in the project's colour, or the default. */
export function ProjectTile({ project, size = 32 }: { project: ProjectSummary; size?: number }) {
  const symbol = project.icon?.symbol ?? null;
  const glyph =
    symbol !== null && Object.hasOwn(SYMBOLS, symbol)
      ? SYMBOLS[symbol as keyof typeof SYMBOLS]
      : IconStack2;
  return (
    <AppIcon
      app={{ icon: project.icon?.url ?? glyph, tone: toneOf(project.id) }}
      size={size}
      className={styles.tile}
    />
  );
}

export function ProjectBadge({
  project,
  containers,
}: {
  project: ProjectSummary;
  containers: readonly ContainerInfo[];
}) {
  const { t } = useTranslation('containers');
  const state = projectState(project, containers);
  return <StatusBadge tone={PROJECT_TONES[state]}>{t(`state.${state}`)}</StatusBadge>;
}

export function ContainerBadge({ container }: { container: ContainerInfo }) {
  const { t } = useTranslation('containers');
  const state = containerState(container);
  return (
    <StatusBadge tone={CONTAINER_TONES[state]}>
      {state === 'failed'
        ? t('containerState.failed', { code: container.exitCode ?? 0 })
        : t(`containerState.${state}`)}
    </StatusBadge>
  );
}

/**
 * A project's first web interface as a link with its port; the others are counted and listed in the details. Only a
 * running project can be said to have none.
 */
export function AddressLinks({
  addresses,
  running,
}: {
  addresses: readonly WebAddress[];
  running: boolean;
}) {
  const { t } = useTranslation('containers');
  const [first, ...more] = addresses;
  if (first === undefined) {
    return running ? <span className={styles.muted}>{t('projects.noAddress')}</span> : null;
  }
  return (
    <span className={styles.address}>
      <AddressLink address={first} />
      {more.length > 0 && (
        <span className={styles.muted}>{t('projects.moreAddresses', { count: more.length })}</span>
      )}
    </span>
  );
}

export function AddressLink({ address }: { address: WebAddress }) {
  const { t } = useTranslation('containers');
  return (
    <a
      className={styles.link}
      href={address.url}
      target="_blank"
      rel="noreferrer"
      aria-label={t('projects.openWeb', { port: String(address.port) })}
      // The row below selects on a press; the link only opens.
      onPointerDown={(event) => {
        event.stopPropagation();
      }}
      onClick={(event) => {
        event.stopPropagation();
      }}
    >
      <IconExternalLink size={16} stroke={1.75} aria-hidden />
      {new URL(address.url).host}
    </a>
  );
}

/** What the box does with a project right now, or why it does not run as wanted. */
export function ProjectNotice({ project, job }: { project: ProjectSummary; job: Job | undefined }) {
  const { t } = useTranslation('jobs');
  if (job !== undefined) {
    const { itemsDone, itemsTotal } = job.progress;
    const kind = `kinds.${job.kind.replaceAll('.', '_')}` as 'kinds.containers_project_start';
    return (
      <ProgressBar
        label={t(kind)}
        {...(itemsTotal === 0
          ? { isIndeterminate: true, showValue: false }
          : { value: (itemsDone / itemsTotal) * 100 })}
      />
    );
  }
  return project.problem === null || project.state === 'working' ? null : (
    <ErrorNotice error={describeProblem(project.problem)} />
  );
}

/** Start, Stop and Restart; `running` says what makes sense now. */
export function PowerButtons({
  running,
  stopped,
  isDisabled,
  onPower,
}: {
  /** Something runs, so it can be stopped and restarted. */
  running: boolean;
  /** Something does not run, so it can be started. */
  stopped: boolean;
  isDisabled: boolean;
  onPower: (action: PowerAction) => void;
}) {
  const { t } = useTranslation('containers');
  return (
    <>
      <Button
        isDisabled={isDisabled || !stopped}
        onPress={() => {
          onPower('start');
        }}
      >
        <IconPlayerPlay size={18} stroke={1.75} aria-hidden />
        {t('power.start')}
      </Button>
      <Button
        isDisabled={isDisabled || !running}
        onPress={() => {
          onPower('stop');
        }}
      >
        <IconPlayerStop size={18} stroke={1.75} aria-hidden />
        {t('power.stop')}
      </Button>
      <Button
        isDisabled={isDisabled || !running}
        onPress={() => {
          onPower('restart');
        }}
      >
        <IconRefresh size={18} stroke={1.75} aria-hidden />
        {t('power.restart')}
      </Button>
    </>
  );
}

/** What of {@link PowerButtons} fits a project: one that should run and does not can be started again or stopped. */
export function projectPower(project: ProjectSummary | undefined) {
  return {
    running: project !== undefined && project.state !== 'stopped',
    stopped: project !== undefined && project.state !== 'running',
    isDisabled: project === undefined || project.state === 'working',
  };
}

/** The user's two-factor state decides whether a confirmation asks for a code. */
export const usesTwoFactor = (app: PithyxApp): boolean => app.context.user.twoFactor;

const OUTPUT_LIMITS = [10, 50, 100, 250, 500, 1000];
const MEGABYTE = 1_000_000;

/** How much output a container keeps; a project can leave it to the app's settings with null. */
export function OutputLimit({
  value,
  boxLimit,
  isDisabled,
  onChange,
}: {
  value: number | null;
  /** The setting of the app, offered as the first choice of a project; left out in the app's own settings. */
  boxLimit?: number;
  isDisabled: boolean;
  onChange: (value: number | null) => void;
}) {
  const { t } = useTranslation('containers');
  const locale = useFormatLocale();
  const size = (megabytes: number) => formatBytes(megabytes * MEGABYTE, locale);
  // A size set over the API is offered too.
  const sizes = [...new Set([...OUTPUT_LIMITS, ...(value === null ? [] : [value])])].sort(
    (a, b) => a - b,
  );
  return (
    <Select
      aria-label={t('output.limitLabel')}
      isDisabled={isDisabled}
      options={[
        ...(boxLimit === undefined
          ? []
          : [{ id: 'box', label: t('output.boxLimit', { size: size(boxLimit) }) }]),
        ...sizes.map((entry) => ({ id: String(entry), label: size(entry) })),
      ]}
      value={value === null ? 'box' : String(value)}
      onChange={(key) => {
        onChange(key === null || key === 'box' ? null : Number(key));
      }}
    />
  );
}
