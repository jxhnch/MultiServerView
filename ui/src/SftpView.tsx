import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
import { api, getPlatform, onEvent } from './bridge';
import { askConfirm } from './Confirm';
import { ContextMenu, type MenuItem } from './ContextMenu';
import {
  IconArrowLeft, IconArrowRight, IconChevron, IconClose, IconCompare, IconCopy, IconDownload, IconEdit, IconFile, IconFolder, IconMonitor, IconPlus, IconRefresh, IconText, IconTrash, IconUpload,
} from './Icons';
import { PasswordPrompt, isAuthError, type Credentials } from './PasswordPrompt';
import { PromptDialog } from './Prompt';
import { RemoteEditor } from './RemoteEditor';
import { OverwriteDialog, PropertiesDialog, type OverwriteChoice } from './SftpDialogs';
import { SftpPane, type PaneAction } from './SftpPane';
import { baseName, compareEntry, fmtSize, fmtSpeed, joinPath, loadBookmarks, matchesMask, saveBookmarks, type DiffState, type Side } from './sftpUtil';
import { FILE_MANAGER, THIS_PC, TRASH } from './platform';
import type { BrowseResult, FileEntry, Server, SessionStatus } from './types';
import { HostTile } from './HostTile';
import { shortcut } from './shortcut';
import { useFileDrag, type DropTarget } from './useFileDrag';
import { useSftpPane } from './useSftpPane';

interface Transfer {
  id: string;
  name: string;
  /** out = dragged into another program */
  direction: 'up' | 'down' | 'out';
  move: boolean;
  done: number;
  total: number;
  started: number;
  state: 'running' | 'done' | 'error' | 'cancelled';
  message?: string;
}

type PromptKind = 'mkdir' | 'newfile' | 'rename' | 'mask' | 'unmask';

