import type {
  ContainerInfo,
  ContainerLine,
  ContainerOutputPage,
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
  outputMb: null,
  outputToLogs: false,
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
  settings: { showSystem: false, outputMb: 50 },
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

const line = (
  second: number,
  text: string,
  level: ContainerLine['level'] = 'info',
): ContainerLine => ({
  at: new Date(now.getTime() - (90 - second) * 1000).toISOString(),
  level,
  text,
});

const written: Record<string, ContainerLine[]> = {
  webserver: [
    line(2, '[init-user] No UID changes for paperless'),
    line(3, '[init-db-wait] Waiting for PostgreSQL to start...'),
    line(9, '[init-db-wait] Connected to PostgreSQL'),
    line(11, '[init-migrations] Apply database migrations...'),
    line(24, 'Operations to perform: Apply all migrations: account, admin, auth, documents'),
    line(31, '[INFO] [granian] Starting granian (main PID: 262)'),
    line(
      44,
      '[WARNING] [paperless.management.consumer] Using polling for the folder consume, because it is on a network file system that reports no changes',
      'warn',
    ),
    line(58, '[INFO] [paperless.consumer] Consuming invoice-2027-001.pdf'),
    line(
      66,
      '[ERROR] [paperless.parsing.tesseract] OCR of invoice-2027-001.pdf failed: the file is encrypted',
      'error',
    ),
    line(74, '[INFO] [paperless.consumer] Document invoice-2027-002.pdf consumption finished'),
  ],
  database: [
    line(5, 'PostgreSQL Database directory appears to contain a database; Skipping initialization'),
    line(6, 'LOG:  starting PostgreSQL 16.11 on x86_64-pc-linux-gnu, 64-bit'),
    line(7, 'LOG:  listening on IPv4 address "0.0.0.0", port 5432'),
    line(8, 'LOG:  database system is ready to accept connections'),
  ],
  broker: [
    line(4, '* Running mode=standalone, port=6379.'),
    line(6.5, '* Ready to accept connections tcp'),
  ],
  tika: [line(21, 'INFO  [main] 09:31:12,414 Started Apache Tika server at http://0.0.0.0:9998/')],
};

const outputOf = (containerId: string): ContainerOutputPage => {
  const service = containers.find((entry) => entry.id === containerId)?.service ?? '';
  return { lines: written[service] ?? [], more: false };
};

const PROMPT = '\x1b[1;32mroot@7c1f0a\x1b[0m:\x1b[1;34m/usr/src/paperless\x1b[0m# ';
const SCREEN = [
  `${PROMPT}ls`,
  '\x1b[1;34mconsume\x1b[0m  \x1b[1;34mdata\x1b[0m  \x1b[1;34mexport\x1b[0m  \x1b[1;34mmedia\x1b[0m  \x1b[1;34msrc\x1b[0m',
  `${PROMPT}df -h media`,
  'Filesystem                         Size  Used Avail Use% Mounted on',
  'tank/pithyx/shares/documents       3.6T  412G  3.2T  12% /usr/src/paperless/media',
  PROMPT,
].join('\r\n');

/** A terminal's connection that only ever shows one screen; the gallery has no box to connect to. */
class SampleTerminalSocket extends EventTarget {
  readyState: number = WebSocket.CONNECTING;
  binaryType = 'arraybuffer';
  onopen: (() => void) | null = null;
  onmessage: ((event: { data: ArrayBuffer }) => void) | null = null;
  onclose: (() => void) | null = null;

  constructor() {
    super();
    setTimeout(() => {
      this.readyState = WebSocket.OPEN;
      this.onopen?.();
      this.onmessage?.({ data: new TextEncoder().encode(SCREEN).buffer });
    });
  }

  send() {
    // Nobody listens.
  }

  close() {
    this.readyState = WebSocket.CLOSED;
  }
}

/** {@link seedContainers} with a terminal that connects. */
export function seedTerminal() {
  return () => {
    seedContainers()();
    const Real = window.WebSocket;
    window.WebSocket = new Proxy(Real, {
      construct: (target, [url, ...rest]: [string | URL, ...string[][]]) =>
        String(url).includes('/ws/containers/terminal')
          ? new SampleTerminalSocket()
          : new target(url, ...rest),
    });
  };
}

export const containersAnswers: ExtraAnswers = {
  'internal.admin.containers.details': (params) => details((params as { id: number }).id),
  'internal.admin.containers.check': () => check,
  'internal.admin.containers.output': (params) =>
    outputOf((params as { containerId: string }).containerId),
  'internal.admin.containers.output.follow': () => null,
  'internal.admin.containers.terminal': () => ({
    ticket: 'sample',
    expiresAt: now.toISOString(),
  }),
  'internal.admin.auth.stepUp': () => null,
};
