import type { ContainerLine, ContainerOutputPage, OutputEvent } from '../sdk/containers';

/** Lines read at once per container. */
export const OUTPUT_PAGE = 500;

/** More lines than this per container are dropped again at the old end while new ones arrive. */
export const OUTPUT_KEPT = 5000;

export const OUTPUT_LEVELS = ['all', 'warnings', 'errors'] as const;
export type OutputLevel = (typeof OUTPUT_LEVELS)[number];

/** The levels a choice asks the box for; none for every line. */
export const LEVELS_OF: Record<OutputLevel, readonly ContainerLine['level'][]> = {
  all: [],
  warnings: ['warn', 'error'],
  errors: ['error'],
};

/** What is read of each container: its lines, oldest first, and whether older ones exist. */
export type Output = Readonly<Record<string, ContainerOutputPage>>;

export interface OutputRow extends ContainerLine {
  containerId: string;
  /** Stays with the line while older and newer ones are added. */
  key: string;
}

/**
 * Compares two times of lines. They have up to seven decimals, which Date cuts, and the box leaves out zeros at the
 * end, so the texts are compared without their zone.
 */
export function compareTimes(a: string, b: string): number {
  const first = a.replace(/Z|[+-]\d\d:\d\d$/, '');
  const second = b.replace(/Z|[+-]\d\d:\d\d$/, '');
  return first < second ? -1 : first > second ? 1 : 0;
}

/** The time from which on every container's lines are read; null when everything is. */
function readFrom(output: Output): string | null {
  return Object.values(output).reduce<string | null>((from, { lines, more }) => {
    const first = more ? lines[0]?.at : undefined;
    return first !== undefined && (from === null || compareTimes(first, from) > 0) ? first : from;
  }, null);
}

/**
 * The lines of every container by time. One that wrote a lot is read less far back than a quiet one, so lines from
 * before that point wait until the busy one's older lines are read too; otherwise a stretch would look quiet.
 */
export function rowsOf(output: Output): OutputRow[] {
  const from = readFrom(output);
  const rows = Object.entries(output).flatMap(([containerId, { lines }]) => {
    let previous = '';
    let same = 0;
    return lines.flatMap((line) => {
      same = line.at === previous ? same + 1 : 0;
      previous = line.at;
      return from !== null && compareTimes(line.at, from) < 0
        ? []
        : [{ ...line, containerId, key: `${containerId}/${line.at}/${String(same)}` }];
    });
  });
  return rows.sort((a, b) => compareTimes(a.at, b.at));
}

/** The containers whose older lines come next, each with the time to read before; empty when everything is read. */
export function olderOf(output: Output): { containerId: string; before: string }[] {
  const from = readFrom(output);
  return Object.entries(output).flatMap(([containerId, { lines, more }]) => {
    const first = lines[0]?.at;
    return more && first !== undefined && from !== null && compareTimes(first, from) === 0
      ? [{ containerId, before: first }]
      : [];
  });
}

/** The output with a page of older lines in front. */
export function withOlder(
  output: Output,
  pages: readonly { containerId: string; page: ContainerOutputPage }[],
): Output {
  const next = { ...output };
  for (const { containerId, page } of pages) {
    next[containerId] = {
      lines: [...page.lines, ...(output[containerId]?.lines ?? [])],
      more: page.more,
    };
  }
  return next;
}

/** Whether a new line belongs to what is shown; the box filters the lines it reads the same way. */
function shows(line: ContainerLine, level: OutputLevel, search: string): boolean {
  const levels = LEVELS_OF[level];
  return (
    (levels.length === 0 || levels.includes(line.level)) &&
    (search === '' || line.text.toLowerCase().includes(search.toLowerCase()))
  );
}

/**
 * The output with new lines at the end. The box repeats the last seconds when it starts to follow a container, so lines
 * up to the newest one known are left out. `trim` drops the oldest of too many lines; while the user reads further up,
 * they stay.
 */
export function withNew(
  output: Output,
  event: Pick<OutputEvent, 'containerId' | 'lines'>,
  view: { level: OutputLevel; search: string; trim: boolean },
): Output {
  const current = output[event.containerId];
  if (current === undefined) {
    return output;
  }
  const newest = current.lines.at(-1)?.at;
  const fresh = event.lines.filter(
    (line) =>
      (newest === undefined || compareTimes(line.at, newest) > 0) &&
      shows(line, view.level, view.search),
  );
  if (fresh.length === 0) {
    return output;
  }
  const lines = [...current.lines, ...fresh];
  const cut = view.trim && lines.length > OUTPUT_KEPT;
  return {
    ...output,
    [event.containerId]: {
      lines: cut ? lines.slice(-OUTPUT_KEPT) : lines,
      more: cut || current.more,
    },
  };
}
