import type { PithyxApp } from '@pithyx/sdk';
import { FitAddon } from '@xterm/addon-fit';
import { Terminal } from '@xterm/xterm';
import '@xterm/xterm/css/xterm.css';
import { useEffect, useEffectEvent, useRef, type Ref, useImperativeHandle } from 'react';
import { useTranslation } from 'react-i18next';
import { copyText } from '../../platform/browser';
import { containersCall, terminalSocket } from '../sdk/containers';
import styles from './Terminal.module.css';

/** What becomes of a terminal; `ended` without a code means that the connection was lost. */
export type TerminalState =
  | { kind: 'connecting' }
  | { kind: 'open' }
  | { kind: 'refused'; error: unknown }
  | { kind: 'ended'; code: number | null };

export interface TerminalRequest {
  containerId: string;
  /** Null for the user the container runs with. */
  user: string | null;
  /** Null for bash where the container has it, else sh. */
  shell: string | null;
  password?: string;
  totpCode?: string;
}

export interface TerminalHandle {
  /** Copies the selected text, or everything on the screen and above it. */
  copy: () => Promise<boolean>;
  focus: () => void;
}

const FONT_SIZE = 13;

/** The part of a message that is not output: the shell ended, or it could not start. */
function exitCodeOf(message: string): number | null {
  try {
    const { type, exitCode } = JSON.parse(message) as { type?: unknown; exitCode?: unknown };
    return type === 'exit' && typeof exitCode === 'number' ? exitCode : null;
  } catch {
    return null;
  }
}

/**
 * One connection to a shell in a container, drawn by xterm.js. It connects when it is mounted and ends the shell when it
 * goes, so another container, user or shell is another instance. Loaded only when a terminal opens.
 */
export function TerminalScreen({
  app,
  request,
  handle,
  onState,
  onLeave,
}: {
  app: PithyxApp;
  request: TerminalRequest;
  handle: Ref<TerminalHandle>;
  onState: (state: TerminalState) => void;
  /** Ctrl+F6 leaves the terminal, which takes every other key for itself. */
  onLeave: () => void;
}) {
  const { t } = useTranslation('containers');
  const holder = useRef<HTMLDivElement>(null);
  const terminal = useRef<Terminal | null>(null);
  const report = useEffectEvent(onState);
  const leave = useEffectEvent(onLeave);
  const label = useEffectEvent(() => t('terminal.screen'));
  const copy = async () => {
    const shown = terminal.current;
    if (shown === null) {
      return false;
    }
    let text = shown.getSelection();
    if (text === '') {
      shown.selectAll();
      text = shown.getSelection().trimEnd();
      shown.clearSelection();
    }
    return copyText(text);
  };
  useImperativeHandle(handle, () => ({
    copy,
    focus: () => {
      terminal.current?.focus();
    },
  }));

  const open = useEffectEvent((element: HTMLDivElement) => {
    const style = getComputedStyle(element);
    const screen = new Terminal({
      cursorBlink: !window.matchMedia('(prefers-reduced-motion: reduce)').matches,
      fontFamily: style.fontFamily,
      fontSize: FONT_SIZE,
      scrollback: 5000,
      theme: {
        background: style.backgroundColor,
        foreground: style.color,
        cursor: style.color,
      },
    });
    const fit = new FitAddon();
    screen.loadAddon(fit);
    terminal.current = screen;
    let active = true;
    let socket: WebSocket | null = null;
    const send = (data: string | Uint8Array<ArrayBuffer>) => {
      if (socket?.readyState === WebSocket.OPEN) {
        socket.send(data);
      }
    };
    const encoder = new TextEncoder();
    screen.onData((data) => {
      send(encoder.encode(data));
    });
    screen.onBinary((data) => {
      send(Uint8Array.from(data, (character) => character.charCodeAt(0)));
    });
    screen.onResize(({ cols, rows }) => {
      send(JSON.stringify({ type: 'resize', columns: cols, rows }));
    });
    screen.attachCustomKeyEventHandler((event) => {
      if (event.ctrlKey && event.key === 'F6') {
        if (event.type === 'keydown') {
          leave();
        }
        return false;
      }
      if (event.ctrlKey && event.shiftKey && event.code === 'KeyC') {
        event.preventDefault();
        if (event.type === 'keydown' && screen.hasSelection()) {
          void copyText(screen.getSelection());
        }
        return false;
      }
      return true;
    });
    const resized = new ResizeObserver(() => {
      // A hidden tab has no size; the terminal keeps the one it had.
      if (element.clientWidth > 0 && element.clientHeight > 0) {
        fit.fit();
      }
    });
    const connect = async () => {
      // The size of a character is measured once, so the font has to be there first.
      await document.fonts.load(`${String(FONT_SIZE)}px ${style.fontFamily}`).catch(() => []);
      if (!active) {
        return;
      }
      screen.open(element);
      screen.textarea?.setAttribute('aria-label', label());
      fit.fit();
      resized.observe(element);
      const { ticket } = await containersCall(app, 'internal.admin.containers.terminal', {
        ...request,
        columns: screen.cols,
        rows: screen.rows,
      });
      // The cleanup may have run while the box made the ticket.
      // eslint-disable-next-line @typescript-eslint/no-unnecessary-condition
      if (!active) {
        return;
      }
      let code: number | null = null;
      socket = terminalSocket(ticket);
      socket.onopen = () => {
        report({ kind: 'open' });
        // The window may have changed since the box was asked.
        send(JSON.stringify({ type: 'resize', columns: screen.cols, rows: screen.rows }));
        screen.focus();
      };
      socket.onmessage = ({ data }) => {
        if (typeof data === 'string') {
          code = exitCodeOf(data);
        } else {
          screen.write(new Uint8Array(data as ArrayBuffer));
        }
      };
      socket.onclose = () => {
        if (active) {
          report({ kind: 'ended', code });
        }
      };
    };
    report({ kind: 'connecting' });
    connect().catch((error: unknown) => {
      if (active) {
        report({ kind: 'refused', error });
      }
    });
    return () => {
      active = false;
      resized.disconnect();
      socket?.close(1000);
      screen.dispose();
      terminal.current = null;
    };
  });

  // One shell per instance, for as long as it is shown: syncing with xterm.js and its WebSocket.
  useEffect(() => (holder.current === null ? undefined : open(holder.current)), []);

  return <div ref={holder} className={styles.screen} />;
}
