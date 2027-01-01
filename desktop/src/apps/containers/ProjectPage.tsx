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
  type ProjectDetails,
  type ProjectSummary,
} from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import { ContainersTable } from './ContainersTable';
import { containersOf, detailsKey, useDateTime, usePower, useProjectJobs } from './data';
import { webAddresses } from './model';
import { AddressLink, PowerButtons, ProjectNotice, ProjectTile, projectPower } from './parts';
import { RightList } from './Rights';
import styles from './Containers.module.css';

/** A project's own page: its containers, its Compose file and its settings. */
export function ProjectPage({
  app,
  project,
  overview,
  usage,
  onBack,
  onEdit,
  onIcon,
  onRemove,
}: {
  app: PithyxApp;
  project: ProjectSummary;
  overview: ContainerOverview;
  usage: ReadonlyMap<string, ContainerUsage>;
  onBack: () => void;
  onEdit: (details: ProjectDetails) => void;
  onIcon: () => void;
  onRemove: () => void;
}) {
  const { t } = useTranslation('containers');
  const power = usePower(app);
  const job = useProjectJobs().get(project.name);
  const [host] = useState(() => window.location.hostname);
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
    <div className={styles.page}>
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
      <ProjectNotice project={project} job={job} />
      {power.isError && <ErrorNotice error={describeProblem(power.error)} />}
      <Tabs defaultSelectedKey="containers">
        <TabList aria-label={t('project.tabs')}>
          <Tab id="containers">{t('project.tab.containers')}</Tab>
          <Tab id="files">{t('project.tab.files')}</Tab>
          <Tab id="settings">{t('project.tab.settings')}</Tab>
        </TabList>
        <TabPanel id="containers">
          <ContainersTable app={app} containers={containers} projects={[project]} usage={usage} />
        </TabPanel>
        <TabPanel id="files">
          <Loaded details={details}>{(data) => <Files details={data} />}</Loaded>
        </TabPanel>
        <TabPanel id="settings">
          <Loaded details={details}>
            {(data) => <Settings app={app} project={project} details={data} onIcon={onIcon} />}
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
  onIcon,
}: {
  app: PithyxApp;
  project: ProjectSummary;
  details: ProjectDetails;
  onIcon: () => void;
}) {
  const { t } = useTranslation('containers');
  const dateTime = useDateTime();
  const access = useMutation({
    mutationFn: (boxAccess: boolean) =>
      containersCall(app, 'internal.admin.containers.update', {
        id: project.id,
        compose: details.compose,
        environment: details.environment,
        groups: details.groups,
        boxAccess,
      }),
  });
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
            isSelected={access.isPending ? access.variables : project.boxAccess}
            isDisabled={access.isPending || project.state === 'working'}
            onChange={(boxAccess) => {
              access.mutate(boxAccess);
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
      {access.isError && <ErrorNotice error={describeProblem(access.error)} />}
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
