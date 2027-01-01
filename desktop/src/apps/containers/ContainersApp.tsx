import type { PithyxApp } from '@pithyx/sdk';
import {
  AppFrame,
  FormRow,
  FormSection,
  NavList,
  StatusBadge,
  Switch,
  type AppFrameView,
  type NavGroup,
} from '@pithyx/ui';
import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { IconBox, IconSettings, IconStack2 } from '../../ui/icons';
import type { SdkAppProps } from '../sdk/CoreSdkApp';
import {
  containersCall,
  type ContainerOverview,
  type ContainerSettings,
  type ContainerWindow,
  type ProjectDetails,
} from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import { ContainersTable } from './ContainersTable';
import { containersOf, useOverview, useUsage } from './data';
import { IconDialog, RemoveDialog } from './Dialogs';
import { OutputLimit, ProjectBadge, ProjectTile } from './parts';
import { ProjectDialog } from './ProjectDialog';
import { fillsWindow, ProjectPage, type ProjectTab } from './ProjectPage';
import { ProjectsPage, type ProjectsView } from './ProjectsPage';
import { SingleView, singleView } from './SingleView';
import styles from './Containers.module.css';

const PAGES = ['projects', 'containers', 'settings'] as const;
type Page = (typeof PAGES)[number];

type Opened =
  | { kind: 'add' }
  | { kind: 'edit'; details: ProjectDetails }
  | { kind: 'remove'; id: number }
  | { kind: 'icon'; id: number }
  | null;

const savedView = (session: unknown): ProjectsView =>
  (session as { view?: unknown } | null)?.view === 'cards' ? 'cards' : 'table';

/**
 * The Containers app (#523, D447): the administrators' Compose projects and every container on the box, live from the
 * topics `containers` and `containers/usage`.
 */
export function ContainersApp({ app }: SdkAppProps) {
  const single = singleView(app.context.launch.args);
  return single === null ? <Overview app={app} /> : <SingleView app={app} {...single} />;
}

