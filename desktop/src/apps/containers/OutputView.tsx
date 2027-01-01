import type { PithyxApp } from '@pithyx/sdk';
import {
  Button,
  Dialog,
  Menu,
  MenuItem,
  MenuPopover,
  MenuTrigger,
  SearchField,
  Select,
  Toolbar,
  ToolbarSeparator,
} from '@pithyx/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useVirtualizer } from '@tanstack/react-virtual';
import { useEffect, useEffectEvent, useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { formatBytes } from '../../desktop/format';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { useFormatLocale } from '../../i18n';
import {
  IconDownload,
  IconEraser,
  IconExternalLink,
  IconPlayerPause,
  IconPlayerPlay,
} from '../../ui/icons';
import { containersCall, onOutput, type ContainerInfo, type OutputEvent } from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import {
  LEVELS_OF,
  olderOf,
  OUTPUT_LEVELS,
  OUTPUT_PAGE,
  rowsOf,
  withNew,
  withOlder,
  type Output,
  type OutputLevel,
  type OutputRow,
} from './output';
import styles from './Output.module.css';

const ALL = 'all';
const SEARCH_DELAY = 300;
const ROW_HEIGHT = 22;
// Older lines are read before the reader arrives at the first one.
const READ_AHEAD = 600;
// Events kept while a page loads, so no line falls between the page and the live ones.
const KEPT_EVENTS = 100;

/** What a container is called where its project is known. */
const shortName = (container: ContainerInfo) => container.service ?? container.name;

/**
 * What the containers of a project, or one container, write (#524): read over the API from the newest line backwards
 * and continued live from the topic `containers/output/<id>`. Docker keeps the lines; the box stores none of them
 * unless the project also writes into the Log Center.
 */
export function OutputView({
  app,
  containers,
  name,
  onName,
  limitMb,
  inLogCenter,
  onWindow,
}: {
  app: PithyxApp;
  containers: readonly ContainerInfo[];
  /** The container shown, by its name, which stays when it is made again; null for all of them. */
  name: string | null;
  onName?: (name: string | null) => void;
  /** How much Docker keeps of each container; null for containers the box sets no limit for. */
  limitMb: number | null;
  inLogCenter: boolean;
  /** Opens the container in a window of its own. */
  onWindow?: (name: string) => void;
}) {
  const { t } = useTranslation('containers');
  const locale = useFormatLocale();
  const queryClient = useQueryClient();
  const [level, setLevel] = useState<OutputLevel>('all');
  const [searchText, setSearchText] = useState('');
  const [search, setSearch] = useState('');
  const [live, setLive] = useState(true);
  const [skipped, setSkipped] = useState(0);
  const [clearing, setClearing] = useState(false);
  const recent = useRef<OutputEvent[]>([]);
  const atEnd = useRef(true);
  const chosen = containers.find((container) => container.name === name);
  const shown = chosen === undefined ? containers : [chosen];
  const ids = shown.map((container) => container.id).sort();
  const idsKey = ids.join(' ');
  const queryKey = ['containers', 'output', idsKey, level, search] as const;
  const view = { level, search };
  const filter = {
    limit: OUTPUT_PAGE,
    ...(level === 'all' ? {} : { level: [...LEVELS_OF[level]] }),
    ...(search === '' ? {} : { search }),
  };
  const read = async (containerId: string, before?: string) => ({
    containerId,
    page: await containersCall(app, 'internal.admin.containers.output', {
      containerId,
      ...filter,
      ...(before === undefined ? {} : { before }),
    }),
  });

  // Typing filters after a short pause, so every key does not ask the box: syncing with a timer.
  useEffect(() => {
    const timer = setTimeout(() => {
      setSearch(searchText);
    }, SEARCH_DELAY);
    return () => {
      clearTimeout(timer);
    };
  }, [searchText]);

  const output = useQuery({
    queryKey,
    queryFn: async () => {
      const pages = await Promise.all(ids.map((id) => read(id)));
      setSkipped(0);
      return recent.current.reduce<Output>(
        (current, event) => withNew(current, event, { ...view, trim: true }),
        withOlder({}, pages),
      );
    },
    // Lines go on while nobody looks, so every visit reads them again.
    staleTime: 0,
    gcTime: 0,
  });
  const older = useMutation({
    mutationFn: () =>
      Promise.all(
        olderOf(output.data ?? {}).map(({ containerId, before }) => read(containerId, before)),
      ),
    onSuccess: (pages) => {
      queryClient.setQueryData<Output>(queryKey, (current) => current && withOlder(current, pages));
    },
  });
  const clear = useMutation({
    mutationFn: () =>
      Promise.all(
        ids.map((containerId) =>
          containersCall(app, 'internal.admin.containers.output.clear', { containerId }),
        ),
      ),
    onSuccess: async () => {
      recent.current = [];
      setClearing(false);
      await queryClient.invalidateQueries({ queryKey });
    },
  });

  const receive = useEffectEvent((event: OutputEvent) => {
    if (event.lines.length === 0 && event.skipped === 0) {
      // The box starts to follow the container. After a lost connection, lines are missing in between.
      if (output.data !== undefined) {
        void queryClient.invalidateQueries({ queryKey });
      }
      return;
    }
    recent.current = [...recent.current, event].slice(-KEPT_EVENTS);
    if (event.skipped > 0) {
      setSkipped((count) => count + event.skipped);
    }
    queryClient.setQueryData<Output>(
      queryKey,
      (current) => current && withNew(current, event, { ...view, trim: atEnd.current }),
    );
  });

  // While live, the window follows the topic of each container: syncing with the WebSocket.
  useEffect(() => {
    if (!live || idsKey === '') {
      return undefined;
    }
    const stop = onOutput(app, receive);
    void containersCall(app, 'internal.admin.containers.output.follow', {
      containerIds: idsKey.split(' '),
    });
    return () => {
      stop();
      recent.current = [];
      void containersCall(app, 'internal.admin.containers.output.follow', { containerIds: [] });
    };
  }, [app, live, idsKey]);

  const rows = rowsOf(output.data ?? {});
  const hasOlder = output.data !== undefined && olderOf(output.data).length > 0;
  const names = new Map(containers.map((container) => [container.id, shortName(container)]));
  const save = (containerId: string) => {
    void containersCall(app, 'internal.admin.containers.output.download', { containerId });
  };
  const [only] = shown;
  const downloadLabel = (
    <>
      <IconDownload size={18} stroke={1.75} aria-hidden />
      {t('output.download')}
    </>
  );
  const windowLabel = (
    <>
      <IconExternalLink size={18} stroke={1.75} aria-hidden />
      {t('output.window')}
    </>
  );
  if (containers.length === 0) {
    return <p className={styles.empty}>{t('output.noContainers')}</p>;
  }
  return (
    <div className={styles.view}>
      <Toolbar
        aria-label={t('output.toolbar')}
        end={
          <SearchField
            label={t('output.search')}
            placeholder={t('output.search')}
            className={styles.search}
            value={searchText}
            onChange={setSearchText}
          />
        }
      >
        {onName !== undefined && containers.length > 1 && (
          <Select
            aria-label={t('output.container')}
            className={styles.select}
            options={[
              { id: ALL, label: t('output.all') },
              ...containers.map((container) => ({
                id: `=${container.name}`,
                label: shortName(container),
              })),
            ]}
            value={chosen === undefined ? ALL : `=${chosen.name}`}
            onChange={(key) => {
              onName(key === null || key === ALL ? null : String(key).slice(1));
            }}
          />
        )}
        <Select
          aria-label={t('output.level')}
          className={styles.select}
          options={OUTPUT_LEVELS.map((entry) => ({
            id: entry,
            label: t(`output.levels.${entry}`),
          }))}
          value={level}
          onChange={(key) => {
            setLevel(OUTPUT_LEVELS.find((entry) => entry === key) ?? 'all');
          }}
        />
        <ToolbarSeparator />
        <Button
          onPress={() => {
            if (!live) {
              // Back to live: read what came while paused, then follow.
              void queryClient.invalidateQueries({ queryKey });
            }
            setLive(!live);
          }}
        >
          {live ? (
            <IconPlayerPause size={18} stroke={1.75} aria-hidden />
          ) : (
            <IconPlayerPlay size={18} stroke={1.75} aria-hidden />
          )}
          {t(live ? 'output.pause' : 'output.resume')}
        </Button>
        {shown.length === 1 && only !== undefined ? (
          <Button
            onPress={() => {
              save(only.id);
            }}
          >
            {downloadLabel}
          </Button>
        ) : (
          <MenuTrigger>
            <Button>{downloadLabel}</Button>
            <MenuPopover placement="bottom start">
              <Menu
                aria-label={t('output.download')}
                onAction={(id) => {
                  save(String(id));
                }}
              >
                {shown.map((container) => (
                  <MenuItem key={container.id} id={container.id}>
                    {shortName(container)}
                  </MenuItem>
                ))}
              </Menu>
            </MenuPopover>
          </MenuTrigger>
        )}
        <Button
          onPress={() => {
            clear.reset();
            setClearing(true);
          }}
        >
          <IconEraser size={18} stroke={1.75} aria-hidden />
          {t('output.clear')}
        </Button>
        {onWindow !== undefined &&
          (shown.length === 1 && only !== undefined ? (
            <Button
              onPress={() => {
                onWindow(only.name);
              }}
            >
              {windowLabel}
            </Button>
          ) : (
            <MenuTrigger>
              <Button>{windowLabel}</Button>
              <MenuPopover placement="bottom start">
                <Menu
                  aria-label={t('output.window')}
                  onAction={(name) => {
                    onWindow(String(name));
                  }}
                >
                  {shown.map((container) => (
                    <MenuItem key={container.name} id={container.name}>
                      {shortName(container)}
                    </MenuItem>
                  ))}
                </Menu>
              </MenuPopover>
            </MenuTrigger>
          ))}
      </Toolbar>
      {output.isError && <ErrorNotice error={describeProblem(output.error)} />}
      {older.isError && <ErrorNotice error={describeProblem(older.error)} />}
      <Lines
        // Another choice starts at its newest line.
        key={`${idsKey}|${level}|${search}`}
        rows={rows}
        names={shown.length > 1 ? names : null}
        empty={
          output.isPending
            ? t('output.loading')
            : t(level === 'all' && search === '' ? 'output.empty' : 'output.noMatch')
        }
        onScroll={(element) => {
          atEnd.current =
            element.scrollHeight - element.scrollTop - element.clientHeight < ROW_HEIGHT;
          if (element.scrollTop < READ_AHEAD && hasOlder && !older.isPending && !older.isError) {
            older.mutate();
          }
        }}
      />
      <div className={styles.status}>
        <span>{t(live ? 'output.live' : 'output.paused')}</span>
        <span>{t('output.lines', { count: rows.length })}</span>
        {hasOlder && (
          <Button
            size="sm"
            isDisabled={older.isPending}
            onPress={() => {
              older.mutate();
            }}
          >
            {t('output.older')}
          </Button>
        )}
        {skipped > 0 && <span>{t('output.skipped', { count: skipped })}</span>}
        <span className={styles.statusEnd}>
          {limitMb !== null &&
            `${t('output.limit', { size: formatBytes(limitMb * 1_000_000, locale) })} `}
          {t(inLogCenter ? 'output.inLogCenter' : 'output.stays')}
        </span>
      </div>
      {clearing && (
        <Dialog
          isOpen
          role="alertdialog"
          tone="danger"
          onOpenChange={(open) => {
            if (!open) {
              setClearing(false);
            }
          }}
          title={t('output.clearTitle')}
          actions={
            <>
              <Button
                onPress={() => {
                  setClearing(false);
                }}
              >
                {t('output.cancel')}
              </Button>
              <Button
                variant="danger"
                isDisabled={clear.isPending}
                onPress={() => {
                  clear.mutate();
                }}
              >
                {t('output.clear')}
              </Button>
            </>
          }
        >
          <p>{t('output.clearText', { names: shown.map(shortName).join(', ') })}</p>
          {clear.isError && <ErrorNotice error={describeProblem(clear.error)} />}
        </Dialog>
      )}
    </div>
  );
}

/** The lines, newest last. It stays at the end while new ones arrive, and at its place while the user reads further up. */
function Lines({
  rows,
  names,
  empty,
  onScroll,
}: {
  rows: readonly OutputRow[];
  /** The containers' names in front of their lines; null for the lines of one. */
  names: ReadonlyMap<string, string> | null;
  empty: string;
  onScroll: (element: HTMLDivElement) => void;
}) {
  const { t } = useTranslation('containers');
  const locale = useFormatLocale();
  const scroll = useRef<HTMLDivElement>(null);
  // The compiler skips this component; the virtualizer's functions are only used here.
  // eslint-disable-next-line react-hooks/incompatible-library
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroll.current,
    estimateSize: () => ROW_HEIGHT,
    getItemKey: (index) => rows[index]?.key ?? index,
    overscan: 20,
    anchorTo: 'end',
    followOnAppend: true,
    scrollEndThreshold: ROW_HEIGHT,
  });
  const filled = rows.length > 0;
  const toEnd = useEffectEvent(() => {
    virtualizer.scrollToEnd();
  });
  useLayoutEffect(() => {
    if (filled) {
      toEnd();
    }
  }, [filled]);
  const time = new Intl.DateTimeFormat(locale, { timeStyle: 'medium' });
  const dated = new Intl.DateTimeFormat(locale, {
    day: '2-digit',
    month: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  });
  const today = new Date().toDateString();
  const timeOf = (at: string) => {
    const date = new Date(at);
    return date.toDateString() === today ? time.format(date) : dated.format(date);
  };
  return (
    <div
      ref={scroll}
      className={styles.list}
      role="region"
      tabIndex={0}
      aria-label={t('output.list')}
      onScroll={(event) => {
        onScroll(event.currentTarget);
      }}
    >
      {!filled && (
        <p className={styles.empty} role="status">
          {empty}
        </p>
      )}
      <div className={styles.rows} style={{ height: virtualizer.getTotalSize() }}>
        {virtualizer.getVirtualItems().map((item) => {
          const row = rows[item.index];
          return row === undefined ? null : (
            <div
              key={item.key}
              ref={virtualizer.measureElement}
              data-index={item.index}
              className={styles.line}
              data-level={row.level}
              style={{ transform: `translateY(${String(item.start)}px)` }}
            >
              <span className={styles.time}>{timeOf(row.at)}</span>
              {names !== null && (
                <span className={styles.source}>{names.get(row.containerId)}</span>
              )}
              {(row.level === 'warn' || row.level === 'error') && (
                <span className="visually-hidden">{t(`output.lineLevel.${row.level}`)}</span>
              )}
              <span className={styles.text}>{row.text}</span>
            </div>
          );
        })}
      </div>
    </div>
  );
}
