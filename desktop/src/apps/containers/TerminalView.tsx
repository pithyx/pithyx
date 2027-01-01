import type { PithyxApp } from '@pithyx/sdk';
import { Button, PasswordField, Select, TextField, Toolbar, ToolbarSeparator } from '@pithyx/ui';
import { lazy, Suspense, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { IconCopy, IconExternalLink, IconRefresh } from '../../ui/icons';
import type { ContainerInfo } from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import { usesTwoFactor } from './parts';
import type { TerminalHandle, TerminalState } from './TerminalScreen';
import styles from './Terminal.module.css';

const TerminalScreen = lazy(() =>
  import('./TerminalScreen').then((module) => ({ default: module.TerminalScreen })),
);

const STEP_UP = 'auth.step_up.required';
const SHELLS = ['auto', 'sh', 'bash', 'ash'] as const;
const USERS = ['root', 'image'] as const;

/**
 * A shell in a running container (#524). It is a shell in the container, not on the box: whoever needs one on the box
 * uses SSH. The box asks for the password first where the container could reach the box itself.
 */
export function TerminalView({
  app,
  containers,
  name,
  onName,
  onWindow,
}: {
  app: PithyxApp;
  containers: readonly ContainerInfo[];
  /** The container of the shell, by its name; null for the first that runs. */
  name: string | null;
  onName?: (name: string) => void;
  onWindow?: (name: string) => void;
}) {
  const { t } = useTranslation('containers');
  const [user, setUser] = useState<(typeof USERS)[number]>('root');
  const [shell, setShell] = useState<(typeof SHELLS)[number]>('auto');
  const [attempt, setAttempt] = useState(0);
  const [state, setState] = useState<TerminalState>({ kind: 'connecting' });
  const [credentials, setCredentials] = useState<{ password: string; totpCode?: string } | null>(
    null,
  );
  const [copied, setCopied] = useState<boolean | null>(null);
  const handle = useRef<TerminalHandle>(null);
  const toolbar = useRef<HTMLDivElement>(null);
  // The container of the first shell, when the user picked none.
  const [opened, setOpened] = useState<string | null>(null);
  const wanted = name ?? opened;
  const running = containers.filter((container) => container.state === 'running');
  // A container that stops ends its terminal, which says so: moving on to another one would send the next keys there.
  const shown =
    wanted === null ? running[0] : running.find((container) => container.name === wanted);
  const label = (container: ContainerInfo) => container.service ?? container.name;
  const again = () => {
    setState({ kind: 'connecting' });
    setAttempt((count) => count + 1);
  };
  const refused = state.kind === 'refused' ? describeProblem(state.error) : null;
  // Besides the question itself, a wrong password or code is refused with a code of the same area.
  const code = refused?.code ?? '';
  const asks = code.startsWith('auth.');
  return (
    <div className={styles.view}>
      <div ref={toolbar}>
        <Toolbar aria-label={t('terminal.toolbar')}>
          {onName !== undefined && (
            <Select
              aria-label={t('output.container')}
              className={styles.select}
              placeholder={wanted ?? t('terminal.none')}
              options={running.map((container) => ({
                id: container.name,
                label: label(container),
              }))}
              isDisabled={running.length === 0}
              value={shown?.name ?? null}
              onChange={(key) => {
                if (key !== null) {
                  setState({ kind: 'connecting' });
                  onName(String(key));
                }
              }}
            />
          )}
          <Select
            aria-label={t('terminal.user')}
            className={styles.select}
            options={USERS.map((entry) => ({ id: entry, label: t(`terminal.users.${entry}`) }))}
            value={user}
            onChange={(key) => {
              setState({ kind: 'connecting' });
              setUser(USERS.find((entry) => entry === key) ?? 'root');
            }}
          />
          <Select
            aria-label={t('terminal.shell')}
            className={styles.select}
            options={SHELLS.map((entry) => ({
              id: entry,
              label: entry === 'auto' ? t('terminal.autoShell') : entry,
            }))}
            value={shell}
            onChange={(key) => {
              setState({ kind: 'connecting' });
              setShell(SHELLS.find((entry) => entry === key) ?? 'auto');
            }}
          />
          <ToolbarSeparator />
          <Button
            isDisabled={shown === undefined || state.kind === 'refused'}
            onPress={() => {
              void handle.current?.copy().then(setCopied);
            }}
          >
            <IconCopy size={18} stroke={1.75} aria-hidden />
            {t('terminal.copy')}
          </Button>
          {onWindow !== undefined && (
            <Button
              isDisabled={shown === undefined}
              onPress={() => {
                if (shown !== undefined) {
                  onWindow(shown.name);
                }
              }}
            >
              <IconExternalLink size={18} stroke={1.75} aria-hidden />
              {t('output.window')}
            </Button>
          )}
        </Toolbar>
      </div>
      {asks ? (
        <StepUp
          app={app}
          error={code === STEP_UP ? null : refused}
          onConfirm={(typed) => {
            setCredentials(typed);
            again();
          }}
        />
      ) : (
        refused !== null && <ErrorNotice error={refused} />
      )}
      {shown === undefined ? (
        <p className={styles.empty}>
          {wanted === null ? t('terminal.noContainers') : t('terminal.stopped', { name: wanted })}
        </p>
      ) : (
        <div className={styles.frame} data-refused={refused === null ? undefined : ''}>
          <Suspense fallback={<div className={styles.screen} />}>
            <TerminalScreen
              key={`${shown.id}|${user}|${shell}|${String(attempt)}`}
              app={app}
              request={{
                containerId: shown.id,
                user: user === 'root' ? '0' : null,
                shell: shell === 'auto' ? null : shell,
                ...credentials,
              }}
              handle={handle}
              onState={(next) => {
                setState(next);
                setCopied(null);
                if (next.kind === 'open') {
                  setOpened(shown.name);
                  setCredentials(null);
                }
              }}
              onLeave={() => {
                toolbar.current?.querySelector('button')?.focus();
              }}
            />
          </Suspense>
        </div>
      )}
      {shown !== undefined && (
        <div className={styles.status}>
          <span role="status">
            {state.kind === 'open'
              ? t('terminal.connected', { name: label(shown) })
              : state.kind === 'connecting'
                ? t('terminal.connecting')
                : state.kind === 'refused'
                  ? t('terminal.notConnected')
                  : state.code === null
                    ? t('terminal.lost')
                    : t('terminal.ended', { code: state.code })}
          </span>
          {(state.kind === 'ended' || (state.kind === 'refused' && !asks)) && (
            <Button size="sm" onPress={again}>
              <IconRefresh size={16} stroke={1.75} aria-hidden />
              {t('terminal.again')}
            </Button>
          )}
          {copied !== null && (
            <span role="status">{t(copied ? 'terminal.copied' : 'terminal.notCopied')}</span>
          )}
          <span className={styles.statusEnd}>{t('terminal.keys')}</span>
        </div>
      )}
    </div>
  );
}

/** Asks for the password before a shell in a container that could reach the box itself. */
function StepUp({
  app,
  error,
  onConfirm,
}: {
  app: PithyxApp;
  error: ReturnType<typeof describeProblem> | null;
  onConfirm: (typed: { password: string; totpCode?: string }) => void;
}) {
  const { t } = useTranslation('containers');
  const twoFactor = usesTwoFactor(app);
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  return (
    <form
      className={styles.stepUp}
      onSubmit={(event) => {
        event.preventDefault();
        if (password !== '' && (!twoFactor || code.trim() !== '')) {
          onConfirm({ password, ...(twoFactor ? { totpCode: code.trim() } : {}) });
        }
      }}
    >
      <p className={styles.stepUpText}>{t('terminal.stepUp', { twoFactor: String(twoFactor) })}</p>
      <PasswordField
        label={t('rights.password')}
        value={password}
        onChange={setPassword}
        autoComplete="current-password"
      />
      {twoFactor && (
        <TextField
          label={t('rights.code')}
          value={code}
          onChange={setCode}
          inputMode="numeric"
          autoComplete="one-time-code"
        />
      )}
      {error !== null && <ErrorNotice error={error} />}
      <span>
        <Button
          variant="primary"
          type="submit"
          isDisabled={password === '' || (twoFactor && code.trim() === '')}
        >
          {t('terminal.connect')}
        </Button>
      </span>
    </form>
  );
}
