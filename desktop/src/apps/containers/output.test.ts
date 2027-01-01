import { describe, expect, it } from 'vitest';
import type { ContainerLine } from '../sdk/containers';
import {
  compareTimes,
  OUTPUT_KEPT,
  olderOf,
  rowsOf,
  withNew,
  withOlder,
  type Output,
} from './output';

const line = (at: string, text = at, level: ContainerLine['level'] = 'info'): ContainerLine => ({
  at: `2027-01-01T12:00:${at}Z`,
  text,
  level,
});
const texts = (output: Output) => rowsOf(output).map((row) => row.text);
const all = { level: 'all', search: '', trim: true } as const;

describe('compareTimes', () => {
  it('orders times with more and fewer decimals', () => {
    expect(compareTimes('2027-01-01T12:00:05Z', '2027-01-01T12:00:05.1Z')).toBe(-1);
    expect(compareTimes('2027-01-01T12:00:05.12Z', '2027-01-01T12:00:05.1234567Z')).toBe(-1);
    expect(compareTimes('2027-01-01T12:00:05.2Z', '2027-01-01T12:00:05.1234567+00:00')).toBe(1);
    expect(compareTimes('2027-01-01T12:00:05.1Z', '2027-01-01T12:00:05.1+00:00')).toBe(0);
  });
});

describe('rowsOf', () => {
  it('puts the lines of every container in the order of their time', () => {
    expect(
      texts({
        web: { lines: [line('01'), line('04')], more: false },
        db: { lines: [line('02'), line('03')], more: false },
      }),
    ).toEqual(['01', '02', '03', '04']);
  });

  it('holds back lines from before the point a busy container is read to', () => {
    const output: Output = {
      web: { lines: [line('10'), line('11')], more: true },
      db: { lines: [line('01'), line('10.5')], more: true },
      cache: { lines: [], more: false },
    };
    expect(texts(output)).toEqual(['10', '10.5', '11']);
    expect(olderOf(output)).toEqual([{ containerId: 'web', before: '2027-01-01T12:00:10Z' }]);
    const older = withOlder(output, [
      { containerId: 'web', page: { lines: [line('00.5'), line('09')], more: false } },
    ]);
    expect(texts(older)).toEqual(['01', '09', '10', '10.5', '11']);
    expect(olderOf(older)).toEqual([{ containerId: 'db', before: '2027-01-01T12:00:01Z' }]);
  });

  it('gives lines of the same time different keys', () => {
    const keys = rowsOf({ web: { lines: [line('01', 'a'), line('01', 'b')], more: false } }).map(
      (row) => row.key,
    );
    expect(new Set(keys).size).toBe(2);
  });
});

describe('withNew', () => {
  const output: Output = { web: { lines: [line('05')], more: false } };

  it('adds new lines and leaves out the repeated ones', () => {
    const event = { containerId: 'web', lines: [line('04'), line('05'), line('06')] };
    expect(texts(withNew(output, event, all))).toEqual(['05', '06']);
  });

  it('keeps only what the level and the search show', () => {
    const event = {
      containerId: 'web',
      lines: [line('06', 'Disk full', 'error'), line('07', 'disk ok'), line('08', 'x', 'error')],
    };
    expect(texts(withNew(output, event, { ...all, level: 'errors', search: 'DISK' }))).toEqual([
      '05',
      'Disk full',
    ]);
  });

  it('ignores a container that is not read yet', () => {
    expect(withNew(output, { containerId: 'db', lines: [line('06')] }, all)).toBe(output);
  });

  it('drops the oldest of too many lines unless the user reads further up', () => {
    const many: Output = {
      web: { lines: Array.from({ length: OUTPUT_KEPT }, () => line('05')), more: false },
    };
    const event = { containerId: 'web', lines: [line('06')] };
    expect(withNew(many, event, all).web).toMatchObject({ more: true });
    expect(withNew(many, event, all).web?.lines).toHaveLength(OUTPUT_KEPT);
    expect(withNew(many, event, { ...all, trim: false }).web).toMatchObject({ more: false });
    expect(withNew(many, event, { ...all, trim: false }).web?.lines).toHaveLength(OUTPUT_KEPT + 1);
  });
});
