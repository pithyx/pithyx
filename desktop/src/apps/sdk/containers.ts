import { unwrap, type components } from '@pithyx/api-client';
import type { EventName, MethodName, PithyxApp } from '@pithyx/sdk';
import type { HostExtensions } from '@pithyx/sdk/host';
import { api } from '../../api/client';
import { realtime } from '../../realtime/connection';
import { openApp } from '../../wm/store';
import { coreAppIds } from '../ids';
import { daemon } from './daemonError';

export type ContainerOverview = components['schemas']['ContainerOverview'];
export type ContainerInfo = components['schemas']['ContainerInfo'];
export type ContainerUsage = components['schemas']['ContainerUsageSample']['containers'][number];
export type ProjectSummary = components['schemas']['ProjectSummary'];
export type ProjectDetails = components['schemas']['ProjectDetails'];
export type ProjectCheck = components['schemas']['ProjectCheck'];
export type ProjectRight = components['schemas']['ProjectRight'];
export type CreateProjectRequest = components['schemas']['CreateProjectRequest'];
export type UpdateProjectRequest = components['schemas']['UpdateProjectRequest'];
export type ContainerSettings = components['schemas']['ContainerSettings'];
export type ContainerLine = components['schemas']['ContainerLine'];
export type ContainerOutputPage = components['schemas']['ContainerOutputPage'];
export type OpenTerminalRequest = components['schemas']['OpenTerminalRequest'];
type ContainerOutputAdded = components['schemas']['ContainerOutputAdded'];
type TerminalTicket = components['schemas']['TerminalTicket'];
type PoolList = components['schemas']['PoolList'];
type Job = components['schemas']['Job'];

export type PowerAction = 'start' | 'stop' | 'restart';

/** What an icon is set to: a symbol of the desktop (null for the default), a picture, or the web interface's own. */
export type IconChoice = { symbol: string | null } | { file: Blob } | { fetch: true };

/** What a container wrote, while the app follows it. */
const OUTPUT_ADDED = 'internal.admin.containers.outputAdded';

/** New lines of a followed container. An event without lines says that the box starts to follow it (again). */
export type OutputEvent = ContainerOutputAdded & { containerId: string };

/** Which lines of a container's output to read; the newest ones without `before`. */
export interface OutputQuery {
  containerId: string;
  before?: string;
  level?: ContainerLine['level'][];
  search?: string;
  limit?: number;
}

/** What a window of its own shows of one container. */
export interface ContainerWindow {
  view: 'logs' | 'terminal';
  /** Its name, which stays when the container is made again. */
  container: string;
}

/** The Containers app's calls, outside the public SDK; the daemon checks the administrator right on every request behind them. */
interface ContainerMethods {
  'internal.admin.containers.settings': { params: ContainerSettings; result: null };
  /** Reads a Compose file without saving anything: its services, rights, shared folders and missing variables. */
  'internal.admin.containers.check': {
    params: { name: string; compose: string; environment: string };
    result: ProjectCheck;
  };
  'internal.admin.containers.create': { params: CreateProjectRequest; result: Job };
  'internal.admin.containers.details': { params: { id: number }; result: ProjectDetails };
  'internal.admin.containers.update': {
    params: UpdateProjectRequest & { id: number };
    result: Job;
  };
  'internal.admin.containers.power': {
    params: { id: number; action: PowerAction };
    result: Job;
  };
  'internal.admin.containers.remove': {
    params: { id: number; data: 'keep' | 'delete' };
    result: Job;
  };
  'internal.admin.containers.icon': { params: { id: number; icon: IconChoice }; result: null };
  /** Starts, stops or restarts one container. */
  'internal.admin.containers.control': {
    params: { containerId: string; action: PowerAction };
    result: Job;
  };
  'internal.admin.containers.output': { params: OutputQuery; result: ContainerOutputPage };
  /** Saves everything a container wrote as a text file. */
  'internal.admin.containers.output.download': { params: { containerId: string }; result: null };
  'internal.admin.containers.output.clear': { params: { containerId: string }; result: null };
  /** Follows exactly these containers; their new lines arrive through {@link onOutput}. */
  'internal.admin.containers.output.follow': { params: { containerIds: string[] }; result: null };
  /** Asks for a terminal in a container; the ticket opens its WebSocket once, within 30 seconds. */
  'internal.admin.containers.terminal': {
    params: OpenTerminalRequest & { containerId: string };
    result: TerminalTicket;
  };
  /** Opens one container's output or terminal in a window of its own; false when the desktop is full. */
  'internal.admin.containers.window': { params: ContainerWindow; result: boolean };
  'internal.admin.containers.pools': { params: Record<string, never>; result: PoolList };
  /** Until when this session holds a step-up, or null. */
  'internal.admin.auth.stepUp': { params: Record<string, never>; result: string | null };
}

