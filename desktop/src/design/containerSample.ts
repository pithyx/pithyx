import type {
  ContainerInfo,
  ContainerOverview,
  ContainerUsage,
  ProjectCheck,
  ProjectDetails,
  ProjectSummary,
} from '../apps/sdk/containers';
import { realtime, useRealtime } from '../realtime/connection';
import { now } from './sampleData';
import type { ExtraAnswers } from './storageSample';

// Sample data of the Containers app (#523, D447): open-source projects with their containers, one of which keeps
// restarting and one of which is stopped. Names of projects and folders are user data.

const at = (hoursAgo: number) => new Date(now.getTime() - hoursAgo * 3_600_000).toISOString();

const project = (
  id: number,
  name: string,
  symbol: string,
  change: Partial<ProjectSummary> = {},
): ProjectSummary => ({
  id,
  name,
  state: 'running',
  wanted: true,
  problem: null,
  boxAccess: false,
  rights: [],
  icon: { symbol, url: null },
  createdAt: at(24 * 60),
  updatedAt: at(24 * 9),
  ...change,
});

const projects: ProjectSummary[] = [
  project(1, 'immich', 'photo'),
  project(2, 'jellyfin', 'movie', { rights: [{ right: 'device:/dev/dri', tier: 'elevated' }] }),
  project(3, 'kavita', 'books', { state: 'stopped', wanted: false }),
  project(4, 'paperless', 'document'),
  project(5, 'part-db', 'cpu', { state: 'failed' }),
  project(6, 'tailscale', 'route', {
    boxAccess: true,
    rights: [
      { right: 'host.network', tier: 'high' },
      { right: 'device:/dev/net/tun', tier: 'elevated' },
    ],
  }),
];

let number = 0;
const container = (
  projectId: number,
  service: string,
  image: string,
  port: [number, number] | null = null,
  change: Partial<ContainerInfo> = {},
): ContainerInfo => {
  const owner = projects.find((entry) => entry.id === projectId)?.name ?? '';
  return {
    id: `c${String(++number)}`,
    name: `${owner}-${service}-1`,
    image,
    projectId,
    service,
    appId: null,
    state: 'running',
    health: null,
    exitCode: null,
    restartCount: 0,
    startedAt: at(24 * 9),
    finishedAt: null,
    ports:
      port === null ? [] : [{ port: port[1], protocol: 'tcp', hostPort: port[0], hostIp: null }],
    createdAt: at(24 * 9),
    ...change,
  };
};

const containers: ContainerInfo[] = [
  container(1, 'server', 'ghcr.io/immich-app/immich-server:release', [2283, 2283]),
  container(1, 'machine-learning', 'ghcr.io/immich-app/immich-machine-learning:release'),
  container(1, 'redis', 'valkey/valkey:8'),
  container(1, 'database', 'ghcr.io/immich-app/postgres:14'),
  container(2, 'jellyfin', 'jellyfin/jellyfin:10', [8096, 8096]),
  container(4, 'webserver', 'ghcr.io/paperless-ngx/paperless-ngx:latest', [8010, 8000], {
    health: 'healthy',
  }),
  container(4, 'database', 'postgres:16'),
  container(4, 'broker', 'redis:7'),
  container(4, 'tika', 'apache/tika:latest'),
  container(4, 'gotenberg', 'gotenberg/gotenberg:8'),
  container(5, 'partdb', 'jbtronics/part-db1:latest', [8085, 80], {
    state: 'restarting',
    exitCode: 1,
    restartCount: 14,
  }),
  container(6, 'tailscale', 'tailscale/tailscale:stable'),
];

const MIB = 1024 * 1024;
const used: [number, number][] = [
  [2.1, 980],
  [0.6, 620],
  [0.1, 24],
  [0.3, 310],
  [0.4, 612],
  [0.9, 640],
  [0.1, 118],
  [0.1, 14],
  [0.1, 290],
  [0, 62],
  [0.1, 96],
  [0.2, 48],
];
const usage: ContainerUsage[] = containers.map(({ id, projectId }, index) => ({
  id,
  cpuPercent: used[index]?.[0] ?? 0,
  memoryBytes: (used[index]?.[1] ?? 0) * MIB,
  receivedBytes: projectId === 6 ? null : (index + 3) * 41 * MIB,
  sentBytes: projectId === 6 ? null : (index + 1) * 27 * MIB,
}));

const overview: ContainerOverview = {
  engineRunning: true,
  pool: 'tank',
  settings: { showSystem: false },
  projects,
  containers,
};

/** The topics the app follows; the gallery has no connection, so it holds them for the sample to stay. */
export function seedContainers(change: Partial<ContainerOverview> = {}) {
  return () => {
    realtime.subscribe('containers');
    realtime.subscribe('containers/usage');
    useRealtime.setState((state) => ({
      data: {
        ...state.data,
        containers: { ...overview, ...change },
        'containers/usage': { at: now.toISOString(), containers: usage },
      },
    }));
  };
}

const compose = `services:
  webserver:
    image: ghcr.io/paperless-ngx/paperless-ngx:latest
    restart: unless-stopped
    ports:
      - "8010:8000"
    volumes:
      - data:/usr/src/paperless/data
      - /tank/shares/documents/Archive:/usr/src/paperless/media
      - ./consume:/usr/src/paperless/consume
    environment:
      PAPERLESS_DBHOST: database
      PAPERLESS_REDIS: redis://broker:6379

  database:
    image: postgres:16
    environment:
      POSTGRES_PASSWORD: \${DB_PASSWORD}
    volumes:
      - pgdata:/var/lib/postgresql/data

volumes:
  data:
  pgdata:
`;

const details = (id: number): ProjectDetails => {
  const summary = projects.find((entry) => entry.id === id) ?? projects[3];
  if (summary === undefined) {
    throw new Error(`No sample project ${String(id)}`);
  }
  return {
    project: summary,
    compose,
    environment: 'DB_PASSWORD=change-me\n',
    groups: {},
    folder: `/tank/.pithyx/projects/${summary.name}/files`,
    shares: [{ id: 2, name: 'Documents' }],
  };
};

const check: ProjectCheck = {
  services: [
    {
      name: 'homeassistant',
      image: 'ghcr.io/home-assistant/home-assistant:stable',
      ports: [],
    },
    {
      name: 'updater',
      image: 'containrrr/watchtower:latest',
      ports: [],
    },
  ],
  rights: [
    { right: 'docker.socket.raw', tier: 'critical', services: ['updater'] },
    { right: 'host.network', tier: 'high', services: ['homeassistant'] },
    { right: 'device:/dev/serial', tier: 'elevated', services: ['homeassistant'] },
  ],
  shares: [
    {
      service: 'homeassistant',
      shareId: 2,
      share: 'Documents',
      path: 'Home',
      target: '/media',
      readOnly: true,
    },
  ],
  missingVariables: ['TZ'],
};

export const containersAnswers: ExtraAnswers = {
  'internal.admin.containers.details': (params) => details((params as { id: number }).id),
  'internal.admin.containers.check': () => check,
  'internal.admin.auth.stepUp': () => null,
};
