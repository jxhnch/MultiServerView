import { useEffect, useRef, useState, type KeyboardEvent, type MouseEvent, type PointerEvent, type ReactNode, type Ref } from 'react';
import { ContextMenu, type MenuItem } from './ContextMenu';
import { FileIcon } from './FileIcon';
import { IconArrowLeft, IconArrowRight, IconArrowUp, IconCheck, IconChevron, IconFile, IconFolder, IconMore, IconPlus, IconRefresh, IconSearch, IconStar } from './Icons';
import { shortcut } from './shortcut';
import { crumbs, DIFF_LABEL, fmtDate, fmtDateLong, fmtSize, type DiffState, type Side, type SortKey } from './sftpUtil';
import type { PaneModel } from './useSftpPane';
import type { FileEntry } from './types';

export interface PaneAction {
  label: string;
  hint: string;
  icon: ReactNode;
  onClick: () => void;
  primary?: boolean;
  danger?: boolean;
  disabled?: boolean;
}

export interface PaneProps {
  model: PaneModel;
  /** Which of the two panes this is (model.side says whether its files are on this PC or on a server). */
  place: Side;
  icon: ReactNode;
  title: ReactNode;
  paneRef: Ref<HTMLElement>;
  diff: Map<string, DiffState> | null;
  bookmarks: string[];
  enabled: boolean;
  /** What a drop would do right now; folder = into this folder instead of the open one. */
  drop: { label: string; folder: string | null } | null;
  /** Shown while nothing is selected. */
  dropHint: string;
  /** For the selected files. */
  actions: PaneAction[];
  /** Navigates and reports problems to the user. */
  go: (path: string) => void;
  onToggleBookmark: () => void;
  onNewFile: () => void;
  onNewFolder: () => void;
  onSelectAll: () => void;
  onSelectMask: () => void;
  onActivate: (e: FileEntry) => void;
  onContext: (at: { x: number; y: number }, entry: FileEntry | null) => void;
  onKeyDown: (e: KeyboardEvent) => void;
  onPress: (entry: FileEntry, e: PointerEvent<HTMLElement>) => void;
  onFocusPane: () => void;
}

const COLUMNS: { key: SortKey; label: string; cls: string; remoteOnly?: boolean }[] = [
  { key: 'name', label: 'Name', cls: 'c-name' },
  { key: 'size', label: 'Size', cls: 'c-size' },
  { key: 'date', label: 'Modified', cls: 'c-date' },
  { key: 'mode', label: 'Permissions', cls: 'c-mode', remoteOnly: true },
];