type ContainerMethod = keyof ContainerMethods;
type Params<M extends ContainerMethod> = ContainerMethods[M]['params'];

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);
const hasId = (value: unknown): value is { id: number } & Record<string, unknown> =>
  isRecord(value) && typeof value.id === 'number';
const isAction = (value: unknown): value is PowerAction =>
  value === 'start' || value === 'stop' || value === 'restart';
const hasContainer = (value: unknown): value is { containerId: string } & Record<string, unknown> =>
  isRecord(value) && typeof value.containerId === 'string';
const isIcon = (value: unknown): value is IconChoice =>
  isRecord(value) &&
  (value.symbol === null ||
    typeof value.symbol === 'string' ||
    value.file instanceof Blob ||
    value.fetch === true);

async function setIcon(id: number, icon: IconChoice): Promise<null> {
  const path = { params: { path: { id } } };
  if ('symbol' in icon) {
    unwrap(
      await api.PUT('/api/containers/projects/{id}/icon/symbol', {
        ...path,
        body: { symbol: icon.symbol },
      }),
    );
  } else if ('file' in icon) {
    unwrap(
      await api.PUT('/api/containers/projects/{id}/icon', {
        ...path,
        // The picture is the raw body, which OpenAPI does not describe.
        body: icon.file as never,
        bodySerializer: (body: unknown) => body as Blob,
        headers: { 'Content-Type': 'application/octet-stream' },
      }),
    );
  } else {
    unwrap(await api.POST('/api/containers/projects/{id}/icon/fetch', path));
  }
  return null;
}

/** Starts a download the browser streams to disk; a plain link keeps the session cookie. */
function download(href: string) {
  const link = document.createElement('a');
  link.href = href;
  link.download = '';
  link.rel = 'noopener';
  document.body.append(link);
  link.click();
  link.remove();
}

/**
 * The host side of the Containers app; its live state comes from the topics `containers` and `containers/usage`, and
 * the output of the containers it follows from `containers/output/<id>`.
 */
