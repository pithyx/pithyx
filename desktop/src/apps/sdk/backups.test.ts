import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from '../../api/client';
import { backupsHost, type BackupJobSettings, type BackupTargetRequest } from './backups';

const answered = { data: {}, response: new Response(null, { status: 200 }) };

/** The body the daemon gets when a core app calls the method. */
async function sent(method: string, params: unknown): Promise<unknown> {
  const calls = [vi.spyOn(api, 'POST'), vi.spyOn(api, 'PUT')];
  calls.forEach((call) => call.mockReset().mockResolvedValue(answered));
  const handler = Object.entries(backupsHost()).find(([name]) => name === method)?.[1] as {
    validate: (value: unknown) => boolean;
    handle: (value: unknown) => Promise<unknown>;
  };
  expect(handler.validate(params)).toBe(true);
  await handler.handle(params);
  const [, options] = calls.flatMap((call) => call.mock.calls as unknown[][])[0] ?? [];
  return JSON.parse(JSON.stringify((options as { body: unknown }).body));
}

const settings: Required<BackupJobSettings> = {
  name: 'Everything',
  sources: [{ shareId: 3, path: 'Photos' }],
  schedule: '0 2 * * *',
  enabled: true,
  retention: { last: 1, hourly: 2, daily: 3, weekly: 4, monthly: 5, yearly: 6 },
  excludes: ['*.tmp'],
  checkSchedule: '0 4 * * 0',
  checkReadPercent: 5,
  uploadLimitKib: 100,
  downloadLimitKib: 200,
  overdueHours: 48,
  testSchedule: '0 5 1 * *',
  testLimitGib: 2,
  apps: ['com.example.chat'],
};

const folder: Required<BackupTargetRequest> = {
  name: 'nas',
  kind: 'smb',
  host: 'nas',
  port: 4450,
  share: 'backup',
  path: 'box',
  user: 'ada',
  password: 'secret',
  purpose: 'target',
  hostKey: '',
};

describe('the calls of the Backup app', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('pass every field of a target on', async () => {
    expect(await sent('internal.admin.backups.create', folder)).toEqual(folder);
    expect(await sent('internal.admin.backups.update', { ...folder, id: 7 })).toEqual(folder);
  });

  it('leave out what was not entered', async () => {
    const server = { name: 'nas', host: 'nas', user: 'ada' };
    expect(await sent('internal.admin.backups.create', server)).toEqual(server);
  });

  it('pass every setting of a backup on, the apps too', async () => {
    const job = { targetId: 1, repository: 'box', existingKey: null, settings };
    expect(await sent('internal.admin.backups.createJob', job)).toEqual(job);
    expect(await sent('internal.admin.backups.updateJob', { id: 7, settings })).toEqual(settings);
  });
});
