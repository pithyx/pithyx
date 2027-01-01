import type { PithyxApp } from '@pithyx/sdk';
import {
  Button,
  FormRow,
  FormSection,
  Switch,
  Tab,
  TabList,
  TabPanel,
  Tabs,
  Toolbar,
  ToolbarSeparator,
} from '@pithyx/ui';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { IconChevronRight, IconPencil, IconTrash } from '../../ui/icons';
import {
  containersCall,
  type ContainerOverview,
  type ContainerUsage,
  type ContainerWindow,
  type ProjectDetails,
  type ProjectSummary,
} from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import { ContainersTable } from './ContainersTable';
import { containersOf, detailsKey, useDateTime, usePower, useProjectJobs } from './data';
import { webAddresses } from './model';
import { OutputView } from './OutputView';
import {
  AddressLink,
  OutputLimit,
  PowerButtons,
  ProjectNotice,
  ProjectTile,
  projectPower,
} from './parts';
import { RightList } from './Rights';
import { TerminalView } from './TerminalView';
import styles from './Containers.module.css';

export const PROJECT_TABS = ['containers', 'logs', 'terminal', 'files', 'settings'] as const;
export type ProjectTab = (typeof PROJECT_TABS)[number];

/** Whether a tab fills the window and scrolls by itself. */
export const fillsWindow = (tab: ProjectTab) => tab === 'logs' || tab === 'terminal';

