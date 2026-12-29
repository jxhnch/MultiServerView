import type { SplitPane } from './SplitView';
import type { Server } from './types';

export const readLocal = (key: string, fallback: string) => {
  try {
    return localStorage.getItem(key) ?? fallback;
  } catch {
    return fallback;
  }
};
export const writeLocal = (key: string, value: string) => {
  try {
    localStorage.setItem(key, value);
  } catch {
    /* storage not available - the app then simply does not remember it */
  }
};

export type Phase = 'loading' | 'locked' | 'ready';
export type Section = 'hosts' | 'keys' | 'snippets' | 'forwards' | 'knownhosts' | 'logs' | 'cloud' | 'import' | 'mcp' | 'settings';
export type Theme = 'light' | 'dark';
export interface Tab {
  id: string;
  serverId: string;
  /** screen = live screen of an Android host, whose session is the shell. */
  kind: 'session' | 'sftp' | 'screen' | 'split';
  panes?: SplitPane[];
  /** Split view: typing goes to all panes. */
  broadcast?: boolean;
  reconnectKey: number;
  /** Opened again after a restart, but not shown yet: it connects when it is shown for the first time. */
  asleep?: boolean;
}
export interface Toast {
  id: number;
  msg: string;
  kind: 'ok' | 'error';
}
export interface PanelState {
  server: Server;
  key: number;
}
export const HOME = 'home';

export type ToastFn = (msg: string, kind?: 'ok' | 'error', ms?: number) => void;

export const panesOf = (t: Tab): SplitPane[] => (t.kind === 'split' ? (t.panes ?? []) : [{ id: t.id, serverId: t.serverId, reconnectKey: t.reconnectKey }]);
