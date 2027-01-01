import type { PithyxApp } from '@pithyx/sdk';
import { Button, DataTable, Toolbar, type DataTableColumn } from '@pithyx/ui';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { formatBytes } from '../../desktop/format';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { useFormatLocale } from '../../i18n';
import { IconFileText, IconListDetails, IconTerminal2 } from '../../ui/icons';
import type {
  ContainerInfo,
  ContainerUsage,
  ContainerWindow,
  PowerAction,
  ProjectSummary,
} from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import { useControl, useCpuFormat, useDateTime } from './data';
import { SystemDialog } from './Dialogs';
import { ContainerBadge, PowerButtons } from './parts';
import { containerState, imageLabel } from './model';
import styles from './Containers.module.css';

/**
 * Containers as a table with their state and use, the selected one's details on the right and Start, Stop and Restart
 * for it. The page Containers shows every one with its project, a project's page its own.
 */
export function ContainersTable({
  app,
  containers,
  projects,
  usage,
  onShowProject,
  onView,
}: {
  app: PithyxApp;
  containers: readonly ContainerInfo[];
  projects: readonly ProjectSummary[];
  usage: ReadonlyMap<string, ContainerUsage>;
  /** Opens a container's project; left out on the project's own page. */
  onShowProject?: (id: number) => void;
  /** Shows what a container writes, or a terminal in it. */
  onView: (view: ContainerWindow) => void;
}) {
  const { t } = useTranslation('containers');
  const locale = useFormatLocale();
  const cpu = useCpuFormat();
  const control = useControl(app);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [asked, setAsked] = useState<{ container: ContainerInfo; action: PowerAction } | null>(
    null,
  );
  const selected = containers.find((container) => container.id === selectedId);
  const projectOf = (container: ContainerInfo) =>
    projects.find((project) => project.id === container.projectId);
  const withProject = onShowProject !== undefined;
  const selectedProject = selected === undefined ? undefined : projectOf(selected);
  const ownerOf = (container: ContainerInfo) =>
    container.appId !== null
      ? t('containers.systemOf', { app: container.appId })
      : (projectOf(container)?.name ?? t('containers.noProject'));
  const run = (container: ContainerInfo, action: PowerAction) => {
    control.mutate({ containerId: container.id, action });
  };
  const columns: DataTableColumn<ContainerInfo>[] = [
    {
      id: 'name',
      label: t('containers.name'),
      cell: (container) =>
        withProject ? (
          <span className={styles.twoLines}>
            <span className={styles.name}>{container.name}</span>
            <span className={styles.muted}>{ownerOf(container)}</span>
          </span>
        ) : (
          <span className={styles.name}>{container.service ?? container.name}</span>
        ),
      sortValue: (container) => container.name,
    },
    {
      id: 'state',
      label: t('containers.state'),
      width: 168,
      cell: (container) => <ContainerBadge container={container} />,
      sortValue: (container) => containerState(container),
    },
    {
      id: 'image',
      label: t('containers.image'),
      hideWhenNarrow: true,
      cell: (container) => <span className={styles.mono}>{imageLabel(container.image)}</span>,
      sortValue: (container) => container.image,
    },
    {
      id: 'cpu',
      label: t('projects.cpu'),
      align: 'end',
      hideWhenNarrow: true,
      width: 88,
      cell: (container) => {
        const percent = usage.get(container.id)?.cpuPercent;
        return percent == null ? '' : cpu(percent);
      },
      sortValue: (container) => usage.get(container.id)?.cpuPercent ?? -1,
    },
    {
      id: 'memory',
      label: t('projects.memory'),
      align: 'end',
      hideWhenNarrow: true,
      width: 96,
      cell: (container) => {
        const bytes = usage.get(container.id)?.memoryBytes;
        return bytes === undefined ? '' : formatBytes(bytes, locale);
      },
      sortValue: (container) => usage.get(container.id)?.memoryBytes ?? -1,
    },
  ];
  const power = (
    <PowerButtons
      running={
        selected !== undefined && ['running', 'restarting', 'paused'].includes(selected.state)
      }
      stopped={selected !== undefined && ['exited', 'created', 'dead'].includes(selected.state)}
      isDisabled={
        selected === undefined || control.isPending || selectedProject?.state === 'working'
      }
      onPower={(action) => {
        if (selected?.appId != null) {
          setAsked({ container: selected, action });
        } else if (selected !== undefined) {
          run(selected, action);
        }
      }}
    />
  );
  return (
    <div className={styles.page}>
      {onShowProject !== undefined && (
        <Toolbar aria-label={t('containers.toolbar')}>
          {power}
          <Button
            isDisabled={selectedProject === undefined}
            onPress={() => {
              if (selectedProject !== undefined) {
                onShowProject(selectedProject.id);
              }
            }}
          >
            <IconListDetails size={18} stroke={1.75} aria-hidden />
            {t('containers.showProject')}
          </Button>
        </Toolbar>
      )}
      {control.isError && <ErrorNotice error={describeProblem(control.error)} />}
      <DataTable
        aria-label={t('containers.list')}
        columns={columns}
        items={containers}
        getKey={(container) => container.id}
        density={withProject ? 'comfortable' : 'compact'}
        selectionMode="single"
        selectedKeys={selected === undefined ? new Set() : new Set([selected.id])}
        onSelectionChange={(keys) => {
          const [first] = keys === 'all' ? [] : [...keys];
          setSelectedId(first === undefined ? null : String(first));
        }}
        defaultSort={{ column: 'name', direction: 'ascending' }}
        emptyState={t(withProject ? 'containers.empty' : 'projects.noContainers')}
        {...(selected === undefined
          ? {}
          : {
              details: (
                <ContainerDetails
                  container={selected}
                  owner={ownerOf(selected)}
                  usage={usage.get(selected.id)}
                  // The project's page has its own toolbar above for the whole project.
                  actions={withProject ? null : power}
                  onView={(view) => {
                    onView({ view, container: selected.name });
                  }}
                />
              ),
            })}
        detailsLabel={t('containers.details')}
      />
      {asked !== null && (
        <SystemDialog
          container={asked.container}
          action={asked.action}
          onClose={() => {
            setAsked(null);
          }}
          onConfirm={() => {
            run(asked.container, asked.action);
            setAsked(null);
          }}
        />
      )}
    </div>
  );
}

