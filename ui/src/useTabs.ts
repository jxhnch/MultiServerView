import { useCallback, useEffect, useRef, useState } from 'react';
import { HOME, panesOf, type Tab } from './appState';
import { isTerminalProtocol, type Server, type SessionStatus } from './types';

/** The open tabs, which one is shown, and the split views made of them. */
export function useTabs(byId: Map<string, Server>, onSplit: () => void) {
  const [tabs, setTabs] = useState<Tab[]>([]);
  const [statuses, setStatuses] = useState<Record<string, SessionStatus>>({});
  const [active, setActive] = useState<string>(HOME);

  /** Tabs closed in this run, the latest last. */
  const closed = useRef<{ tab: Tab; index: number }[]>([]);
  const rememberClosed = useCallback(
    (gone: Tab[]) => {
      closed.current = [...closed.current, ...gone.map((tab) => ({ tab, index: tabs.indexOf(tab) }))].slice(-20);
    },
    [tabs],
  );

  const closeTab = useCallback(
    (id: string) => {
      const i = tabs.findIndex((t) => t.id === id);
      const next = tabs.filter((t) => t.id !== id);
      rememberClosed(tabs.filter((t) => t.id === id));
      setTabs(next);
      setStatuses((prev) => {
        const { [id]: _gone, ...rest } = prev;
        return rest;
      });
      if (active === id) setActive(next[Math.min(i, next.length - 1)]?.id ?? HOME);
    },
    [tabs, active, rememberClosed],
  );

  /** Opens the tab again that was closed last. False if there is none. */
  const reopenClosed = useCallback(() => {
    for (let last = closed.current.pop(); last; last = closed.current.pop()) {
      const { tab, index } = last;
      const panes = tab.panes?.filter((p) => byId.has(p.serverId)).map((p) => ({ id: crypto.randomUUID(), serverId: p.serverId, reconnectKey: 0 }));
      if (tab.kind === 'split' ? !panes?.length : !byId.has(tab.serverId)) continue;
      const again: Tab = { id: crypto.randomUUID(), serverId: panes?.[0]?.serverId ?? tab.serverId, kind: tab.kind, panes, reconnectKey: 0 };
      setTabs((prev) => [...prev.slice(0, index), again, ...prev.slice(index)]);
      setActive(again.id);
      return true;
    }
    return false;
  }, [byId]);

  // A tab that was opened again after a restart connects when it is shown for the first time.
  useEffect(() => {
    setTabs((prev) => (prev.some((t) => t.id === active && t.asleep) ? prev.map((t) => (t.id === active ? { ...t, asleep: false } : t)) : prev));
  }, [active, tabs]);

  const reconnect = useCallback(
    (id: string) => setTabs((prev) => prev.map((t) => (t.id === id ? { ...t, reconnectKey: t.reconnectKey + 1 } : t))),
    [],
  );

  const closeTabs = useCallback(
    (keep: (t: Tab, index: number) => boolean, from: string) => {
      const next = tabs.filter(keep);
      rememberClosed(tabs.filter((t) => !next.includes(t)));
      setTabs(next);
      setStatuses((prev) => Object.fromEntries(Object.entries(prev).filter(([k]) => next.some((t) => t.id === k))));
      if (!next.some((t) => t.id === active)) setActive(next.some((t) => t.id === from) ? from : (next[next.length - 1]?.id ?? HOME));
    },
    [tabs, active, rememberClosed],
  );

  /** Connects the given terminals of a split view again. */
  const reconnectPanes = useCallback(
    (id: string, panes: string[]) =>
      setTabs((prev) => prev.map((t) => (t.id === id ? { ...t, panes: t.panes?.map((p) => (panes.includes(p.id) ? { ...p, reconnectKey: p.reconnectKey + 1 } : p)) } : t))),
    [],
  );

  const cycle = useCallback(
    (dir: 1 | -1) => {
      const order = [HOME, ...tabs.map((t) => t.id)];
      const i = order.indexOf(active);
      setActive(order[(i + dir + order.length) % order.length]);
    },
    [tabs, active],
  );

  /** Tabs in the order they were looked at, the latest last. */
  const recent = useRef<string[]>([]);
  useEffect(() => {
    if (active !== HOME) recent.current = [...recent.current.filter((id) => id !== active), active];
  }, [active]);

  const moveTab = useCallback((id: string, targetId: string, after: boolean) => {
    setTabs((prev) => {
      const item = prev.find((t) => t.id === id);
      if (!item || id === targetId) return prev;
      const rest = prev.filter((t) => t.id !== id);
      const to = rest.findIndex((t) => t.id === targetId);
      if (to < 0) return prev;
      rest.splice(after ? to + 1 : to, 0, item);
      return rest.every((t, i) => t === prev[i]) ? prev : rest;
    });
  }, []);

  /** Only terminals can stand side by side. */
  const isTerminalTab = (t: Tab) => t.kind === 'split' || (t.kind === 'session' && isTerminalProtocol(byId.get(t.serverId)?.protocol ?? 'ssh'));

  /** What the dragged tab would share the window with: the one on screen, or else the terminal looked at last. */
  function splitPartner(dragged: Tab): Tab | undefined {
    const candidates = tabs.filter((t) => t.id !== dragged.id && isTerminalTab(t));
    const shown = candidates.find((t) => t.id === active);
    if (shown || (active !== dragged.id && active !== HOME)) return shown;
    const seen = [...recent.current].reverse();
    for (const id of seen) {
      const t = candidates.find((c) => c.id === id);
      if (t) return t;
    }
    return candidates[candidates.length - 1];
  }

  /** Puts two tabs into one split view. The sessions keep running: their terminals only get new places. */
  function mergeIntoSplit(draggedId: string, partnerId: string, side: 'left' | 'right') {
    const dragged = tabs.find((t) => t.id === draggedId);
    const partner = tabs.find((t) => t.id === partnerId);
    if (!dragged || !partner) return;
    const panes = side === 'left' ? [...panesOf(dragged), ...panesOf(partner)] : [...panesOf(partner), ...panesOf(dragged)];
    const split: Tab = { id: partner.kind === 'split' ? partner.id : crypto.randomUUID(), serverId: panes[0].serverId, kind: 'split', panes, reconnectKey: 0, broadcast: false };
    setTabs((prev) => prev.flatMap((t) => (t.id === partnerId ? [split] : t.id === draggedId ? [] : [t])));
    onSplit();
    setActive(split.id);
  }

  /** A pane gets its own tab again, right after the split view. */
  function popOut(splitId: string, paneId: string) {
    const pane = tabs.find((t) => t.id === splitId)?.panes?.find((p) => p.id === paneId);
    if (!pane) return;
    setTabs((prev) =>
      prev.flatMap((t) =>
        t.id === splitId
          ? [{ ...t, panes: t.panes!.filter((p) => p.id !== paneId) }, { id: pane.id, serverId: pane.serverId, kind: 'session' as const, reconnectKey: pane.reconnectKey }]
          : [t],
      ),
    );
    setActive(pane.id);
  }

  // A split view with only one terminal left is an ordinary tab again (same terminal, same session).
  useEffect(() => {
    if (!tabs.some((t) => t.kind === 'split' && (t.panes?.length ?? 0) < 2)) return;
    const gone = tabs.find((t) => t.id === active && t.kind === 'split' && (t.panes?.length ?? 0) < 2);
    if (gone) setActive(gone.panes?.[0]?.id ?? HOME);
    setTabs((prev) =>
      prev.flatMap((t) => {
        if (t.kind !== 'split' || (t.panes?.length ?? 0) >= 2) return [t];
        const [last] = t.panes ?? [];
        return last ? [{ id: last.id, serverId: last.serverId, kind: 'session' as const, reconnectKey: last.reconnectKey }] : [];
      }),
    );
  }, [tabs, active]);

  const tabName = (id: string) => {
    const t = tabs.find((x) => x.id === id);
    return !t ? '' : t.kind === 'split' ? 'the split view' : (byId.get(t.serverId)?.name ?? '');
  };

  /** The state of a split view: the worst of its terminals. */
  const splitStatus = (t: Tab): SessionStatus => {
    const all = (t.panes ?? []).map((p) => statuses[p.id] ?? 'connecting');
    return all.includes('error') ? 'error' : all.includes('connecting') ? 'connecting' : all.length > 0 && all.every((s) => s === 'closed') ? 'closed' : 'connected';
  };

  const shiftTab = useCallback((id: string, dir: -1 | 1) => {
    setTabs((prev) => {
      const i = prev.findIndex((t) => t.id === id);
      const j = i + dir;
      if (i < 0 || j < 0 || j >= prev.length) return prev;
      const next = [...prev];
      [next[i], next[j]] = [next[j], next[i]];
      return next;
    });
  }, []);

  const setStatus = useCallback((id: string, s: SessionStatus) => setStatuses((prev) => (prev[id] === s ? prev : { ...prev, [id]: s })), []);

  return { tabs, setTabs, statuses, setStatuses, active, setActive, closeTab, closeTabs, reopenClosed, reconnect, reconnectPanes, cycle, moveTab, shiftTab, setStatus, isTerminalTab, splitPartner, mergeIntoSplit, popOut, tabName, splitStatus };
}

export type Tabs = ReturnType<typeof useTabs>;