export function SftpView({
  tabId,
  server,
  active,
  reconnectKey,
  onStatus,
  onReconnect,
  onEdit,
  servers,
}: {
  /** All saved hosts: the left side can show another SSH host instead of this PC. */
  servers: Server[];
  tabId: string;
  server: Server;
  active: boolean;
  reconnectKey: number;
  onStatus: (tabId: string, status: SessionStatus) => void;
  onReconnect: () => void;
  onEdit: () => void;
}) {
  const [status, setStatusState] = useState<SessionStatus>('connecting');
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const credRef = useRef<Credentials | undefined>(undefined);
  const [retry, setRetry] = useState(0);
  const [authPrompt, setAuthPrompt] = useState(false);
  const [editing, setEditing] = useState<{ entry: FileEntry; sessionId: string } | null>(null);
  const [transfers, setTransfers] = useState<Transfer[]>([]);
  const [prompt, setPrompt] = useState<null | { kind: PromptKind; side: Side; entry?: FileEntry }>(null);
  const [focusSide, setFocusSide] = useState<Side>('remote');
  const [compare, setCompare] = useState(false);
  const [ctx, setCtx] = useState<null | { x: number; y: number; side: Side; entry: FileEntry | null }>(null);
  const [props, setProps] = useState<null | { side: Side; entries: FileEntry[] }>(null);
  const [overwrite, setOverwrite] = useState<null | { names: string[]; resolve: (c: OverwriteChoice) => void }>(null);
  const handedOver = useRef(new Map<string, string>());
  const paneEls = { local: useRef<HTMLElement>(null), remote: useRef<HTMLElement>(null) };
  const noticeTimer = useRef<number | undefined>(undefined);

  // The left side shows this PC, or a second server with its own connection.
  const [leftId, setLeftId] = useState('');
  const leftHost = leftId ? (servers.find((x) => x.id === leftId) ?? null) : null;
  const [leftReady, setLeftReady] = useState(false);
  const [leftRetry, setLeftRetry] = useState(0);
  // Every choice gets its own connection id: a slow, older connection can never end up behind the name of another server.
  const leftSid = `${tabId}:left:${leftId}:${leftRetry}:${reconnectKey}`;
  const [leftAuth, setLeftAuth] = useState(false);
  const leftCred = useRef<Credentials | undefined>(undefined);
  const isPc = (side: Side) => side === 'local' && !leftHost;
  /** What a side behaves like: files of this PC, or files on a server. */
  const kind = (side: Side): Side => (isPc(side) ? 'local' : 'remote');
  const sid = (side: Side) => (side === 'local' ? leftSid : tabId);
  const sideName = (side: Side) => (side === 'remote' ? server.name : (leftHost?.name ?? THIS_PC));

  const loadLocal = useCallback(
    (path: string): Promise<BrowseResult> => (leftId ? api.sftpList(leftSid, path) : path === '' ? api.localRoots() : api.localBrowse(path)),
    [leftId, leftSid],
  );
  const loadRemote = useCallback((path: string): Promise<BrowseResult> => api.sftpList(tabId, path), [tabId]);
  const local = useSftpPane('local', loadLocal);
  const remote = useSftpPane('remote', loadRemote);
  const pane = (side: Side) => (side === 'local' ? local : remote);
  // Where each side was: a reconnect opens the same folders again instead of the home folder
  const lastRemote = useRef('');
  const lastLeft = useRef<{ id: string; path: string }>({ id: '', path: '' });
  if (remote.data?.path) lastRemote.current = remote.data.path;
  if (local.data?.path !== undefined && local.data.path !== '') lastLeft.current = { id: leftId, path: local.data.path };
  const [canDragOut, setCanDragOut] = useState(false);
  useEffect(() => {
    void getPlatform().then((p) => setCanDragOut(p.dragFiles));
  }, []);

  const bmKey = (side: Side) => `msv-sftp-bm-${side === 'remote' ? server.id : leftId || 'local'}`;
  const [bookmarks, setBookmarks] = useState<Record<Side, string[]>>(() => ({ local: loadBookmarks('msv-sftp-bm-local'), remote: loadBookmarks(`msv-sftp-bm-${server.id}`) }));

  const setStatus = useCallback(
    (s: SessionStatus) => {
      setStatusState(s);
      onStatus(tabId, s);
    },
    [onStatus, tabId],
  );

  const flash = useCallback((msg: string) => {
    setNotice(msg);
    window.clearTimeout(noticeTimer.current);
    noticeTimer.current = window.setTimeout(() => setNotice(''), 4000);
  }, []);

  const fail = (e: unknown) => setError((e as Error).message);

  // Connect
  useEffect(() => {
    let cancelled = false;
    setStatus('connecting');
    setError('');
    const cred = credRef.current;
    credRef.current = undefined;
    api
      .sftpOpen(tabId, server.id, cred)
      .then(async ({ home }) => {
        if (cancelled) return;
        setStatus('connected');
        const last = lastRemote.current;
        if (last && last !== home) {
          try {
            await remote.navigate(last);
            return;
          } catch {
            /* the folder is gone (or not allowed any more): start at home */
          }
        }
        await remote.navigate(home);
      })
      .catch((e: Error) => {
        if (cancelled) return;
        setStatus('error');
        setError(e.message);
        if (isAuthError(e.message)) setAuthPrompt(true);
      });
    return () => {
      cancelled = true;
      void api.sftpClose(tabId).catch(() => undefined);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tabId, reconnectKey, retry]);

  // Left pane: this PC (start in the home folder), or the connection to the second server
  useEffect(() => {
    let cancelled = false;
    local.reset();
    setLeftAuth(false);
    setBookmarks((prev) => ({ ...prev, local: loadBookmarks(`msv-sftp-bm-${leftId || 'local'}`) }));
    const before = lastLeft.current.id === leftId ? lastLeft.current.path : '';
    if (!leftId) {
      setLeftReady(true);
      void api
        .localBrowse(before)
        .catch(() => api.localBrowse(''))
        .then((r) => !cancelled && local.show(r))
        .catch(() => undefined);
      return () => {
        cancelled = true;
      };
    }
    setLeftReady(false);
    const cred = leftCred.current;
    leftCred.current = undefined;
    api
      .sftpOpen(leftSid, leftId, cred)
      .then(async ({ home }) => {
        // switched away while it was still connecting: do not keep the connection
        if (cancelled) return void api.sftpClose(leftSid).catch(() => undefined);
        const listing = before ? await api.sftpList(leftSid, before).catch(() => api.sftpList(leftSid, home)) : await api.sftpList(leftSid, home);
        if (cancelled) return;
        local.show(listing);
        setLeftReady(true);
        setError('');
      })
      .catch((e: Error) => {
        if (cancelled) return;
        setError(`${servers.find((x) => x.id === leftId)?.name ?? 'Left side'}: ${e.message}`);
        if (isAuthError(e.message)) setLeftAuth(true);
      });
    return () => {
      cancelled = true;
      void api.sftpClose(leftSid).catch(() => undefined);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [leftId, leftRetry, reconnectKey]);

  // Progress of transfers and saves of files opened with a local program
  useEffect(
    () =>
      onEvent((e) => {
        if (e.event === 'sftp.handover' && handedOver.current.has(e.transferId)) {
          const { transferId: id, state, error } = e;
          if (state === 'running')
            setTransfers((prev) => [{ id, name: handedOver.current.get(id)!, direction: 'out' as const, move: false, done: 0, total: 0, started: Date.now(), state }, ...prev.filter((t) => t.id !== id)].slice(0, 8));
          else setTransfers((prev) => prev.map((t) => (t.id === id ? { ...t, state: error === 'Cancelled.' ? 'cancelled' : state, message: error ?? undefined } : t)));
        }
        if (e.event === 'sftp.progress')
          setTransfers((prev) => prev.map((t) => (t.id === e.transferId ? { ...t, done: e.done, total: e.total } : t)));
        if (e.event === 'sftp.externalSaved' && (e.sessionId === tabId || e.sessionId.startsWith(`${tabId}:left`))) {
          if (e.error) setError(`Could not upload "${e.name}": ${e.error}`);
          else flash(`"${e.name}" was saved to the server.`);
        }
      }),
    [tabId, flash],
  );

  const connected = status === 'connected';
  const canTransfer = connected && leftReady;
  const ready = (side: Side) => (side === 'local' ? leftReady : connected);

  // the keyboard works in the pane that had the focus last
  useEffect(() => {
    if (active && connected) paneEls[focusSide].current?.focus();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [active, connected]);

  const other = (side: Side): Side => (side === 'local' ? 'remote' : 'local');

  // ------------------------------------------------------------------ Navigation and selection
  const go = (side: Side, path: string) => {
    pane(side)
      .navigate(path)
      .then(() => setError(''))
      .catch(fail);
  };

  const reload = async (side: Side) => {
    try {
      await pane(side).reload();
    } catch (e) {
      fail(e);
    }
  };

  const toggleBookmark = (side: Side) => {
    const path = pane(side).data?.path;
    if (!path) return;
    setBookmarks((prev) => {
      const list = prev[side].includes(path) ? prev[side].filter((b) => b !== path) : [...prev[side], path];
      saveBookmarks(bmKey(side), list);
      return { ...prev, [side]: list };
    });
  };

  const activate = (side: Side, entry: FileEntry) => {
    if (entry.isDir) return go(side, entry.path);
    if (isPc(side)) void api.localOpen(entry.path).catch(fail);
    else if (side === 'local' ? leftReady : connected) void api.sftpOpenExternal(sid(side), entry.path).then(() => flash(`Opened "${entry.name}". Saving it in your program uploads it again.`)).catch(fail);
  };

  const selectWhere = (side: Side, test: (e: FileEntry) => boolean, add = false) => {
    const m = pane(side);
    const next = new Set(add ? m.sel : []);
    for (const e of m.view) if (test(e)) next.add(e.path);
    m.setSel(next);
  };

  // ------------------------------------------------------------------ Compare folders
  const diffs = useMemo(() => {
    if (!compare || !local.data || !remote.data) return { local: null, remote: null };
    const build = (mine: FileEntry[], theirs: FileEntry[]) => {
      const map = new Map(theirs.map((e) => [e.name, e]));
      return new Map<string, DiffState>(mine.map((e) => [e.path, compareEntry(e, map)]));
    };
    return { local: build(local.data.entries, remote.data.entries), remote: build(remote.data.entries, local.data.entries) };
  }, [compare, local.data, remote.data]);

  // ------------------------------------------------------------------ Transfers
  const askOverwrite = (names: string[]) => new Promise<OverwriteChoice>((resolve) => setOverwrite({ names, resolve }));

  /** from null = files dropped from another program. dir = another folder than the open one. */
  async function transferEntries(from: Side | null, entries: FileEntry[], move: boolean, to: Side = other(from ?? 'local'), dir?: string) {
    if (entries.length === 0 || !(from ? canTransfer : ready(to))) return;
    let target = pane(to).data;
    if (dir !== undefined && dir !== target?.path) {
      try {
        target = await (isPc(to) ? api.localBrowse(dir) : api.sftpList(sid(to), dir));
      } catch (e) {
        return fail(e);
      }
    }
    if (!target || (isPc(to) && target.path === '')) {
      setError('Open a folder on the other side first.');
      return;
    }

    const existing = new Map(target.entries.map((e) => [e.name, e]));
    let list = entries;
    const clash = entries.filter((e) => existing.has(e.name));
    if (clash.length > 0) {
      const choice = await askOverwrite(clash.map((c) => c.name));
      if (choice === 'cancel') return;
      if (choice === 'skip') list = entries.filter((e) => !existing.has(e.name));
      if (choice === 'newer')
        list = entries.filter((e) => {
          const o = existing.get(e.name);
          return !o || e.isDir || new Date(e.modified).getTime() > new Date(o.modified).getTime() + 2000;
        });
    }
    if (list.length === 0) {
      flash('Nothing to transfer.');
      return;
    }

    const id = crypto.randomUUID();
    const label = list.length === 1 ? list[0].name : `${list.length} items`;
    const direction: Transfer['direction'] = to === 'remote' ? 'up' : 'down'; // towards the right = "up", towards the left = "down"
    setTransfers((prev) => [{ id, name: label, direction, move, done: 0, total: 0, started: Date.now(), state: 'running' as const }, ...prev].slice(0, 8));
    try {
      const paths = list.map((x) => x.path);
      let skipped = 0;
      if (!from) await api.sftpUpload(sid(to), id, paths, target.path);
      else if (leftHost) skipped = (await api.sftpCopyBetween(tabId, id, sid(from), sid(to), paths, target.path))?.skipped ?? 0;
      else if (direction === 'up') await api.sftpUpload(tabId, id, paths, target.path);
      else skipped = (await api.sftpDownload(tabId, id, paths, target.path))?.skipped ?? 0;
      const left = `${skipped} link${skipped === 1 ? ' was' : 's were'} not copied`;
      // A "move" must never delete something that did not arrive.
      if (move && skipped > 0) setError(`Copied, but the original was kept: ${left}.`);
      else if (skipped > 0) flash(`Copied. ${left}.`);
      if (from && move && skipped === 0) {
        if (isPc(from)) await api.localDelete(paths);
        else for (const it of list) await api.sftpDelete(sid(from), it.path);
      }
      setTransfers((prev) => prev.map((t) => (t.id === id ? { ...t, state: 'done', done: t.total } : t)));
    } catch (e) {
      const msg = (e as Error).message;
      setTransfers((prev) => prev.map((t) => (t.id === id ? { ...t, state: msg === 'Cancelled.' ? 'cancelled' : 'error', message: msg } : t)));
    }
    await Promise.all([reload('remote'), reload('local')]);
  }

  /** Move inside one pane (drag onto a folder). */
  async function moveInto(side: Side, entries: FileEntry[], folder: string) {
    const moving = entries.filter((e) => e.path !== folder);
    const name = baseName(folder) || folder;
    if (moving.length === 0) return;
    try {
      const names = new Set((await (isPc(side) ? api.localBrowse(folder) : api.sftpList(sid(side), folder))).entries.map((e) => e.name));
      const clash = moving.filter((m) => names.has(m.name));
      if (clash.length > 0) {
        setError(`"${clash[0].name}" already exists in "${name}". Nothing was moved.`);
        return;
      }
      for (const e of moving) {
        const to = joinPath(folder, e.name, kind(side));
        if (isPc(side)) await api.localRename(e.path, to);
        else await api.sftpRename(sid(side), e.path, to);
      }
      flash(`Moved ${moving.length === 1 ? `"${moving[0].name}"` : `${moving.length} items`} to "${name}".`);
    } catch (e) {
      fail(e);
    }
    await reload(side);
  }

  async function deleteEntries(side: Side, items: FileEntry[]) {
    if (items.length === 0) return;
    const what = items.length === 1 ? `"${items[0].name}"` : `${items.length} items`;
    const hasDir = items.some((i) => i.isDir);
    const ok =
      !isPc(side)
        ? await askConfirm(`Permanently delete ${what} from ${sideName(side)}?${hasDir ? '\nFolders are deleted with their contents.' : ''}`, { title: 'Delete from server', confirmLabel: 'Delete', danger: true })
        : await askConfirm(`Move ${what} to the ${TRASH}?`, { title: `Delete on ${THIS_PC.replace('This', 'this')}`, confirmLabel: `Move to ${TRASH}`, danger: true });
    if (!ok) return;
    try {
      if (isPc(side)) await api.localDelete(items.map((i) => i.path));
      else for (const it of items) await api.sftpDelete(sid(side), it.path);
    } catch (e) {
      fail(e);
    }
    await reload(side);
  }

  async function submitPrompt(value: string) {
    const p = prompt;
    setPrompt(null);
    if (!p) return;
    const m = pane(p.side);
    const dir = m.data?.path ?? '';
    try {
      if (p.kind === 'mask' || p.kind === 'unmask') {
        const test = (e: FileEntry) => matchesMask(e.name, value);
        if (p.kind === 'mask') selectWhere(p.side, test, true);
        else {
          const next = new Set(m.sel);
          for (const e of m.view) if (test(e)) next.delete(e.path);
          m.setSel(next);
        }
        return;
      }
      const target = joinPath(dir, value, kind(p.side));
      if (p.kind === 'mkdir') {
        if (isPc(p.side)) await api.localMkdir(target);
        else await api.sftpMkdir(sid(p.side), target);
      } else if (p.kind === 'newfile') {
        if (isPc(p.side)) await api.localCreateFile(target);
        else await api.sftpCreateFile(sid(p.side), target);
      } else if (p.entry) {
        if (isPc(p.side)) await api.localRename(p.entry.path, target);
        else await api.sftpRename(sid(p.side), p.entry.path, target);
      }
      await reload(p.side);
    } catch (e) {
      fail(e);
    }
  }

  const copyPath = (path: string) => void navigator.clipboard.writeText(path).then(() => flash('Path copied.')).catch(() => setError('Copying is not allowed here.'));

  // ------------------------------------------------------------------ Drag & drop
  const describeDrop = (from: Side | null, items: FileEntry[], { side, folder }: DropTarget): string | null => {
    const here = pane(side).data?.path;
    if (!here || !ready(side)) return null;
    if (from === side) {
      const inside = (e: FileEntry) => folder === e.path || folder?.startsWith(joinPath(e.path, '', kind(side)));
      return folder && folder !== here && !items.some(inside) ? `Move to ${baseName(folder) || folder}` : null;
    }
    if (from ? !canTransfer : isPc(side)) return null;
    const verb = from && leftHost ? 'Copy' : isPc(side) ? 'Download' : 'Upload';
    return `${verb} to ${folder ? baseName(folder) || folder : here}`;
  };

  const drag = useFileDrag({
    describe: describeDrop,
    drop: (from, items, { side, folder }) => {
      if (from !== side) void transferEntries(from, items, false, side, folder ?? undefined);
      else if (folder) void moveInto(side, items, folder);
    },
    dropFiles: (paths, { side, folder }) => {
      api
        .localEntries(paths)
        .then((items) => transferEntries(null, items, false, side, folder ?? undefined))
        .catch(fail);
    },
    dragOut: canDragOut
      ? (from, items, transferId) => {
          handedOver.current.set(transferId, items.length === 1 ? items[0].name : `${items.length} items`);
          return api.sftpDragOut({ sessionId: sid(from), transferId, local: isPc(from), items: items.map((e) => ({ path: e.path, isDir: e.isDir })) });
        }
      : null,
    fail,
  });

  const onPress = (side: Side, entry: FileEntry, e: PointerEvent<HTMLElement>) => {
    const m = pane(side);
    if (!m.data?.path || e.shiftKey || e.ctrlKey || e.metaKey) return;
    const chosen = m.sel.has(entry.path);
    drag.start(e, side, chosen ? m.selected() : [entry], () => {
      if (!chosen) m.setSel(new Set([entry.path]));
      m.setCursor(entry.path);
    });
  };

  // ------------------------------------------------------------------ Keyboard (like WinSCP)
  const startRename = (side: Side) => {
    const one = pane(side).selected();
    if (one.length === 1) setPrompt({ kind: 'rename', side, entry: one[0] });
  };

  const onPaneKey = (side: Side, e: KeyboardEvent) => {
    const m = pane(side);
    const sel = m.selected();
    const focused = m.view.find((x) => x.path === m.cursor) ?? sel[0];
    const ctrl = e.ctrlKey || e.metaKey;

    if (e.altKey && e.key === 'ArrowLeft') return void m.back().catch(fail);
    if (e.altKey && e.key === 'ArrowRight') return void m.forward().catch(fail);
    if (e.altKey && e.key === 'Enter') {
      if (sel.length > 0) setProps({ side, entries: sel });
      return;
    }
    if (ctrl) {
      if (e.key === 'a' || e.key === 'A') {
        e.preventDefault();
        return selectWhere(side, () => true);
      }
      if (e.key === 'r' || e.key === 'R') {
        e.preventDefault();
        return void reload(side);
      }
      if (e.key === 'h' || e.key === 'H') {
        e.preventDefault();
        return m.setShowHidden(!m.showHidden);
      }
      return;
    }

    switch (e.key) {
      case 'Enter':
        if (focused) activate(side, focused);
        break;
      case 'Backspace':
        if (m.data && m.data.parent !== m.data.path) go(side, m.data.parent);
        break;
      case 'Delete':
      case 'F8':
        e.preventDefault();
        void deleteEntries(side, sel);
        break;
      case 'F2':
        e.preventDefault();
        startRename(side);
        break;
      case 'F4':
        e.preventDefault();
        if (sel.length === 1 && !sel[0].isDir) {
          if (isPc(side)) void api.localOpen(sel[0].path).catch(fail);
          else setEditing({ entry: sel[0], sessionId: sid(side) });
        }
        break;
      case 'F5':
        e.preventDefault();
        void transferEntries(side, sel, false);
        break;
      case 'F6':
        e.preventDefault();
        void transferEntries(side, sel, true);
        break;
      case 'F7':
        e.preventDefault();
        setPrompt({ kind: 'mkdir', side });
        break;
      case 'Tab':
        e.preventDefault();
        paneEls[other(side)].current?.focus();
        break;
      case 'Escape':
        m.setSel(new Set());
        break;
      case '*': {
        const next = new Set(m.view.filter((x) => !m.sel.has(x.path)).map((x) => x.path));
        m.setSel(next);
        break;
      }
      case '+':
        setPrompt({ kind: 'mask', side });
        break;
      case '-':
        setPrompt({ kind: 'unmask', side });
        break;
      default:
    }
  };

  // ------------------------------------------------------------------ Context menu
  const contextItems = (): MenuItem[] => {
    if (!ctx) return [];
    const { side, entry } = ctx;
    const m = pane(side);
    const to = other(side);
    const targets = entry ? (m.sel.has(entry.path) ? m.selected() : [entry]) : [];
    const one = targets.length === 1 ? targets[0] : null;
    const moveWord = leftHost ? `Copy to ${sideName(to)}` : side === 'local' ? 'Upload' : 'Download';
    const moveAway = leftHost ? `Move to ${sideName(to)}` : `${moveWord} and delete here`;
    const items: MenuItem[] = [];

    if (entry) {
      items.push({ label: entry.isDir && one ? 'Open folder' : 'Open', icon: <IconFolder size={14} />, disabled: !one, onClick: () => one && activate(side, one) });
      if (!isPc(side)) items.push({ label: 'Edit here', hint: 'F4', icon: <IconText size={14} />, disabled: !one || one.isDir, onClick: () => one && setEditing({ entry: one, sessionId: sid(side) }) });
      if (isPc(side)) items.push({ label: `Show in ${FILE_MANAGER}`, icon: <IconFolder size={14} />, disabled: !one, onClick: () => one && void api.localReveal(one.path).catch(fail) });
      items.push({ label: moveWord, hint: 'F5', icon: side === 'local' ? <IconUpload size={14} /> : <IconDownload size={14} />, separator: true, disabled: !canTransfer, onClick: () => void transferEntries(side, targets, false) });
      items.push({ label: moveAway, hint: 'F6', icon: side === 'local' ? <IconUpload size={14} /> : <IconDownload size={14} />, disabled: !canTransfer, onClick: () => void transferEntries(side, targets, true) });
      items.push({ label: 'Rename', hint: 'F2', icon: <IconEdit size={14} />, separator: true, disabled: !one, onClick: () => startRename(side) });
      items.push({ label: isPc(side) ? `Move to ${TRASH}` : 'Delete', hint: 'Del', icon: <IconTrash size={14} />, danger: true, onClick: () => void deleteEntries(side, targets) });
      items.push({ label: isPc(side) ? 'Properties' : 'Properties and permissions', hint: 'Alt+Enter', icon: <IconFile size={14} />, separator: true, onClick: () => setProps({ side, entries: targets }) });
      items.push({ label: 'Copy path', icon: <IconCopy size={14} />, disabled: !one, onClick: () => one && copyPath(one.path) });
    }
    items.push({ label: 'New file…', icon: <IconFile size={14} />, separator: !!entry, disabled: !m.data || (isPc(side) && m.data.path === ''), onClick: () => setPrompt({ kind: 'newfile', side }) });
    items.push({ label: 'New folder…', hint: 'F7', icon: <IconPlus size={14} />, disabled: !m.data || (isPc(side) && m.data.path === ''), onClick: () => setPrompt({ kind: 'mkdir', side }) });
    items.push({ label: 'Select all', hint: shortcut('Ctrl+A', '⌘A'), separator: true, onClick: () => selectWhere(side, () => true) });
    items.push({ label: 'Select by mask…', hint: '+', onClick: () => setPrompt({ kind: 'mask', side }) });
    items.push({ label: 'Invert selection', hint: '*', onClick: () => m.setSel(new Set(m.view.filter((x) => !m.sel.has(x.path)).map((x) => x.path))) });
    if (compare)
      items.push({
        label: 'Select newer and missing files',
        onClick: () => {
          const d = diffs[side];
          selectWhere(side, (x) => !x.isDir && (d?.get(x.path) === 'only' || d?.get(x.path) === 'newer' || d?.get(x.path) === 'differs'));
        },
      });
    items.push({ label: 'Refresh', hint: shortcut('Ctrl+R', '⌘R'), icon: <IconRefresh size={14} />, separator: true, onClick: () => void reload(side) });
    return items;
  };

  // ------------------------------------------------------------------ Layout
  const running = transfers.filter((t) => t.state === 'running').length;

  const actions = (side: Side): PaneAction[] => {
    const sel = pane(side).selected();
    const one = sel.length === 1 ? sel[0] : null;
    const toRight = side === 'local';
    const list: PaneAction[] = [
      {
        label: leftHost ? 'Copy' : toRight ? 'Upload' : 'Download',
        hint: 'F5',
        icon: leftHost ? toRight ? <IconArrowRight size={15} /> : <IconArrowLeft size={15} /> : toRight ? <IconUpload size={15} /> : <IconDownload size={15} />,
        primary: true,
        disabled: !canTransfer,
        onClick: () => void transferEntries(side, sel, false),
      },
    ];
    if (one && !one.isDir && !isPc(side)) list.push({ label: 'Edit', hint: 'F4', icon: <IconText size={15} />, onClick: () => setEditing({ entry: one, sessionId: sid(side) }) });
    if (one) list.push({ label: 'Rename', hint: 'F2', icon: <IconEdit size={15} />, onClick: () => startRename(side) });
    list.push({ label: 'Delete', hint: 'Del', icon: <IconTrash size={15} />, danger: true, onClick: () => void deleteEntries(side, sel) });
    return list;
  };

  const leftTitle = (
    <span className="sftp-title pick" title="Show another server on this side">
      <select value={leftId} onChange={(e) => setLeftId(e.target.value)} disabled={running > 0} aria-label="Left side">
        <option value="">{THIS_PC}</option>
        <optgroup label="Servers">
          {servers
            .filter((x) => x.protocol === 'ssh')
            .sort((a, b) => a.name.localeCompare(b.name))
            .map((x) => (
              <option key={x.id} value={x.id}>
                {x.name}
              </option>
            ))}
        </optgroup>
      </select>
      <span className="picked">{sideName('local')}</span>
      <IconChevron size={14} open />
    </span>
  );

  const paneProps = (side: Side) => {
    const m = pane(side);
    const host = side === 'local' ? leftHost : server;
    return {
      model: { ...m, side: kind(side) },
      place: side,
      icon: host ? <HostTile server={host} size="sm" /> : <IconMonitor size={17} />,
      title: side === 'local' ? leftTitle : <span className="sftp-title">{server.name}</span>,
      paneRef: paneEls[side],
      diff: diffs[side],
      bookmarks: bookmarks[side],
      enabled: ready(side),
      drop: drag.over?.side === side ? drag.over : null,
      dropHint: canDragOut ? (isPc(side) ? 'Drag files to the server' : `Drag files here from ${FILE_MANAGER}, or out to it`) : 'Drag files to the other side',
      actions: actions(side),
      go: (path: string) => go(side, path),
      onToggleBookmark: () => toggleBookmark(side),
      onNewFile: () => setPrompt({ kind: 'newfile', side }),
      onNewFolder: () => setPrompt({ kind: 'mkdir', side }),
      onSelectAll: () => selectWhere(side, () => true),
      onSelectMask: () => setPrompt({ kind: 'mask', side }),
      onActivate: (en: FileEntry) => activate(side, en),
      onContext: (at: { x: number; y: number }, entry: FileEntry | null) => setCtx({ ...at, side, entry }),
      onKeyDown: (ev: KeyboardEvent) => onPaneKey(side, ev),
      onPress: (en: FileEntry, ev: PointerEvent<HTMLElement>) => onPress(side, en, ev),
      onFocusPane: () => setFocusSide(side),
    };
  };

  const promptTitle: Record<PromptKind, [string, string, string]> = {
    mkdir: ['New folder', 'Folder name', 'Create'],
    newfile: ['New file', 'File name', 'Create'],
    rename: ['Rename', 'New name', 'Rename'],
    mask: ['Select by mask', 'Mask (e.g. *.log;*.txt)', 'Select'],
    unmask: ['Deselect by mask', 'Mask (e.g. *.log;*.txt)', 'Deselect'],
  };

  return (
    <div className="sftp">
      <div className="sftp-bar">
        <span className="session-title">{server.name}</span>
        <span className="muted">SFTP · {server.username ? `${server.username}@` : ''}{server.host}:{server.port}</span>
        <span className={`pill ${status}`}>
          <span className="dot-sm" />
          {status === 'connected' ? 'Connected' : status === 'connecting' ? 'Connecting…' : 'Error'}
        </span>
        <span className="grow" />
        <button className={'ghost' + (compare ? ' on' : '')} title="Mark files that differ between the two folders" aria-pressed={compare} onClick={() => setCompare((c) => !c)}>
          <IconCompare size={15} /> Compare folders
        </button>
        <button className="ghost" onClick={onReconnect}>
          <IconRefresh size={15} /> Reconnect
        </button>
        <button className="ghost" onClick={onEdit}>
          <IconEdit size={15} /> Host
        </button>
      </div>

      {status === 'error' && !remote.data ? (
        <div className="sftp-fail">
          <div className="error">{error || 'Connection failed.'}</div>
          <button className="primary" onClick={onReconnect}>
            Reconnect
          </button>
        </div>
      ) : (
        <div className="sftp-main" {...drag.zone}>
          <SftpPane {...paneProps('local')} />
          <SftpPane {...paneProps('remote')} />
        </div>
      )}

      {(error || notice) && (
        <div className={'sftp-note' + (error ? ' bad' : '')}>
          <span className={error ? 'error' : ''}>{error || notice}</span>
          <button className="ghost icon-only" onClick={() => (error ? setError('') : setNotice(''))}>
            <IconClose size={14} />
          </button>
        </div>
      )}

      {transfers.length > 0 && (
        <div className="transfers">
          <div className="transfers-head">
            <b>Transfers</b>
            {running > 0 && <span className="muted">{running} running</span>}
            <span className="grow" />
            {transfers.length > running && (
              <button className="ghost small" onClick={() => setTransfers((p) => p.filter((t) => t.state === 'running'))}>
                Clear finished
              </button>
            )}
          </div>
          {transfers.map((t) => {
            const secs = Math.max((Date.now() - t.started) / 1000, 0.5);
            const speed = t.done / secs;
            const eta = speed > 0 && t.total > t.done ? Math.ceil((t.total - t.done) / speed) : 0;
            return (
              <div key={t.id} className={'transfer ' + t.state}>
                <span className="t-dir">{t.direction === 'out' ? <IconDownload size={15} /> : leftId ? t.direction === 'up' ? <IconArrowRight size={15} /> : <IconArrowLeft size={15} /> : t.direction === 'up' ? <IconUpload size={15} /> : <IconDownload size={15} />}</span>
                <span className="t-name">
                  {t.name}
                  {t.move && <span className="muted small"> (move)</span>}
                  {t.direction === 'out' && <span className="muted small"> (dragged out)</span>}
                </span>
                <div className="t-bar">
                  <i style={{ width: `${t.total > 0 ? Math.min(100, (t.done / t.total) * 100) : t.state === 'done' ? 100 : 4}%` }} />
                </div>
                <span className="t-info muted small">
                  {t.state === 'running' && (t.total > 0 ? `${fmtSize(t.done)} / ${fmtSize(t.total)} · ${fmtSpeed(speed)}${eta ? ` · ${eta}s left` : ''}` : 'Starting…')}
                  {t.state === 'done' && 'Done'}
                  {t.state === 'cancelled' && 'Cancelled'}
                  {t.state === 'error' && <span className="error">{t.message}</span>}
                </span>
                {t.state === 'running' ? (
                  <button className="ghost icon-only" title="Cancel" onClick={() => void api.sftpCancel(t.id)}>
                    <IconClose size={14} />
                  </button>
                ) : (
                  <button className="ghost icon-only" title="Remove" onClick={() => setTransfers((p) => p.filter((x) => x.id !== t.id))}>
                    <IconClose size={14} />
                  </button>
                )}
              </div>
            );
          })}
        </div>
      )}

      {ctx && <ContextMenu x={ctx.x} y={ctx.y} items={contextItems()} onClose={() => setCtx(null)} />}
      {prompt && (
        <PromptDialog
          title={promptTitle[prompt.kind][0]}
          label={promptTitle[prompt.kind][1]}
          initial={prompt.kind === 'rename' ? prompt.entry?.name : prompt.kind === 'mask' || prompt.kind === 'unmask' ? '*.*' : ''}
          confirmLabel={promptTitle[prompt.kind][2]}
          onSubmit={(v) => void submitPrompt(v)}
          onClose={() => setPrompt(null)}
        />
      )}
      {overwrite && (
        <OverwriteDialog
          names={overwrite.names}
          onChoice={(c) => {
            overwrite.resolve(c);
            setOverwrite(null);
          }}
        />
      )}
      {props && (
        <PropertiesDialog
          side={kind(props.side)}
          sessionId={sid(props.side)}
          entries={props.entries}
          onClose={() => setProps(null)}
          onChanged={() => void reload(props.side)}
          toast={(m, k) => (k === 'error' ? setError(m) : flash(m))}
        />
      )}
      {editing && <RemoteEditor sessionId={editing.sessionId} file={editing.entry} onClose={() => setEditing(null)} />}
      {leftAuth && leftHost && (
        <PasswordPrompt
          server={leftHost}
          failed
          onCancel={() => setLeftAuth(false)}
          onSubmit={(cred) => {
            leftCred.current = cred;
            setLeftAuth(false);
            setLeftRetry((n) => n + 1);
          }}
        />
      )}
      {authPrompt && (
        <PasswordPrompt
          server={server}
          failed
          onCancel={() => setAuthPrompt(false)}
          onSubmit={(cred) => {
            credRef.current = cred;
            setAuthPrompt(false);
            setRetry((n) => n + 1);
          }}
        />
      )}
    </div>
  );
}