function ContainerDetails({
  container,
  owner,
  usage,
  actions,
  onView,
}: {
  container: ContainerInfo;
  owner: string;
  usage: ContainerUsage | undefined;
  actions: ReactNode;
  onView: (view: ContainerWindow['view']) => void;
}) {
  const { t } = useTranslation('containers');
  const locale = useFormatLocale();
  const cpu = useCpuFormat();
  const dateTime = useDateTime();
  return (
    <div className={styles.details}>
      <div className={styles.detailsHead}>
        <span className={styles.detailsName}>{container.name}</span>
        <span>
          <ContainerBadge container={container} />
        </span>
      </div>
      {actions !== null && <div className={styles.buttons}>{actions}</div>}
      <div className={styles.buttons}>
        <Button
          size="sm"
          onPress={() => {
            onView('logs');
          }}
        >
          <IconFileText size={16} stroke={1.75} aria-hidden />
          {t('output.title')}
        </Button>
        <Button
          size="sm"
          isDisabled={container.state !== 'running'}
          onPress={() => {
            onView('terminal');
          }}
        >
          <IconTerminal2 size={16} stroke={1.75} aria-hidden />
          {t('terminal.title')}
        </Button>
      </div>
      <dl className={styles.facts}>
        <dt>{t('containers.project')}</dt>
        <dd>{owner}</dd>
        <dt>{t('containers.image')}</dt>
        <dd className={styles.mono}>{container.image}</dd>
        <dt>{t('containers.ports')}</dt>
        <dd>
          {container.ports.length === 0 ? (
            t('containers.none')
          ) : (
            <ul className={styles.plainList}>
              {container.ports.map((port) => (
                <li
                  key={`${String(port.port)}/${port.protocol}/${String(port.hostPort)}/${port.hostIp ?? ''}`}
                >
                  {port.hostPort === null
                    ? t('containers.portInside', {
                        port: String(port.port),
                        protocol: port.protocol,
                      })
                    : t('containers.port', {
                        host:
                          port.hostIp === null
                            ? String(port.hostPort)
                            : `${port.hostIp}:${String(port.hostPort)}`,
                        port: String(port.port),
                        protocol: port.protocol,
                      })}
                </li>
              ))}
            </ul>
          )}
        </dd>
        {usage !== undefined && (
          <>
            {usage.cpuPercent !== null && (
              <>
                <dt>{t('projects.cpu')}</dt>
                <dd>{cpu(usage.cpuPercent)}</dd>
              </>
            )}
            <dt>{t('projects.memory')}</dt>
            <dd>{formatBytes(usage.memoryBytes, locale)}</dd>
            {usage.receivedBytes !== null && usage.sentBytes !== null && (
              <>
                <dt>{t('containers.network')}</dt>
                <dd>
                  {t('containers.networkValue', {
                    received: formatBytes(usage.receivedBytes, locale),
                    sent: formatBytes(usage.sentBytes, locale),
                  })}
                </dd>
              </>
            )}
          </>
        )}
        {container.startedAt !== null && (
          <>
            <dt>{t('containers.started')}</dt>
            <dd>{dateTime(container.startedAt)}</dd>
          </>
        )}
        {container.finishedAt !== null && container.state !== 'running' && (
          <>
            <dt>{t('containers.finished')}</dt>
            <dd>{dateTime(container.finishedAt)}</dd>
          </>
        )}
        {container.restartCount > 0 && (
          <>
            <dt>{t('containers.restarts')}</dt>
            <dd>{container.restartCount}</dd>
          </>
        )}
      </dl>
    </div>
  );
}
