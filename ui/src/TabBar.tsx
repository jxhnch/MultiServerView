import { type PointerEvent, type RefObject } from 'react';
import { HOME, type Section, type Tab } from './appState';
import { ContextMenu, type MenuItem } from './ContextMenu';
import { HostTile } from './HostTile';
import { IconClose, IconCloud, IconDuplicate, IconFolder, IconGrid, IconLock, IconMonitor, IconPlus, IconRefresh, IconServer } from './Icons';
import { shortcut } from './shortcut';
import type { Server, SourceInfo, SourceStatus } from './types';
import type { Tabs } from './useTabs';
import { WindowControls } from './WindowControls';

export interface TabMenu {
  x: number;
  y: number;
  id: string;
}

interface Props {
  tabs: Tabs;
  byId: Map<string, Server>;
  barRef: RefObject<HTMLDivElement>;
  dragTab: string | null;
  startTabDrag: (down: PointerEvent<HTMLElement>, tab: Tab) => void;
  /** Held by the app: the menu hangs over the RDP area, which has to be hidden meanwhile. */
  tabMenu: TabMenu | null;
  setTabMenu: (menu: TabMenu | null) => void;
  duplicate: (id: string) => void;
  sourceInfo: SourceInfo | null;
  sourceStatus: SourceStatus;
  goTo: (s: Section) => void;
  openPalette: () => void;
  lock: () => Promise<void>;
}

export function TabBar({ tabs: { tabs, statuses, active, setActive, closeTab, closeTabs, reconnect, splitStatus }, byId, barRef, dragTab, startTabDrag, tabMenu, setTabMenu, duplicate, sourceInfo, sourceStatus, goTo, openPalette, lock }: Props) {
  const tabMenuItems = (id: string): MenuItem[] => {
    const i = tabs.findIndex((t) => t.id === id);
    return [
      { label: 'Duplicate tab', icon: <IconDuplicate size={14} />, onClick: () => duplicate(id) },
      { label: 'Reconnect', icon: <IconRefresh size={14} />, onClick: () => reconnect(id) },
      { label: 'Close', icon: <IconClose size={14} />, onClick: () => closeTab(id), separator: true },
      { label: 'Close other tabs', onClick: () => closeTabs((t) => t.id === id, id), disabled: tabs.length < 2 },
      { label: 'Close tabs to the right', onClick: () => closeTabs((_t, idx) => idx <= i, id), disabled: i < 0 || i >= tabs.length - 1 },
    ];
  };

  return (
    <div className="tabbar chrome" ref={barRef}>
      <button className={'tab home' + (active === HOME ? ' on' : '')} onClick={() => setActive(HOME)}>
        <IconServer size={16} /> Hosts
      </button>
      {tabs.map((t) => {
        const st = t.kind === 'split' ? splitStatus(t) : t.asleep ? 'closed' : (statuses[t.id] ?? 'connecting');
        if (t.kind === 'split') {
          return (
            <button
              key={t.id}
              className={'tab' + (active === t.id ? ' on' : '') + (dragTab === t.id ? ' dragging' : '')}
              data-tab={t.id}
              data-flip={'t:' + t.id}
              onPointerDown={(e) => startTabDrag(e, t)}
              title="Split view"
              onClick={() => setActive(t.id)}
              onAuxClick={(e) => e.button === 1 && closeTab(t.id)}
              onContextMenu={(e) => {
                e.preventDefault();
                setTabMenu({ x: e.clientX, y: e.clientY, id: t.id });
              }}
            >
              <span className="tile sm neutral">
                <IconGrid size={13} />
              </span>
              <span className="tab-name">Split · {t.panes?.length ?? 0} Hosts</span>
              <span className={`status-dot ${st}`} />
              <span
                className="x"
                role="button"
                aria-label="Close tab"
                onClick={(e) => {
                  e.stopPropagation();
                  closeTab(t.id);
                }}
              >
                <IconClose size={13} />
              </span>
            </button>
          );
        }
        const s = byId.get(t.serverId);
        if (!s) return null;
        return (
          <button
            key={t.id}
            className={'tab' + (active === t.id ? ' on' : '') + (dragTab === t.id ? ' dragging' : '')}
            data-tab={t.id}
            data-flip={'t:' + t.id}
            onPointerDown={(e) => startTabDrag(e, t)}
            title={`${s.name} – ${s.host}` + (t.asleep ? ' (connects when you open it)' : '')}
            onClick={() => setActive(t.id)}
            onAuxClick={(e) => e.button === 1 && closeTab(t.id)}
            onContextMenu={(e) => {
              e.preventDefault();
              setTabMenu({ x: e.clientX, y: e.clientY, id: t.id });
            }}
          >
            <HostTile server={s} size="sm" />
            <span className="tab-name">{s.name}</span>
            {t.kind === 'sftp' && (
              <span className="tab-kind">
                <IconFolder size={11} /> SFTP
              </span>
            )}
            {t.kind === 'screen' && (
              <span className="tab-kind">
                <IconMonitor size={11} /> Screen
              </span>
            )}
            <span className={`status-dot ${st}`} />
            <span
              className="x"
              role="button"
              aria-label="Close tab"
              onClick={(e) => {
                e.stopPropagation();
                closeTab(t.id);
              }}
            >
              <IconClose size={13} />
            </span>
          </button>
        );
      })}
      {tabMenu && <ContextMenu x={tabMenu.x} y={tabMenu.y} items={tabMenuItems(tabMenu.id)} onClose={() => setTabMenu(null)} />}
      <button
        className="tab-add"
        title={`New connection (${shortcut('Ctrl+K', '⌘K')})`}
        onClick={() => openPalette()}
      >
        <IconPlus size={17} />
      </button>
      <span className="grow" />
      <button
        className="bar-btn"
        title={sourceInfo?.configured ? sourceStatus.message || 'Saved' : 'Your vault is stored on this PC only (click to choose where)'}
        onClick={() => goTo('cloud')}
      >
        <IconCloud size={17} />
        <span className={`badge ${!sourceInfo?.configured ? 'off' : sourceStatus.state === 'ready' ? 'ok' : sourceStatus.state === 'pending' ? 'syncing' : 'error'}`} />
      </button>
      <button className="bar-btn" title="Lock vault" onClick={lock}>
        <IconLock size={17} />
      </button>
      <WindowControls />
    </div>
  );
}