/** A project's own page: its containers with their output and a terminal, its Compose file and its settings. */
export function ProjectPage({
  app,
  project,
  overview,
  usage,
  tab,
  onTab,
  onWindow,
  onBack,
  onEdit,
  onIcon,
  onRemove,
}: {
  app: PithyxApp;
  project: ProjectSummary;
  overview: ContainerOverview;
  usage: ReadonlyMap<string, ContainerUsage>;
  tab: ProjectTab;
  onTab: (tab: ProjectTab) => void;
  onWindow: (window: ContainerWindow) => void;
  onBack: () => void;
  onEdit: (details: ProjectDetails) => void;
  onIcon: () => void;
  onRemove: () => void;
}) {
  const { t } = useTranslation('containers');
  const power = usePower(app);
  const job = useProjectJobs().get(project.name);
  const [host] = useState(() => window.location.hostname);
  const [outputOf, setOutputOf] = useState<string | null>(null);
  const [terminalIn, setTerminalIn] = useState<string | null>(null);
  // Once opened, the terminal goes on behind the other tabs, so a look at the output does not end the shell.
  const [terminalOpened, setTerminalOpened] = useState(tab === 'terminal');
  const show = (next: ProjectTab) => {
    if (next === 'terminal') {
      setTerminalOpened(true);
    }
    onTab(next);
  };
  const containers = containersOf(overview, project.id);
  const addresses = webAddresses(containers, host);
  const details = useQuery({
    queryKey: detailsKey(project.id, project.updatedAt),
    queryFn: () => containersCall(app, 'internal.admin.containers.details', { id: project.id }),
    // The files can also change in the folder itself, so every visit reads them again.
    staleTime: 0,
  });
  const busy = project.state === 'working';
  const edit = (size: 'sm' | 'md') => (
    <Button
      size={size}
      isDisabled={busy || details.data === undefined}
      onPress={() => {
        if (details.data !== undefined) {
          onEdit(details.data);
        }
      }}
    >
      <IconPencil size={18} stroke={1.75} aria-hidden />
      {t('power.edit')}
    </Button>
  );
  return (
    <div className={fillsWindow(tab) ? `${styles.page} ${styles.fill}` : styles.page}>
      <nav className={styles.breadcrumb} aria-label={t('project.breadcrumb')}>
        <button type="button" className={styles.breadcrumbLink} onClick={onBack}>
          {t('projects.title')}
        </button>
        <IconChevronRight size={14} stroke={1.75} aria-hidden />
        <span aria-current="page">{project.name}</span>
      </nav>
      {addresses.length > 0 && (
        <div className={styles.addresses}>
          {addresses.map((address) => (
            <AddressLink key={address.port} address={address} />
          ))}
        </div>
      )}
      <div className={styles.projectActions}>
        <Toolbar aria-label={t('project.toolbar')}>
          <PowerButtons
            {...projectPower(project)}
            onPower={(action) => {
              power.mutate({ id: project.id, action });
            }}
          />
          <ToolbarSeparator />
          {edit('md')}
          <Button isDisabled={busy} onPress={onRemove}>
            <IconTrash size={18} stroke={1.75} aria-hidden />
            {t('power.remove')}
          </Button>
        </Toolbar>
      </div>
      <ProjectNotice project={project} job={job} />
      {power.isError && <ErrorNotice error={describeProblem(power.error)} />}
      <Tabs
        className={styles.tabs}
        selectedKey={tab}
        onSelectionChange={(key) => {
          show(PROJECT_TABS.find((entry) => entry === key) ?? 'containers');
        }}
      >
        <TabList aria-label={t('project.tabs')}>
          {PROJECT_TABS.map((entry) => (
            <Tab key={entry} id={entry}>
              {t(`project.tab.${entry}`)}
            </Tab>
          ))}
        </TabList>
        <TabPanel id="containers">
          <ContainersTable
            app={app}
            containers={containers}
            projects={[project]}
            usage={usage}
            onView={({ view, container }) => {
              if (view === 'logs') {
                setOutputOf(container);
              } else {
                setTerminalIn(container);
              }
              show(view);
            }}
          />
        </TabPanel>
        <TabPanel id="logs" className={styles.panel}>
          <OutputView
            app={app}
            containers={containers}
            name={outputOf}
            onName={setOutputOf}
            limitMb={project.outputMb ?? overview.settings.outputMb}
            inLogCenter={project.outputToLogs}
            onWindow={(container) => {
              onWindow({ view: 'logs', container });
            }}
          />
        </TabPanel>
        <TabPanel id="terminal" className={styles.panel} shouldForceMount={terminalOpened}>
          <TerminalView
            app={app}
            containers={containers}
            name={terminalIn}
            onName={setTerminalIn}
            onWindow={(container) => {
              onWindow({ view: 'terminal', container });
            }}
          />
        </TabPanel>
        <TabPanel id="files">
          <Loaded details={details}>{(data) => <Files details={data} />}</Loaded>
        </TabPanel>
        <TabPanel id="settings">
          <Loaded details={details}>
            {(data) => (
              <Settings
                app={app}
                project={project}
                details={data}
                boxLimit={overview.settings.outputMb}
                onIcon={onIcon}
              />
            )}
          </Loaded>
        </TabPanel>
      </Tabs>
    </div>
  );
}

function Loaded({
  details,
  children,
}: {
  details: { data: ProjectDetails | undefined; isError: boolean; error: unknown };
  children: (details: ProjectDetails) => React.ReactNode;
}) {
  const { t } = useTranslation('containers');
  return details.data !== undefined ? (
    children(details.data)
  ) : details.isError ? (
    <ErrorNotice error={describeProblem(details.error)} />
  ) : (
    <p className={styles.muted} role="status">
      {t('project.loading')}
    </p>
  );
}

function Files({ details }: { details: ProjectDetails }) {
  const { t } = useTranslation('containers');
  return (
    <div className={styles.page}>
      <dl className={styles.facts}>
        <dt>{t('project.folder')}</dt>
        <dd>
          <span className={styles.mono}>{details.folder}</span>
          <p className={styles.muted}>{t('project.folderHint')}</p>
        </dd>
      </dl>
      <h2 className={styles.subTitle} id="containers-compose">
        {t('project.compose')}
      </h2>
      <pre className={styles.code} tabIndex={0} role="region" aria-labelledby="containers-compose">
        {details.compose}
      </pre>
      <h2 className={styles.subTitle} id="containers-env">
        {t('project.environment')}
      </h2>
      {details.environment === '' ? (
        <p className={styles.muted}>{t('project.noEnvironment')}</p>
      ) : (
        <pre className={styles.code} tabIndex={0} role="region" aria-labelledby="containers-env">
          {details.environment}
        </pre>
      )}
    </div>
  );
}

