import { describe, expect, it } from 'vitest';
import type { ContainerInfo, ContainerUsage, ProjectSummary } from '../sdk/containers';
import {
  composeName,
  imageLabel,
  containerState,
  isProjectName,
  missingRights,
  projectName,
  projectState,
  rightKind,
  usageOf,
  webAddresses,
} from './model';

const container = (change: Partial<ContainerInfo> = {}): ContainerInfo => ({
  id: 'a',
  name: 'web-1',
  image: 'nginx:1',
  projectId: 1,
  service: 'web',
  appId: null,
  state: 'running',
  health: null,
  exitCode: null,
  restartCount: 0,
  startedAt: null,
  finishedAt: null,
  ports: [],
  createdAt: '2027-01-01T00:00:00Z',
  ...change,
});

const project = (state: ProjectSummary['state']): ProjectSummary => ({
  id: 1,
  name: 'web',
  state,
  wanted: true,
  problem: null,
  boxAccess: false,
  outputMb: null,
  outputToLogs: false,
  rights: [],
  icon: null,
  createdAt: '2027-01-01T00:00:00Z',
  updatedAt: '2027-01-01T00:00:00Z',
});

describe('containerState', () => {
  it('puts the health check before running and the exit code into an end', () => {
    expect(containerState(container())).toBe('running');
    expect(containerState(container({ health: 'unhealthy' }))).toBe('unhealthy');
    expect(containerState(container({ health: 'starting' }))).toBe('starting');
    expect(containerState(container({ state: 'exited', exitCode: 0 }))).toBe('ended');
    expect(containerState(container({ state: 'exited', exitCode: 137 }))).toBe('failed');
    expect(containerState(container({ state: 'something new' }))).toBe('created');
  });
});

describe('projectState', () => {
  it('names a container that keeps starting again, but not while the box works on the project', () => {
    const looping = [container(), container({ id: 'b', state: 'restarting' })];
    expect(projectState(project('partial'), looping)).toBe('restarting');
    expect(projectState(project('working'), looping)).toBe('working');
    expect(projectState(project('partial'), [container()])).toBe('partial');
  });
});

describe('webAddresses', () => {
  const ports = (...list: ContainerInfo['ports']) => [container({ ports: list })];

  it('links published TCP ports once under the page name', () => {
    expect(
      webAddresses(
        ports(
          { port: 80, protocol: 'tcp', hostPort: 8085, hostIp: null },
          { port: 80, protocol: 'tcp', hostPort: 8085, hostIp: '::' },
          { port: 443, protocol: 'tcp', hostPort: 8086, hostIp: '0.0.0.0' },
        ),
        'box.local',
      ),
    ).toEqual([
      { port: 8085, url: 'http://box.local:8085/' },
      { port: 8086, url: 'https://box.local:8086/' },
    ]);
  });

  it('leaves out ports nobody can open in a browser', () => {
    expect(
      webAddresses(
        ports(
          { port: 80, protocol: 'tcp', hostPort: null, hostIp: null },
          { port: 80, protocol: 'tcp', hostPort: 8080, hostIp: '127.0.0.1' },
          { port: 53, protocol: 'udp', hostPort: 5353, hostIp: null },
          { port: 5432, protocol: 'tcp', hostPort: 15432, hostIp: null },
        ),
        'box.local',
      ),
    ).toEqual([]);
  });

  it('puts IPv6 addresses into brackets', () => {
    expect(
      webAddresses(ports({ port: 80, protocol: 'tcp', hostPort: 81, hostIp: 'fd00::1' }), 'box'),
    ).toEqual([{ port: 81, url: 'http://[fd00::1]:81/' }]);
  });
});

describe('usageOf', () => {
  const sample = (id: string, cpuPercent: number | null, memoryBytes: number) =>
    [id, { id, cpuPercent, memoryBytes, receivedBytes: null, sentBytes: null }] as [
      string,
      ContainerUsage,
    ];

  it('adds up the running containers and waits for the first CPU value', () => {
    const both = [container({ id: 'a' }), container({ id: 'b' }), container({ id: 'c' })];
    expect(usageOf(both, new Map([sample('a', 1.5, 10), sample('b', null, 20)]))).toEqual({
      cpuPercent: 1.5,
      memoryBytes: 30,
    });
    expect(usageOf(both, new Map([sample('a', null, 10)]))?.cpuPercent).toBeNull();
    expect(usageOf(both, new Map())).toBeNull();
  });
});

describe('missingRights', () => {
  it('asks again for a right whose risk rose', () => {
    const asked = [
      { right: 'host.network', tier: 'high' as const, services: ['web'] },
      { right: 'path:/srv', tier: 'critical' as const, services: ['web'] },
    ];
    expect(
      missingRights(asked, [
        { right: 'host.network', tier: 'high' },
        { right: 'path:/srv', tier: 'high' },
      ]).map((right) => right.right),
    ).toEqual(['path:/srv']);
  });
});

describe('rightKind', () => {
  it('splits a right into its kind and value', () => {
    expect(rightKind('host.full')).toEqual({ kind: 'hostFull', value: '' });
    expect(rightKind('device:/dev/dri')).toEqual({ kind: 'device', value: '/dev/dri' });
    expect(rightKind('app.network:x')).toEqual({ kind: 'appNetwork', value: 'x' });
    expect(rightKind('something.else')).toEqual({ kind: 'unknown', value: 'something.else' });
  });
});

describe('project names', () => {
  it('makes a name the daemon takes', () => {
    expect(projectName('My Photos (2).yaml')).toBe('my-photos-2');
    expect(projectName('../..')).toBe('');
    expect(isProjectName('my-photos-2')).toBe(true);
    expect(isProjectName('-x')).toBe(false);
    expect(isProjectName('pithyx-x')).toBe(false);
  });

  it('cuts the digest of an image', () => {
    const digest = `sha256:${'0123456789abcdef'.repeat(4)}`;
    expect(imageLabel(digest)).toBe('sha256:0123456789ab');
    expect(imageLabel(`nginx@${digest}`)).toBe('nginx@sha256:0123456789ab');
    expect(imageLabel('ghcr.io/a/b:1.2')).toBe('ghcr.io/a/b:1.2');
  });

  it('reads the name of a Compose file at its top level only', () => {
    expect(composeName('name: paperless # mine\nservices: {}')).toBe('paperless');
    expect(composeName('services:\n  a:\n    name: no')).toBeNull();
    expect(composeName('name: "My docs"')).toBe('My docs');
    expect(composeName('name: ${NAME}')).toBeNull();
  });
});
