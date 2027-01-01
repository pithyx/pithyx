import type { PithyxApp } from '@pithyx/sdk';
import { AppFrame } from '@pithyx/ui';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import type { ContainerWindow } from '../sdk/containers';
import { useOverview } from './data';
import { OutputView } from './OutputView';
import { TerminalView } from './TerminalView';
import styles from './Containers.module.css';

/** What a window of its own shows, from its launch arguments; null for the app itself. */
export function singleView(args: unknown): ContainerWindow | null {
  const { view, container } = (args ?? {}) as { view?: unknown; container?: unknown };
  return (view === 'logs' || view === 'terminal') && typeof container === 'string'
    ? { view, container }
    : null;
}

/** One container's output or terminal in a window of its own, next to the app and its other windows. */
export function SingleView({ app, view, container }: ContainerWindow & { app: PithyxApp }) {
  const { t } = useTranslation('containers');
  const overview = useOverview();
  const title = t(`${view === 'logs' ? 'output' : 'terminal'}.windowTitle`, { name: container });
  // The window's title belongs to the desktop: syncing with it.
  useEffect(() => {
    void app.window.setTitle(title);
  }, [app, title]);
  const found = overview?.containers.filter((entry) => entry.name === container) ?? [];
  const project = overview?.projects.find((entry) => entry.id === found[0]?.projectId);
  return (
    <AppFrame scroll="content">
      <div className={`${styles.page} ${styles.fill}`}>
        {overview === undefined ? (
          <p className={styles.muted} role="status">
            {t('projects.loading')}
          </p>
        ) : view === 'terminal' ? (
          <TerminalView app={app} containers={found} name={container} />
        ) : (
          <OutputView
            app={app}
            containers={found}
            name={container}
            limitMb={
              project === undefined ? null : (project.outputMb ?? overview.settings.outputMb)
            }
            inLogCenter={project?.outputToLogs === true}
          />
        )}
      </div>
    </AppFrame>
  );
}
