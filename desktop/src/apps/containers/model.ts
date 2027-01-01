import type { StatusTone } from '@pithyx/ui';
import type { AppTone } from '../../shell/types';
import type {
  ContainerInfo,
  ContainerUsage,
  ProjectRight,
  ProjectSummary,
} from '../sdk/containers';

export type RiskTier = ProjectRight['tier'];

export type ContainerStateKey =
  | 'running'
  | 'starting'
  | 'unhealthy'
  | 'restarting'
  | 'ended'
  | 'failed'
  | 'created'
  | 'paused'
  | 'removing'
  | 'dead';

/** A container's state in one word: a check that fails or still runs counts more than that the container runs. */
export function containerState(container: ContainerInfo): ContainerStateKey {
  switch (container.state) {
    case 'running':
      return container.health === 'unhealthy'
        ? 'unhealthy'
        : container.health === 'starting'
          ? 'starting'
          : 'running';
    case 'exited':
      return container.exitCode === 0 || container.exitCode === null ? 'ended' : 'failed';
    case 'restarting':
    case 'paused':
    case 'removing':
    case 'dead':
      return container.state;
    default:
      return 'created';
  }
}

export const CONTAINER_TONES: Record<ContainerStateKey, StatusTone> = {
  running: 'success',
  starting: 'info',
  unhealthy: 'danger',
  restarting: 'danger',
  ended: 'neutral',
  failed: 'danger',
  created: 'neutral',
  paused: 'warning',
  removing: 'info',
  dead: 'danger',
};

export type ProjectStateKey = ProjectSummary['state'] | 'restarting';

/** A project's state; one whose container keeps ending and starting again says so instead of "partly". */
export function projectState(
  project: ProjectSummary,
  containers: readonly ContainerInfo[],
): ProjectStateKey {
  return (project.state === 'partial' || project.state === 'failed') &&
    containers.some((container) => container.state === 'restarting')
    ? 'restarting'
    : project.state;
}

export const PROJECT_TONES: Record<ProjectStateKey, StatusTone> = {
  running: 'success',
  partial: 'warning',
  failed: 'danger',
  stopped: 'neutral',
  working: 'info',
  restarting: 'danger',
};

export interface WebAddress {
  port: number;
  url: string;
}

// Services that never speak HTTP, so their port gets no link: SSH, DNS, databases, MQTT.
const NO_WEB = new Set([22, 53, 1883, 3306, 5432, 6379, 27017]);
const TLS = new Set([443, 8443]);
const EVERY_ADDRESS = new Set(['0.0.0.0', '::']);

/** The published TCP ports that may be web interfaces, as addresses under the name this page was opened with. */
export function webAddresses(containers: readonly ContainerInfo[], host: string): WebAddress[] {
  const addresses = new Map<number, WebAddress>();
  for (const { port, protocol, hostPort, hostIp } of containers.flatMap((entry) => entry.ports)) {
    if (
      hostPort === null ||
      protocol !== 'tcp' ||
      NO_WEB.has(port) ||
      hostIp === '::1' ||
      hostIp?.startsWith('127.') === true ||
      addresses.has(hostPort)
    ) {
      continue;
    }
    const at = hostIp === null || EVERY_ADDRESS.has(hostIp) ? host : hostIp;
    const name = at.includes(':') && !at.startsWith('[') ? `[${at}]` : at;
    addresses.set(hostPort, {
      port: hostPort,
      url: `${TLS.has(port) ? 'https' : 'http'}://${name}:${String(hostPort)}/`,
    });
  }
  return [...addresses.values()].sort((a, b) => a.port - b.port);
}

export interface Usage {
  cpuPercent: number | null;
  memoryBytes: number;
}

