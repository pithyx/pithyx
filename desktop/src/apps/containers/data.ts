import type { components } from '@pithyx/api-client';
import type { PithyxApp } from '@pithyx/sdk';
import { useMutation } from '@tanstack/react-query';
import { useMemo } from 'react';
import { useFormatLocale } from '../../i18n';
import { useRealtime } from '../../realtime/connection';
import { useTopic } from '../../realtime/useTopic';
import {
  containersCall,
  type ContainerInfo,
  type ContainerOverview,
  type ContainerUsage,
  type PowerAction,
} from '../sdk/containers';

export type Job = components['schemas']['Job'];

/** The query key of a project's files; a change of the project reads them again. */
export const detailsKey = (id: number, updatedAt: string) =>
  ['containers', 'details', id, updatedAt] as const;

/** Everything the app shows, live; undefined until the first snapshot. */
export function useOverview(): ContainerOverview | undefined {
  return useTopic('containers');
}

/** What the running containers use, by container; the box measures only while somebody looks. */
export function useUsage(): ReadonlyMap<string, ContainerUsage> {
  const sample = useTopic('containers/usage');
  return useMemo(
    () => new Map((sample?.containers ?? []).map((usage) => [usage.id, usage])),
    [sample],
  );
}

/** The queued and running jobs of the projects, by the project's name; the shell follows the topic. */
export function useProjectJobs(): ReadonlyMap<string, Job> {
  const jobs = useRealtime((state) => state.data.jobs?.jobs);
  return useMemo(
    () =>
      new Map(
        (jobs ?? []).flatMap((job) => {
          const name = (job.parameters as { name?: unknown } | null)?.name;
          return job.kind.startsWith('containers.project.') && typeof name === 'string'
            ? [[name, job] as const]
            : [];
        }),
      ),
    [jobs],
  );
}

/** Starting, stopping and restarting a whole project. */
export function usePower(app: PithyxApp) {
  return useMutation({
    mutationFn: (params: { id: number; action: PowerAction }) =>
      containersCall(app, 'internal.admin.containers.power', params),
  });
}

/** Starting, stopping and restarting one container. */
export function useControl(app: PithyxApp) {
  return useMutation({
    mutationFn: (params: { containerId: string; action: PowerAction }) =>
      containersCall(app, 'internal.admin.containers.control', params),
  });
}

/** A share of the box's CPU with one decimal, such as 3.1 %. */
export function useCpuFormat(): (percent: number) => string {
  const locale = useFormatLocale();
  return useMemo(() => {
    const format = new Intl.NumberFormat(locale, {
      style: 'percent',
      minimumFractionDigits: 1,
      maximumFractionDigits: 1,
    });
    return (percent) => format.format(percent / 100);
  }, [locale]);
}

/** A date with its time, such as 1 Jan 2027, 15:20. */
export function useDateTime(): (value: string) => string {
  const locale = useFormatLocale();
  return useMemo(() => {
    const format = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' });
    return (value) => format.format(new Date(value));
  }, [locale]);
}

/** The containers of a project in the order of their names. */
export function containersOf(overview: ContainerOverview, projectId: number): ContainerInfo[] {
  return overview.containers.filter((container) => container.projectId === projectId);
}