function Settings({
  app,
  project,
  details,
  boxLimit,
  onIcon,
}: {
  app: PithyxApp;
  project: ProjectSummary;
  details: ProjectDetails;
  /** What the app's settings say, for a project that says nothing. */
  boxLimit: number;
  onIcon: () => void;
}) {
  const { t } = useTranslation('containers');
  const dateTime = useDateTime();
  const change = useMutation({
    mutationFn: (next: Partial<Pick<ProjectSummary, 'boxAccess' | 'outputMb' | 'outputToLogs'>>) =>
      containersCall(app, 'internal.admin.containers.update', {
        id: project.id,
        compose: details.compose,
        environment: details.environment,
        groups: details.groups,
        boxAccess: project.boxAccess,
        outputMb: project.outputMb,
        outputToLogs: project.outputToLogs,
        ...next,
      }),
  });
  const shown = { ...project, ...(change.isPending ? change.variables : {}) };
  const busy = change.isPending || project.state === 'working';
  return (
    <div className={styles.page}>
      <FormSection title={t('project.general')}>
        <FormRow label={t('project.icon')} hint={t('project.iconHint')}>
          <span className={styles.nameCell}>
            <ProjectTile project={project} />
            <Button size="sm" onPress={onIcon}>
              {t('project.changeIcon')}
            </Button>
          </span>
        </FormRow>
        <FormRow label={t('project.created')}>{dateTime(project.createdAt)}</FormRow>
        <FormRow label={t('project.changed')}>{dateTime(project.updatedAt)}</FormRow>
      </FormSection>
      <FormSection title={t('project.access')}>
        <FormRow label={t('project.boxAccess')} hint={t('project.boxAccessHint')}>
          <Switch
            isSelected={shown.boxAccess}
            isDisabled={busy}
            onChange={(boxAccess) => {
              change.mutate({ boxAccess });
            }}
          >
            <span className="visually-hidden">{t('project.boxAccess')}</span>
          </Switch>
        </FormRow>
        <FormRow label={t('project.shares')}>
          {details.shares.length === 0
            ? t('project.noShares')
            : details.shares.map((share) => share.name).join(', ')}
        </FormRow>
      </FormSection>
      <FormSection title={t('output.title')}>
        <FormRow label={t('output.limitLabel')} hint={t('output.limitHint')}>
          <OutputLimit
            value={shown.outputMb}
            boxLimit={boxLimit}
            isDisabled={busy}
            onChange={(outputMb) => {
              change.mutate({ outputMb });
            }}
          />
        </FormRow>
        <FormRow label={t('output.toLogs')} hint={t('output.toLogsHint')}>
          <Switch
            isSelected={shown.outputToLogs}
            isDisabled={busy}
            onChange={(outputToLogs) => {
              change.mutate({ outputToLogs });
            }}
          >
            <span className="visually-hidden">{t('output.toLogs')}</span>
          </Switch>
        </FormRow>
      </FormSection>
      {change.isError && <ErrorNotice error={describeProblem(change.error)} />}
      <section className={styles.group} aria-labelledby="containers-held">
        <h2 id="containers-held" className={styles.subTitle}>
          {t('project.rights')}
        </h2>
        {project.rights.length === 0 ? (
          <p className={styles.muted}>{t('project.noRights')}</p>
        ) : (
          <>
            <RightList rights={project.rights} />
            <p className={styles.muted}>{t('project.rightsHint')}</p>
          </>
        )}
      </section>
    </div>
  );
}