/** What several containers use together; null when none of them runs. */
export function usageOf(
  containers: readonly ContainerInfo[],
  usage: ReadonlyMap<string, ContainerUsage>,
): Usage | null {
  const samples = containers.flatMap((container) => usage.get(container.id) ?? []);
  if (samples.length === 0) {
    return null;
  }
  const measured = samples.flatMap((sample) => sample.cpuPercent ?? []);
  return {
    cpuPercent: measured.length === 0 ? null : measured.reduce((sum, value) => sum + value, 0),
    memoryBytes: samples.reduce((sum, sample) => sum + sample.memoryBytes, 0),
  };
}

const TONES: readonly AppTone[] = ['ocean', 'plum', 'amber', 'moss', 'petrol', 'rose', 'indigo'];

/** A project's colour, the same on every device and after a rename of its icon. */
export function toneOf(id: number): AppTone {
  return TONES[id % TONES.length] ?? 'petrol';
}

const RIGHT_KINDS = {
  'host.network': 'hostNetwork',
  'host.pid': 'hostPid',
  'host.ipc': 'hostIpc',
  'host.uts': 'hostUts',
  'host.cgroup': 'hostCgroup',
  'host.users': 'hostUsers',
  'host.full': 'hostFull',
  'host.interface': 'hostInterface',
  'host.devices': 'hostDevices',
  'project.files': 'projectFiles',
  'docker.socket.raw': 'dockerSocket',
} as const;

const RIGHT_PREFIXES = {
  'device:': 'device',
  'capability:': 'capability',
  'path:': 'path',
  'mount:': 'mount',
  'container:': 'container',
  'app.network:': 'appNetwork',
  'security:': 'security',
} as const;

export type RightKind =
  | (typeof RIGHT_KINDS)[keyof typeof RIGHT_KINDS]
  | (typeof RIGHT_PREFIXES)[keyof typeof RIGHT_PREFIXES]
  | 'unknown';

/** What a right of a project is about, for its title and risk text, with the path, device or name it is for. */
export function rightKind(right: string): { kind: RightKind; value: string } {
  const exact = (RIGHT_KINDS as Record<string, RightKind | undefined>)[right];
  if (exact !== undefined) {
    return { kind: exact, value: '' };
  }
  for (const [prefix, kind] of Object.entries(RIGHT_PREFIXES)) {
    if (right.startsWith(prefix)) {
      return { kind, value: right.slice(prefix.length) };
    }
  }
  return { kind: 'unknown', value: right };
}

const TIERS: readonly RiskTier[] = ['elevated', 'high', 'critical'];

/** The rights of a file the project does not hold yet, or holds with a lower risk; the daemon judges the same. */
export function missingRights(
  asked: readonly ProjectRight[],
  held: ProjectSummary['rights'],
): ProjectRight[] {
  return asked.filter(
    (right) =>
      !held.some(
        (entry) =>
          entry.right === right.right && TIERS.indexOf(entry.tier) >= TIERS.indexOf(right.tier),
      ),
  );
}

/** A name for a project from the file's name or its `name:`, as the daemon allows it; empty when nothing is left. */
export function projectName(text: string): string {
  return text
    .toLowerCase()
    .replace(/\.(ya?ml|txt)$/, '')
    .replace(/[^a-z0-9_-]+/g, '-')
    .replace(/^[-_]+|-+$/g, '')
    .slice(0, 50);
}

/** Whether the daemon takes the text as a project's name. */
export function isProjectName(name: string): boolean {
  return /^[a-z0-9][a-z0-9_-]{0,49}$/.test(name) && !name.startsWith('pithyx-');
}

/** The `name:` at the top level of a Compose file, or null. */
export function composeName(compose: string): string | null {
  const match = /^name:[ \t]*(?:"([^"\n]+)"|'([^'\n]+)'|([^\s#"'$]+))/m.exec(compose);
  return match === null ? null : (match[1] ?? match[2] ?? match[3] ?? null);
}

/** An image as the lists show it; a digest is cut to the twelve digits Docker shows too. */
export function imageLabel(image: string): string {
  return image.replace(/sha256:([0-9a-f]{12})[0-9a-f]+$/, 'sha256:$1');
}
