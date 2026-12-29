import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { HOME, panesOf, type Phase, type Tab } from './appState';
import { api, type SavedTabs } from './bridge';
import { isTerminalProtocol, type Server } from './types';
import { getUiSettings } from './uiSettings';
import type { Tabs } from './useTabs';

/**
 * Remembers the open tabs and offers them after a restart or after unlocking.
 * Terminals connect right away. Screens, web pages and SFTP need a visible window: they connect when they are shown.
 */
export function useSavedTabs(phase: Phase, { tabs, setTabs, active, setActive }: Tabs, byId: Map<string, Server>, shellsKnown: boolean) {
  const [last, setLast] = useState<SavedTabs | null>(null);
  const [loaded, setLoaded] = useState(false);

  useEffect(() => {
    if (phase !== 'ready') return;
    let gone = false;
    void api
      .openTabs()
      .catch(() => null)
      .then((saved) => {
        if (gone) return;
        setLast(saved?.tabs.length ? saved : null);
        setLoaded(true);
      });
    return () => {
      gone = true;
      setLoaded(false);
      setLast(null);
    };
  }, [phase]);

  const restorable = useMemo(
    () =>
      (last?.tabs ?? []).flatMap((t, index) => {
        const servers = t.servers.filter((id) => byId.has(id) && (t.kind !== 'split' || isTerminalProtocol(byId.get(id)!.protocol)));
        return servers.length > 0 ? [{ kind: t.kind === 'split' && servers.length === 1 ? ('session' as const) : t.kind, servers, index }] : [];
      }),
    [last, byId],
  );

  const restore = useCallback((): boolean => {
    if (restorable.length === 0) return false;
    const opened = restorable.map(({ kind, servers }): Tab => {
      const tab: Tab = { id: crypto.randomUUID(), serverId: servers[0], kind, reconnectKey: 0 };
      if (kind === 'split') return { ...tab, panes: servers.map((serverId) => ({ id: crypto.randomUUID(), serverId, reconnectKey: 0 })), broadcast: false };
      return { ...tab, asleep: kind === 'sftp' || kind === 'screen' || !isTerminalProtocol(byId.get(servers[0])!.protocol) };
    });
    setTabs((prev) => [...prev, ...opened]);
    setActive(opened[restorable.findIndex((t) => t.index === last?.active)]?.id ?? HOME);
    setLast(null);
    return true;
  }, [restorable, last, byId, setTabs, setActive]);

  useEffect(() => {
    if (loaded && shellsKnown && getUiSettings().restoreTabs === 'always') restore();
  }, [loaded, shellsKnown, restore]);

  // One save after the other, and only the latest state: the host answers calls in parallel.
  const saving = useRef<{ next: SavedTabs | null; busy: boolean; done: string }>({ next: null, busy: false, done: '' });
  useEffect(() => {
    if (phase !== 'ready' || !loaded || (tabs.length === 0 && last)) return;
    const state = saving.current;
    state.next = {
      tabs: tabs.map((t) => ({ kind: t.kind, servers: panesOf(t).map((p) => p.serverId) })).filter((t) => t.servers.length > 0),
      active: tabs.findIndex((t) => t.id === active),
    };
    if (state.busy) return;
    state.busy = true;
    void (async () => {
      while (state.next) {
        const now = state.next;
        state.next = null;
        const text = JSON.stringify(now);
        if (text === state.done) continue;
        await api.saveOpenTabs(now).then(
          () => (state.done = text),
          () => undefined,
        );
      }
      state.busy = false;
    })();
  }, [phase, loaded, tabs, active, last]);

  const dismiss = useCallback(() => setLast(null), []);
  const offered = getUiSettings().restoreTabs === 'ask' && shellsKnown ? restorable.map((t) => t.servers.map((id) => byId.get(id)!.name).join(' + ')) : [];

  return { offered, restore, dismiss };
}