function Overview({ app }: SdkAppProps) {
  const { t } = useTranslation('containers');
  const overview = useOverview();
  const usage = useUsage();
  const [page, setPage] = useState<Page>('projects');
  const [frame, setFrame] = useState<AppFrameView>('page');
  const [view, setView] = useState<ProjectsView>(() => savedView(app.context.session));
  const [selectedId, setSelectedId] = useState<number | null>(null);
  const [shownId, setShownId] = useState<number | null>(null);
  const [tab, setTab] = useState<ProjectTab>('containers');
  const [opened, setOpened] = useState<Opened>(null);
  const show = (id: number) => {
    setTab('containers');
    setShownId(id);
  };
  const openWindow = (window: ContainerWindow) => {
    void containersCall(app, 'internal.admin.containers.window', window);
  };
  const close = () => {
    setOpened(null);
  };
  const projectOf = (id: number | null) => overview?.projects.find((entry) => entry.id === id);
  // A removed project closes its page.
  const shown = page === 'projects' ? projectOf(shownId) : undefined;
  const containers = (overview?.containers ?? []).filter(
    (container) => container.appId === null || overview?.settings.showSystem === true,
  );
  const groups: NavGroup[] = [
    {
      id: 'mine',
      label: t('nav.mine'),
      items: [
        {
          id: 'projects',
          label: t('nav.projects'),
          icon: <IconStack2 size={18} stroke={1.75} aria-hidden />,
          ...(overview === undefined ? {} : { count: overview.projects.length }),
        },
        {
          id: 'containers',
          label: t('nav.containers'),
          icon: <IconBox size={18} stroke={1.75} aria-hidden />,
          ...(overview === undefined ? {} : { count: containers.length }),
        },
      ],
    },
    {
      id: 'app',
      label: t('nav.app'),
      items: [
        {
          id: 'settings',
          label: t('nav.settings'),
          icon: <IconSettings size={18} stroke={1.75} aria-hidden />,
        },
      ],
    },
  ];
  const removing = opened?.kind === 'remove' ? projectOf(opened.id) : undefined;
  const picturing = opened?.kind === 'icon' ? projectOf(opened.id) : undefined;

  return (
    <>
      <AppFrame
        view={frame}
        onViewChange={setFrame}
        scroll={shown !== undefined && fillsWindow(tab) ? 'content' : 'page'}
        pageKey={shown === undefined ? page : `project-${String(shown.id)}`}
        navigation={
          <NavList
            aria-label={t('nav.label')}
            searchable={false}
            groups={groups}
            selectedId={page}
            onSelect={(id) => {
              setPage(PAGES.find((entry) => entry === id) ?? 'projects');
              setShownId(null);
              setFrame('page');
            }}
          />
        }
        title={
          shown !== undefined && overview !== undefined ? (
            <span className={styles.title}>
              <ProjectTile project={shown} size={36} />
              {shown.name}
              <ProjectBadge project={shown} containers={containersOf(overview, shown.id)} />
            </span>
          ) : (
            t(`${page}.title`)
          )
        }
        statusBar={
          overview === undefined
            ? undefined
            : overview.engineRunning && overview.pool !== null
              ? t('status.engineOn', { pool: overview.pool })
              : t('status.engineOff')
        }
      >
        {overview === undefined ? (
          <p className={styles.muted} role="status">
            {t('projects.loading')}
          </p>
        ) : shown !== undefined ? (
          <ProjectPage
            key={shown.id}
            app={app}
            project={shown}
            overview={overview}
            usage={usage}
            tab={tab}
            onTab={setTab}
            onWindow={openWindow}
            onBack={() => {
              setShownId(null);
            }}
            onEdit={(details) => {
              setOpened({ kind: 'edit', details });
            }}
            onIcon={() => {
              setOpened({ kind: 'icon', id: shown.id });
            }}
            onRemove={() => {
              setOpened({ kind: 'remove', id: shown.id });
            }}
          />
        ) : page === 'projects' ? (
          <ProjectsPage
            app={app}
            overview={overview}
            usage={usage}
            view={view}
            onView={(next) => {
              setView(next);
              void app.session.save({ view: next });
            }}
            selectedId={selectedId}
            onSelect={setSelectedId}
            onAdd={() => {
              setOpened({ kind: 'add' });
            }}
            onShow={(project) => {
              show(project.id);
            }}
            onRemove={(project) => {
              setOpened({ kind: 'remove', id: project.id });
            }}
          />
        ) : page === 'containers' ? (
          <ContainersTable
            app={app}
            containers={containers}
            projects={overview.projects}
            usage={usage}
            onShowProject={(id) => {
              setPage('projects');
              show(id);
            }}
            onView={openWindow}
          />
        ) : (
          <SettingsPage app={app} overview={overview} />
        )}
      </AppFrame>
      {overview !== undefined && (opened?.kind === 'add' || opened?.kind === 'edit') && (
        <ProjectDialog
          app={app}
          overview={overview}
          {...(opened.kind === 'edit' ? { details: opened.details } : {})}
          onClose={close}
          onSaved={close}
        />
      )}
      {removing !== undefined && (
        <RemoveDialog app={app} project={removing} onClose={close} onRemoved={close} />
      )}
      {picturing !== undefined && <IconDialog app={app} project={picturing} onClose={close} />}
    </>
  );
}

function SettingsPage({ app, overview }: { app: PithyxApp; overview: ContainerOverview }) {
  const { t } = useTranslation('containers');
  const change = useMutation({
    mutationFn: (next: Partial<ContainerSettings>) =>
      containersCall(app, 'internal.admin.containers.settings', { ...overview.settings, ...next }),
  });
  const shown = { ...overview.settings, ...(change.isPending ? change.variables : {}) };
  return (
    <div className={styles.page}>
      <FormSection title={t('settings.view')}>
        <FormRow label={t('settings.showSystem')} hint={t('settings.showSystemHint')}>
          <Switch
            isSelected={shown.showSystem}
            isDisabled={change.isPending}
            onChange={(showSystem) => {
              change.mutate({ showSystem });
            }}
          >
            <span className="visually-hidden">{t('settings.showSystem')}</span>
          </Switch>
        </FormRow>
      </FormSection>
      <FormSection title={t('output.title')}>
        <FormRow label={t('output.limitLabel')} hint={t('settings.limitHint')}>
          <OutputLimit
            value={shown.outputMb}
            isDisabled={change.isPending}
            onChange={(outputMb) => {
              if (outputMb !== null) {
                change.mutate({ outputMb });
              }
            }}
          />
        </FormRow>
      </FormSection>
      {change.isError && <ErrorNotice error={describeProblem(change.error)} />}
      <FormSection title={t('settings.docker')}>
        <FormRow label={t('settings.engine')} hint={t('settings.engineHint')}>
          <span>
            <StatusBadge tone={overview.engineRunning ? 'success' : 'neutral'}>
              {t(overview.engineRunning ? 'settings.engineOn' : 'settings.engineOff')}
            </StatusBadge>
          </span>
        </FormRow>
        <FormRow label={t('settings.pool')} hint={t('settings.poolHint')}>
          {overview.pool ?? t('settings.noPool')}
        </FormRow>
      </FormSection>
    </div>
  );
}