export function SftpPane(p: PaneProps) {
  const { model, drop } = p;
  const { data, view, sel, cursor } = model;
  const side = model.side;
  const [editing, setEditing] = useState<string | null>(null);
  const [menu, setMenu] = useState<null | { x: number; y: number; kind: 'new' | 'bookmarks' | 'view' }>(null);
  const listRef = useRef<HTMLDivElement>(null);
  const lastAnchor = useRef<string | null>(null);

  // keep the cursor row visible while moving with the arrow keys
  useEffect(() => {
    if (!cursor || !listRef.current) return;
    const row = [...listRef.current.querySelectorAll<HTMLElement>('[data-path]')].find((r) => r.dataset.path === cursor);
    row?.scrollIntoView({ block: 'nearest' });
  }, [cursor]);

  const click = (entry: FileEntry, e: MouseEvent) => {
    const next = new Set(e.ctrlKey || e.metaKey ? sel : []);
    if (e.shiftKey && lastAnchor.current) {
      const a = view.findIndex((x) => x.path === lastAnchor.current);
      const b = view.findIndex((x) => x.path === entry.path);
      if (a >= 0 && b >= 0) view.slice(Math.min(a, b), Math.max(a, b) + 1).forEach((x) => next.add(x.path));
    } else if ((e.ctrlKey || e.metaKey) && sel.has(entry.path)) next.delete(entry.path);
    else next.add(entry.path);
    model.setSel(next);
    model.setCursor(entry.path);
    if (!e.shiftKey) lastAnchor.current = entry.path;
  };

  const onKey = (e: KeyboardEvent) => {
    if ((e.target as HTMLElement).tagName === 'INPUT') return;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.key === 'Home' || e.key === 'End') {
      e.preventDefault();
      if (view.length === 0) return;
      const at = view.findIndex((x) => x.path === cursor);
      const next = e.key === 'Home' ? 0 : e.key === 'End' ? view.length - 1 : Math.max(0, Math.min(view.length - 1, (at < 0 ? (e.key === 'ArrowDown' ? -1 : view.length) : at) + (e.key === 'ArrowDown' ? 1 : -1)));
      const target = view[next];
      if (e.shiftKey && lastAnchor.current) {
        const a = view.findIndex((x) => x.path === lastAnchor.current);
        model.setSel(new Set(view.slice(Math.min(a, next), Math.max(a, next) + 1).map((x) => x.path)));
      } else {
        model.setSel(new Set([target.path]));
        lastAnchor.current = target.path;
      }
      model.setCursor(target.path);
      return;
    }
    if (e.key === ' ') {
      e.preventDefault();
      const entry = view.find((x) => x.path === cursor);
      if (entry) {
        const next = new Set(sel);
        if (next.has(entry.path)) next.delete(entry.path);
        else next.add(entry.path);
        model.setSel(next);
      }
      return;
    }
    p.onKeyDown(e);
  };

  const openMenu = (kind: 'new' | 'bookmarks' | 'view', e: MouseEvent) => {
    const r = (e.currentTarget as HTMLElement).getBoundingClientRect();
    setMenu({ x: r.left, y: r.bottom + 4, kind });
  };

  const menuItems = (): MenuItem[] => {
    if (menu?.kind === 'new')
      return [
        { label: 'New folder…', icon: <IconFolder size={14} />, hint: 'F7', onClick: p.onNewFolder },
        { label: 'New file…', icon: <IconFile size={14} />, onClick: p.onNewFile },
      ];
    if (menu?.kind === 'view')
      return [
        { label: 'Show hidden files', icon: model.showHidden ? <IconCheck size={14} /> : undefined, hint: shortcut('Ctrl+H', '⌘H'), onClick: () => model.setShowHidden(!model.showHidden) },
        { label: 'Select all', hint: shortcut('Ctrl+A', '⌘A'), separator: true, onClick: p.onSelectAll },
        { label: 'Select by mask…', hint: '+', onClick: p.onSelectMask },
      ];
    return [
      { label: bookmarked ? 'Remove bookmark' : 'Bookmark this folder', icon: <IconStar size={14} filled={bookmarked} />, disabled: !data || data.path === '', onClick: p.onToggleBookmark },
      ...p.bookmarks.map((b, i) => ({ label: b, icon: <IconFolder size={14} />, separator: i === 0, onClick: () => p.go(b) })),
    ];
  };

  const atRoot = !data || (data.parent === '' && data.path === '');
  const bookmarked = !!data && p.bookmarks.includes(data.path);
  const totalSelected = model.selected().reduce((a, e) => a + (e.isDir ? 0 : e.size), 0);

  const canCreate = !!data && !(side === 'local' && data.path === '');

  return (
    <section
      ref={p.paneRef}
      data-side={p.place}
      className={'sftp-pane' + (drop && !drop.folder ? ' drop' : '')}
      tabIndex={0}
      onFocus={p.onFocusPane}
      onMouseDown={p.onFocusPane}
      onKeyDown={onKey}
    >
      <header>
        <span className="sftp-place">{p.icon}</span>
        {p.title}
        <span className="grow" />
        <label className="filter-input">
          <IconSearch size={14} />
          <input placeholder="Filter" title="Part of a name, or a mask like *.log" value={model.filter} onChange={(e) => model.setFilter(e.target.value)} onKeyDown={(e) => e.key === 'Escape' && model.setFilter('')} />
        </label>
        <button className="ghost" title="New folder or file" disabled={!canCreate} onClick={(e) => openMenu('new', e)}>
          <IconPlus size={15} /> New
        </button>
        <button className="ghost icon-only" title="View and selection" aria-label="View and selection" onClick={(e) => openMenu('view', e)}>
          <IconMore size={16} />
        </button>
      </header>

      <div className="addr-row">
        <button className="ghost icon-only" title="Back (Alt+Left)" aria-label="Back" disabled={!model.canBack || !p.enabled} onClick={() => void model.back().catch(() => undefined)}>
          <IconArrowLeft size={16} />
        </button>
        <button className="ghost icon-only" title="Forward (Alt+Right)" aria-label="Forward" disabled={!model.canForward || !p.enabled} onClick={() => void model.forward().catch(() => undefined)}>
          <IconArrowRight size={16} />
        </button>
        <button className="ghost icon-only" title="Up one folder (Backspace)" aria-label="Up one folder" disabled={atRoot || !p.enabled} onClick={() => data && p.go(data.parent)}>
          <IconArrowUp size={16} />
        </button>
        <div className="addr-box">
          {editing !== null ? (
            <input
              className="addr-input mono"
              autoFocus
              value={editing}
              onChange={(e) => setEditing(e.target.value)}
              onFocus={(e) => e.currentTarget.select()}
              onBlur={() => setEditing(null)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  const v = editing.trim();
                  setEditing(null);
                  if (v) p.go(v);
                }
                if (e.key === 'Escape') setEditing(null);
              }}
            />
          ) : (
            <nav className="crumbs" title="Click the empty space to type a path" onClick={(e) => e.target === e.currentTarget && data && setEditing(data.path)}>
              {data &&
                crumbs(data.path, side).map((c, i, arr) => (
                  <span key={c.path + i}>
                    <button
                      className={'crumb' + (i === arr.length - 1 ? ' here' : '') + (drop?.folder === c.path ? ' drop-folder' : '')}
                      data-folder={i < arr.length - 1 && !(side === 'local' && c.path === '') ? c.path : undefined}
                      onClick={() => p.go(c.path)}
                    >
                      {c.label}
                    </button>
                    {i < arr.length - 1 && <IconChevron size={11} className="sep" />}
                  </span>
                ))}
            </nav>
          )}
          <button className={'ghost icon-only' + (bookmarked ? ' on' : '')} title="Bookmarks" aria-label="Bookmarks" onClick={(e) => openMenu('bookmarks', e)}>
            <IconStar size={15} filled={bookmarked} />
          </button>
          <button className="ghost icon-only" title={`Refresh (${shortcut('Ctrl+R', '⌘R')})`} aria-label="Refresh" disabled={!p.enabled} onClick={() => void model.reload().catch(() => undefined)}>
            <IconRefresh size={15} />
          </button>
        </div>
      </div>

      <div
        className="file-list"
        ref={listRef}
        onContextMenu={(e) => {
          if (e.target === e.currentTarget) {
            e.preventDefault();
            p.onContext({ x: e.clientX, y: e.clientY }, null);
          }
        }}
        onClick={(e) => {
          if (e.target === e.currentTarget) model.setSel(new Set());
        }}
      >
        <div className="file-head">
          {COLUMNS.filter((c) => !c.remoteOnly || side === 'remote').map((c) => (
            <button key={c.key} className={c.cls + ' head-btn' + (model.sort.key === c.key ? ' sorted' : '')} onClick={() => model.toggleSort(c.key)}>
              {c.label}
              {model.sort.key === c.key && <span className="sort-arrow">{model.sort.asc ? '▲' : '▼'}</span>}
            </button>
          ))}
        </div>
        {!data && <div className="file-empty muted">{p.enabled ? 'Loading…' : 'Connecting…'}</div>}
        {data && view.length === 0 && (
          <div className="file-empty muted">
            <IconFolder size={34} />
            {model.filter ? 'Nothing matches the filter.' : 'This folder is empty.'}
          </div>
        )}
        {view.map((en) => {
          const d = p.diff?.get(en.path);
          return (
            <div
              key={en.path}
              data-path={en.path}
              data-folder={en.isDir ? en.path : undefined}
              className={'file-row' + (sel.has(en.path) ? ' sel' : '') + (cursor === en.path ? ' cur' : '') + (drop?.folder === en.path ? ' drop-folder' : '') + (d && d !== 'same' ? ' diff-' + d : '')}
              onPointerDown={(e) => p.onPress(en, e)}
              onClick={(e) => click(en, e)}
              onDoubleClick={() => p.onActivate(en)}
              onContextMenu={(e) => {
                e.preventDefault();
                if (!sel.has(en.path)) {
                  model.setSel(new Set([en.path]));
                  model.setCursor(en.path);
                }
                p.onContext({ x: e.clientX, y: e.clientY }, en);
              }}
            >
              <span className="c-name">
                <FileIcon entry={en} />
                <span className="f-name">{en.name}</span>
                {en.isLink && <span className="link-mark" title="Symbolic link">↪</span>}
                {d && d !== 'same' && <span className={'diff-tag ' + d}>{DIFF_LABEL[d]}</span>}
              </span>
              <span className="c-size muted">{en.isDir ? '' : fmtSize(en.size)}</span>
              <span className="c-date muted" title={fmtDateLong(en.modified)}>{fmtDate(en.modified)}</span>
              {side === 'remote' && <span className="c-mode muted mono">{en.mode}</span>}
            </div>
          );
        })}
      </div>

      {drop && <div className="drop-note">{drop.label}</div>}

      <footer>
        {sel.size > 0 ? (
          <>
            <span className="sel-count">
              {sel.size} selected
              {totalSelected > 0 && <span className="muted"> · {fmtSize(totalSelected)}</span>}
            </span>
            <span className="grow" />
            {p.actions.map((a) => (
              <button key={a.label} className={a.primary ? 'primary' : 'ghost' + (a.danger ? ' danger' : '')} title={`${a.label} (${a.hint})`} aria-label={a.label} disabled={a.disabled} onClick={a.onClick}>
                {a.icon} <span className={a.primary ? '' : 'act-label'}>{a.label}</span>
              </button>
            ))}
            <button
              className="ghost icon-only"
              title="More actions"
              aria-label="More actions"
              onClick={(e) => {
                const r = e.currentTarget.getBoundingClientRect();
                const first = model.selected()[0];
                if (first) p.onContext({ x: r.left, y: r.top }, first);
              }}
            >
              <IconMore size={16} />
            </button>
          </>
        ) : (
          <>
            <span className="muted">{data ? `${view.length}${view.length !== data.entries.length ? ` of ${data.entries.length}` : ''} ${data.entries.length === 1 ? 'item' : 'items'}` : ''}</span>
            <span className="grow" />
            <span className="muted drop-hint">{p.dropHint}</span>
          </>
        )}
      </footer>

      {menu && <ContextMenu x={menu.x} y={menu.y} items={menuItems()} onClose={() => setMenu(null)} />}
    </section>
  );
}