export function containersHost(emit: (event: string, data?: unknown) => void): {
  extensions: HostExtensions;
  close: () => void;
} {
  const followed = new Map<string, () => void>();
  const follow = (containerIds: readonly string[]) => {
    for (const [id, stop] of followed) {
      if (!containerIds.includes(id)) {
        stop();
        followed.delete(id);
      }
    }
    for (const containerId of containerIds) {
      if (!followed.has(containerId)) {
        followed.set(
          containerId,
          realtime.listen(`containers/output/${containerId}`, (data) => {
            emit(OUTPUT_ADDED, { ...(data as ContainerOutputAdded), containerId });
          }),
        );
      }
    }
  };
  const extensions: Record<ContainerMethod, HostExtensions[string]> = {
    'internal.admin.containers.settings': {
      validate: (value) =>
        isRecord(value) &&
        typeof value.showSystem === 'boolean' &&
        Number.isSafeInteger(value.outputMb),
      handle: (params) =>
        daemon(async () => {
          unwrap(await api.PUT('/api/containers/settings', { body: params as ContainerSettings }));
          return null;
        }),
    },
    'internal.admin.containers.check': {
      validate: (value) =>
        isRecord(value) &&
        ['name', 'compose', 'environment'].every((key) => typeof value[key] === 'string'),
      handle: (params) =>
        daemon(async () =>
          unwrap(
            await api.POST('/api/containers/projects/check', {
              body: params as Params<'internal.admin.containers.check'>,
            }),
          ),
        ),
    },
    'internal.admin.containers.create': {
      validate: (value) =>
        isRecord(value) && typeof value.name === 'string' && typeof value.compose === 'string',
      handle: (params) =>
        daemon(async () =>
          unwrap(
            await api.POST('/api/containers/projects', { body: params as CreateProjectRequest }),
          ),
        ),
    },
    'internal.admin.containers.details': {
      validate: hasId,
      handle: (params) =>
        daemon(async () =>
          unwrap(
            await api.GET('/api/containers/projects/{id}', {
              params: { path: { id: (params as { id: number }).id } },
            }),
          ),
        ),
    },
    'internal.admin.containers.update': {
      validate: (value) => hasId(value) && typeof value.compose === 'string',
      handle: (params) =>
        daemon(async () => {
          const { id, ...body } = params as Params<'internal.admin.containers.update'>;
          return unwrap(
            await api.PUT('/api/containers/projects/{id}', { params: { path: { id } }, body }),
          );
        }),
    },
    'internal.admin.containers.power': {
      validate: (value) => hasId(value) && isAction(value.action),
      handle: (params) =>
        daemon(async () => {
          const { id, action } = params as Params<'internal.admin.containers.power'>;
          const path = { params: { path: { id } } };
          return unwrap(
            action === 'start'
              ? await api.POST('/api/containers/projects/{id}/start', path)
              : action === 'stop'
                ? await api.POST('/api/containers/projects/{id}/stop', path)
                : await api.POST('/api/containers/projects/{id}/restart', path),
          );
        }),
    },
    'internal.admin.containers.remove': {
      validate: (value) => hasId(value) && (value.data === 'keep' || value.data === 'delete'),
      handle: (params) =>
        daemon(async () => {
          const { id, data } = params as Params<'internal.admin.containers.remove'>;
          return unwrap(
            await api.DELETE('/api/containers/projects/{id}', {
              params: { path: { id }, query: { data } },
            }),
          );
        }),
    },
    'internal.admin.containers.icon': {
      validate: (value) => hasId(value) && isIcon(value.icon),
      handle: (params) =>
        daemon(() => {
          const { id, icon } = params as Params<'internal.admin.containers.icon'>;
          return setIcon(id, icon);
        }),
    },
    'internal.admin.containers.control': {
      validate: (value) =>
        isRecord(value) && typeof value.containerId === 'string' && isAction(value.action),
      handle: (params) =>
        daemon(async () => {
          const { containerId, action } = params as Params<'internal.admin.containers.control'>;
          const path = { params: { path: { containerId } } };
          return unwrap(
            action === 'start'
              ? await api.POST('/api/containers/{containerId}/start', path)
              : action === 'stop'
                ? await api.POST('/api/containers/{containerId}/stop', path)
                : await api.POST('/api/containers/{containerId}/restart', path),
          );
        }),
    },
    'internal.admin.containers.output': {
      validate: (value) =>
        hasContainer(value) &&
        ['before', 'search'].every(
          (key) => value[key] === undefined || typeof value[key] === 'string',
        ) &&
        (value.level === undefined || Array.isArray(value.level)) &&
        (value.limit === undefined || Number.isSafeInteger(value.limit)),
      handle: (params) =>
        daemon(async () => {
          const { containerId, ...query } = params as OutputQuery;
          return unwrap(
            await api.GET('/api/containers/{containerId}/output', {
              params: { path: { containerId }, query },
            }),
          );
        }),
    },
    'internal.admin.containers.output.download': {
      validate: hasContainer,
      handle: (params) => {
        const { containerId } = params as { containerId: string };
        download(`/api/containers/${encodeURIComponent(containerId)}/output/file`);
        return null;
      },
    },
    'internal.admin.containers.output.clear': {
      validate: hasContainer,
      handle: (params) =>
        daemon(async () => {
          const { containerId } = params as { containerId: string };
          unwrap(
            await api.DELETE('/api/containers/{containerId}/output', {
              params: { path: { containerId } },
            }),
          );
          return null;
        }),
    },
    'internal.admin.containers.output.follow': {
      validate: (value) =>
        isRecord(value) &&
        Array.isArray(value.containerIds) &&
        value.containerIds.every((id) => typeof id === 'string'),
      handle: (params) => {
        follow((params as { containerIds: string[] }).containerIds);
        return null;
      },
    },
    'internal.admin.containers.terminal': {
      validate: hasContainer,
      handle: (params) =>
        daemon(async () => {
          const { containerId, ...body } = params as Params<'internal.admin.containers.terminal'>;
          return unwrap(
            await api.POST('/api/containers/{containerId}/terminals', {
              params: { path: { containerId } },
              body,
            }),
          );
        }),
    },
    'internal.admin.containers.window': {
      validate: (value) =>
        isRecord(value) &&
        typeof value.container === 'string' &&
        (value.view === 'logs' || value.view === 'terminal'),
      handle: (params) => openApp(coreAppIds.containers, { args: params }, { extra: true }),
    },
    'internal.admin.containers.pools': {
      validate: isRecord,
      handle: () => daemon(async () => unwrap(await api.GET('/api/storage/pools'))),
    },
    'internal.admin.auth.stepUp': {
      validate: isRecord,
      handle: () => daemon(async () => unwrap(await api.GET('/api/auth/step-up')).until ?? null),
    },
  };
  return {
    extensions,
    close: () => {
      follow([]);
    },
  };
}

/** The new lines of the containers the app follows. */
export function onOutput(app: PithyxApp, handler: (added: OutputEvent) => void): () => void {
  return app.on(OUTPUT_ADDED as unknown as EventName, (data) => {
    handler(data as unknown as OutputEvent);
  });
}

/** The WebSocket of a terminal the box gave a ticket for; keys and output are binary, everything else is JSON. */
export function terminalSocket(ticket: string): WebSocket {
  const url = new URL('/ws/containers/terminal', window.location.href);
  url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
  url.searchParams.set('pithyx-ticket', ticket);
  const socket = new WebSocket(url);
  socket.binaryType = 'arraybuffer';
  return socket;
}

export async function containersCall<M extends ContainerMethod>(
  app: PithyxApp,
  method: M,
  params: Params<M>,
): Promise<ContainerMethods[M]['result']> {
  // The SDK's call is typed to the public methods; the internal names only exist here.
  return (await app.call(
    method as unknown as MethodName,
    params as never,
  )) as ContainerMethods[M]['result'];
}
