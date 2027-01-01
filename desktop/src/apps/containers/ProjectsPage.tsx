import type { PithyxApp } from '@pithyx/sdk';
import {
  Button,
  Card,
  DataTable,
  Toolbar,
  ToolbarSeparator,
  type DataTableColumn,
} from '@pithyx/ui';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { formatBytes } from '../../desktop/format';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { useFormatLocale } from '../../i18n';
import {
  IconLayoutGrid,
  IconListDetails,
  IconMenu2,
  IconPlus,
  IconStack2,
  IconTrash,
} from '../../ui/icons';
import type { ContainerOverview, ContainerUsage, ProjectSummary } from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import { containersOf, useCpuFormat, usePower, useProjectJobs } from './data';
import { projectState, usageOf, webAddresses } from './model';
import {
  AddressLink,
  AddressLinks,
  ContainerBadge,
  PowerButtons,
  ProjectBadge,
  ProjectNotice,
  ProjectTile,
  projectPower,
} from './parts';
import styles from './Containers.module.css';

export type ProjectsView = 'table' | 'cards';

/** Every project with its state, address and use, as a table with a details pane or as cards. */
export function ProjectsPage({
  app,
  overview,
  usage,
  view,
  onView,
  selectedId,
  onSelect,
  onAdd,
  onShow,
  onRemove,
}: {
  app: PithyxApp;
  overview: ContainerOverview;
  usage: ReadonlyMap<string, ContainerUsage>;
  view: ProjectsView;
  onView: (view: ProjectsView) => void;
  selectedId: number | null;
  onSelect: (id: number | null) => void;
  onAdd: () => void;
  onShow: (project: ProjectSummary) => void;
  onRemove: (project: ProjectSummary) => void;
}) {
  const { t } = useTranslation('containers');
  const locale = useFormatLocale();
  const cpu = useCpuFormat();
  const power = usePower(app);
  const jobs = useProjectJobs();
  const [host] = useState(() => window.location.hostname);
  const projects = overview.projects;
  const selected = projects.find((project) => project.id === selectedId);
  const of = (project: ProjectSummary) => containersOf(overview, project.id);
  const addressesOf = (project: ProjectSummary) => webAddresses(of(project), host);
  const usedBy = (project: ProjectSummary) => usageOf(of(project), usage);

  if (projects.length === 0) {
    return (
      <div className={styles.empty}>
        <span className={styles.emptyIcon} aria-hidden>
          <IconStack2 size={24} stroke={1.75} />
        </span>
        <h2 className={styles.emptyTitle}>{t('projects.emptyTitle')}</h2>
        <p>{t('projects.empty')}</p>
        <Button variant="primary" onPress={onAdd}>
          <IconPlus size={18} stroke={1.75} aria-hidden />
          {t('projects.add')}
        </Button>
      </div>
    );
  }

  const columns: DataTableColumn<ProjectSummary>[] = [
    {
      id: 'name',
      label: t('projects.name'),
      cell: (project) => (
        <span className={styles.nameCell}>
          <ProjectTile project={project} />
          <span className={styles.twoLines}>
            <span className={styles.name}>{project.name}</span>
            <span className={styles.muted}>
              {t('status.containers', { count: of(project).length })}
            </span>
          </span>
        </span>
      ),
      sortValue: (project) => project.name,
    },
    {
      id: 'state',
      label: t('projects.state'),
      width: 168,
      cell: (project) => <ProjectBadge project={project} containers={of(project)} />,
      sortValue: (project) => projectState(project, of(project)),
    },
    {
      id: 'address',
      label: t('projects.address'),
      hideWhenNarrow: true,
      cell: (project) => (
        <AddressLinks
          addresses={addressesOf(project)}
          running={containersOf(overview, project.id).some((entry) => entry.state === 'running')}
        />
      ),
      sortValue: (project) => addressesOf(project)[0]?.port ?? 0,
    },
    {
      id: 'cpu',
      label: t('projects.cpu'),
      align: 'end',
      hideWhenNarrow: true,
      width: 88,
      cell: (project) => {
        const percent = usedBy(project)?.cpuPercent;
        return percent == null ? '' : cpu(percent);
      },
      sortValue: (project) => usedBy(project)?.cpuPercent ?? -1,
    },
    {
      id: 'memory',
      label: t('projects.memory'),
      align: 'end',
      hideWhenNarrow: true,
      width: 96,
      cell: (project) => {
        const bytes = usedBy(project)?.memoryBytes;
        return bytes === undefined ? '' : formatBytes(bytes, locale);
      },
      sortValue: (project) => usedBy(project)?.memoryBytes ?? -1,
    },
  ];

  return (
    <div className={styles.page}>
      <Toolbar
        aria-label={t('projects.toolbar')}
        end={
          <Button
            onPress={() => {
              onView(view === 'table' ? 'cards' : 'table');
            }}
          >
            {view === 'table' ? (
              <IconLayoutGrid size={18} stroke={1.75} aria-hidden />
            ) : (
              <IconMenu2 size={18} stroke={1.75} aria-hidden />
            )}
            {t(view === 'table' ? 'projects.cards' : 'projects.table')}
          </Button>
        }
      >
        <Button variant="primary" onPress={onAdd}>
          <IconPlus size={18} stroke={1.75} aria-hidden />
          {t('projects.add')}
        </Button>
        {view === 'table' && (
          <>
            <ToolbarSeparator />
            <Button
              isDisabled={selected === undefined}
              onPress={() => {
                if (selected !== undefined) {
                  onShow(selected);
                }
              }}
            >
              <IconListDetails size={18} stroke={1.75} aria-hidden />
              {t('projects.open')}
            </Button>
            <PowerButtons
              {...projectPower(selected)}
              onPower={(action) => {
                if (selected !== undefined) {
                  power.mutate({ id: selected.id, action });
                }
              }}
            />
            <ToolbarSeparator />
            <Button
              isDisabled={selected === undefined || selected.state === 'working'}
              onPress={() => {
                if (selected !== undefined) {
                  onRemove(selected);
                }
              }}
            >
              <IconTrash size={18} stroke={1.75} aria-hidden />
              {t('power.remove')}
            </Button>
          </>
        )}
      </Toolbar>
      {power.isError && <ErrorNotice error={describeProblem(power.error)} />}
      {view === 'table' ? (
        <DataTable
          aria-label={t('projects.list')}
          columns={columns}
          items={projects}
          getKey={(project) => project.id}
          density="comfortable"
          selectionMode="single"
          selectedKeys={selected === undefined ? new Set() : new Set([selected.id])}
          onSelectionChange={(keys) => {
            const [first] = keys === 'all' ? [] : [...keys];
            onSelect(first === undefined ? null : Number(first));
          }}
          onRowAction={(key) => {
            const project = projects.find((entry) => entry.id === Number(key));
            if (project !== undefined) {
              onShow(project);
            }
          }}
          defaultSort={{ column: 'name', direction: 'ascending' }}
          {...(selected === undefined
            ? {}
            : {
                details: (
                  <Details
                    project={selected}
                    overview={overview}
                    usage={usage}
                    job={jobs.get(selected.name)}
                    host={host}
                  />
                ),
              })}
          detailsLabel={t('projects.details')}
        />
      ) : (
        <ul className={styles.cards}>
          {projects.map((project) => {
            const used = usedBy(project);
            const [first] = addressesOf(project);
            return (
              <li key={project.id}>
                <Card
                  headingLevel={2}
                  icon={<ProjectTile project={project} />}
                  title={project.name}
                  badge={<ProjectBadge project={project} containers={of(project)} />}
                  facts={
                    <span className={styles.address}>
                      {[
                        t('status.containers', { count: of(project).length }),
                        ...(used === null ? [] : [formatBytes(used.memoryBytes, locale)]),
                      ].join(' · ')}
                      {first !== undefined && <AddressLink address={first} />}
                    </span>
                  }
                  actions={
                    <>
                      <Button
                        size="sm"
                        onPress={() => {
                          onShow(project);
                        }}
                      >
                        {t('projects.open')}
                      </Button>
                      <PowerButtons
                        {...projectPower(project)}
                        onPower={(action) => {
                          power.mutate({ id: project.id, action });
                        }}
                      />
                    </>
                  }
                >
                  <ProjectNotice project={project} job={jobs.get(project.name)} />
                  <AddressLinks
                    addresses={addressesOf(project)}
                    running={containersOf(overview, project.id).some(
                      (entry) => entry.state === 'running',
                    )}
                  />
                </Card>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}

function Details({
  project,
  overview,
  usage,
  job,
  host,
}: {
  project: ProjectSummary;
  overview: ContainerOverview;
  usage: ReadonlyMap<string, ContainerUsage>;
  job: Parameters<typeof ProjectNotice>[0]['job'];
  host: string;
}) {
  const { t } = useTranslation('containers');
  const locale = useFormatLocale();
  const containers = containersOf(overview, project.id);
  const addresses = webAddresses(containers, host);
  return (
    <div className={styles.details}>
      <div className={styles.detailsHead}>
        <span className={styles.nameCell}>
          <ProjectTile project={project} />
          <span className={styles.detailsName}>{project.name}</span>
        </span>
        <span>
          <ProjectBadge project={project} containers={containers} />
        </span>
      </div>
      <ProjectNotice project={project} job={job} />
      {addresses.length > 0 && (
        <ul className={styles.plainList}>
          {addresses.map((address) => (
            <li key={address.port}>
              <AddressLink address={address} />
            </li>
          ))}
        </ul>
      )}
      <h3 className={styles.detailsTitle}>{t('projects.containers')}</h3>
      {containers.length === 0 ? (
        <p className={styles.muted}>{t('projects.noContainers')}</p>
      ) : (
        <ul className={styles.rows}>
          {containers.map((container) => {
            const bytes = usage.get(container.id)?.memoryBytes;
            return (
              <li key={container.id} className={styles.useRow}>
                <span className={styles.name}>{container.service ?? container.name}</span>
                <ContainerBadge container={container} />
                <span className={styles.muted}>
                  {bytes === undefined ? '' : formatBytes(bytes, locale)}
                </span>
              </li>
            );
          })}
        </ul>
      )}
      <h3 className={styles.detailsTitle}>{t('projects.access')}</h3>
      <ul className={styles.plainList}>
        <li>
          {project.rights.length === 0
            ? t('projects.isolated')
            : t('projects.rights', { count: project.rights.length })}
        </li>
        {project.boxAccess && <li>{t('projects.boxAccess')}</li>}
      </ul>
    </div>
  );
}
