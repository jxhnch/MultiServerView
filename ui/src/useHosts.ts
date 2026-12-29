import { useCallback, useMemo, useState, type Dispatch, type SetStateAction } from 'react';
import { HOME, readLocal, writeLocal, type PanelState, type ToastFn } from './appState';
import { api, type BulkLogin } from './bridge';
import { askConfirm } from './Confirm';
import { sectionKey } from './HostsPage';
import type { Server } from './types';
import type { Tabs } from './useTabs';

type Setter<T> = Dispatch<SetStateAction<T>>;
interface Options {
  servers: Server[];
  setServers: Setter<Server[]>;
  groupOrder: string[];
  setGroupOrder: Setter<string[]>;
  workspaceOrder: string[];
  setWorkspaceOrder: Setter<string[]>;
  setPanel: Setter<PanelState | null>;
  tabs: Tabs;
  refresh: () => Promise<void>;
  toast: ToastFn;
}

/** Saving, deleting and arranging hosts, and the workspaces they are in. */
export function useHosts({ servers, setServers, groupOrder, setGroupOrder, workspaceOrder, setWorkspaceOrder, setPanel, tabs: { setTabs, setActive }, refresh, toast }: Options) {
  // Workspaces: top level of the host list (e.g. a teacher). Which one is open and empty, newly created
  // workspaces are remembered by this device only; which host belongs where is stored in the vault and synced.
  const [workspace, setWorkspaceRaw] = useState(() => readLocal('msv-workspace', ''));
  const [localWorkspaces, setLocalWorkspaces] = useState<string[]>(() => {
    try {
      return JSON.parse(readLocal('msv-workspaces', '[]')) as string[];
    } catch {
      return [];
    }
  });

  const workspaces = useMemo(() => {
    const rank = (w: string) => {
      const i = workspaceOrder.indexOf(w);
      return i < 0 ? workspaceOrder.length : i;
    };
    return [...new Set([...servers.map((s) => s.workspace).filter(Boolean), ...localWorkspaces])].sort((a, b) => rank(a) - rank(b) || a.localeCompare(b));
  }, [servers, localWorkspaces, workspaceOrder]);
  const activeWorkspace = workspaces.includes(workspace) ? workspace : '';

  const save = useCallback(async (s: Server, copyPasswordFrom?: string): Promise<Server> => {
    const saved = await api.serversSave(s, copyPasswordFrom);
    setServers((prev) => (prev.some((x) => x.id === saved.id) ? prev.map((x) => (x.id === saved.id ? saved : x)) : [...prev, saved]));
    setPanel((p) => (p ? { ...p, server: saved } : p));
    return saved;
  }, []);

  /** Removes the hosts from the list and closes their tabs (also single panes of the split view). */
  function dropHosts(ids: Set<string>) {
    setServers((prev) => prev.filter((x) => !ids.has(x.id)));
    setTabs((prev) =>
      prev.flatMap((t) => {
        if (t.kind !== 'split') return ids.has(t.serverId) ? [] : [t];
        const panes = (t.panes ?? []).filter((p) => !ids.has(p.serverId));
        return panes.length === 0 ? [] : [{ ...t, panes, serverId: panes[0].serverId }];
      }),
    );
    setActive(HOME);
    setPanel(null);
  }

  async function remove(s: Server) {
    await api.serversDelete(s.id);
    dropHosts(new Set([s.id]));
  }

  async function removeImported(connectionId: string): Promise<number> {
    const ids = new Set(servers.filter((s) => s.proxmoxRef.startsWith(connectionId + ':')).map((s) => s.id));
    const r = await api.proxmoxRemoveImported(connectionId);
    dropHosts(ids);
    return r.removed;
  }

  async function removeImportedVmware(): Promise<number> {
    const ids = new Set(servers.filter((s) => s.vmwareRef).map((s) => s.id));
    const r = await api.vmwareRemoveImported();
    dropHosts(ids);
    return r.removed;
  }

  const setWorkspace = (w: string) => {
    setWorkspaceRaw(w);
    writeLocal('msv-workspace', w);
  };
  const rememberWorkspaces = (list: string[]) => {
    setLocalWorkspaces(list);
    writeLocal('msv-workspaces', JSON.stringify(list));
  };

  function createWorkspace(name: string) {
    const n = name.trim();
    if (!n) return;
    if (!workspaces.includes(n)) rememberWorkspaces([...localWorkspaces, n]);
    setWorkspace(n);
  }

  async function moveToWorkspace(list: Server[], target: string) {
    try {
      const t = target.trim();
      await Promise.all(list.filter((s) => s.workspace !== t).map((s) => save({ ...s, workspace: t })));
    } catch (e) {
      toast((e as Error).message, 'error');
    }
  }

  async function placeHosts(list: Server[], workspace: string | undefined, group: string, order: string[]) {
    try {
      await api.serversPlace(
        list.map((s) => s.id),
        workspace,
        group,
        order,
      );
      await refresh();
    } catch (e) {
      toast((e as Error).message, 'error');
    }
  }

  async function saveGroupOrder(keys: string[]) {
    setGroupOrder(keys); // shown right away
    try {
      await api.groupsReorder(keys);
    } catch (e) {
      toast((e as Error).message, 'error');
      setGroupOrder(await api.groupsList());
    }
  }

  async function reorderWorkspaces(names: string[]) {
    setWorkspaceOrder(names);
    try {
      await api.workspacesReorder(names);
      setGroupOrder(await api.groupsList());
    } catch (e) {
      toast((e as Error).message, 'error');
      setWorkspaceOrder(await api.workspacesList());
    }
  }

  async function reorderHosts(ids: string[], reset = false) {
    try {
      await api.serversReorder(ids, reset);
      await refresh();
    } catch (e) {
      toast((e as Error).message, 'error');
    }
  }

  async function bulkLogin(list: Server[], login: BulkLogin) {
    try {
      const r = await api.serversBulkLogin(
        list.map((s) => s.id),
        login,
      );
      await refresh();
      toast(`Login set for ${r.changed} host${r.changed === 1 ? '' : 's'}${r.skipped ? `, ${r.skipped} skipped` : ''}`);
    } catch (e) {
      toast((e as Error).message, 'error');
    }
  }

  async function deleteHosts(list: Server[]): Promise<boolean> {
    const names = list.slice(0, 8).map((s) => s.name).join(', ') + (list.length > 8 ? ', …' : '');
    if (!(await askConfirm(`Really delete ${list.length} host${list.length === 1 ? '' : 's'}?\n${names}`, { title: 'Delete hosts', confirmLabel: 'Delete', danger: true }))) return false;
    try {
      await api.serversDeleteMany(list.map((s) => s.id));
      dropHosts(new Set(list.map((s) => s.id)));
      return true;
    } catch (e) {
      toast((e as Error).message, 'error');
      return false;
    }
  }

  async function renameWorkspace(from: string, to: string) {
    const n = to.trim();
    if (!n || n === from) return;
    await moveToWorkspace(servers.filter((s) => s.workspace === from), n);
    // the places of its groups go with the new name
    if (groupOrder.some((k) => k.startsWith(sectionKey(from, ''))))
      await saveGroupOrder(groupOrder.map((k) => (k.startsWith(sectionKey(from, '')) ? sectionKey(n, k.slice(from.length + 1)) : k)));
    rememberWorkspaces(localWorkspaces.filter((w) => w !== from && w !== n).concat(n));
    if (workspaceOrder.includes(from)) await reorderWorkspaces(workspaceOrder.map((w) => (w === from ? n : w)));
    if (activeWorkspace === from) setWorkspace(n);
    toast(`Workspace "${from}" is now called "${n}"`);
  }

  async function dissolveWorkspace(name: string) {
    const list = servers.filter((s) => s.workspace === name);
    if (!(await askConfirm(`Dissolve the workspace "${name}"?\n${list.length} host${list.length === 1 ? '' : 's'} will be kept and end up in no workspace.`, { title: 'Dissolve workspace', confirmLabel: 'Dissolve', danger: true }))) return;
    await moveToWorkspace(list, '');
    rememberWorkspaces(localWorkspaces.filter((w) => w !== name));
    if (activeWorkspace === name) setWorkspace('');
  }

  async function toggleFav(s: Server) {
    try {
      await save({ ...s, favorite: !s.favorite });
    } catch (e) {
      toast((e as Error).message, 'error');
    }
  }

  async function duplicateHost(s: Server) {
    try {
      await save({ ...s, id: '', name: `${s.name} (copy)`, lastUsed: null, favorite: false }, s.id);
      toast('Host duplicated');
    } catch (e) {
      toast((e as Error).message, 'error');
    }
  }

  async function deleteHost(s: Server) {
    if (!(await askConfirm(`Really delete "${s.name}"?`, { title: 'Delete host', confirmLabel: 'Delete', danger: true }))) return;
    try {
      await remove(s);
    } catch (e) {
      toast((e as Error).message, 'error');
    }
  }

  return {
    workspaces, activeWorkspace, setWorkspace, rememberWorkspaces, createWorkspace, renameWorkspace, dissolveWorkspace, moveToWorkspace, reorderWorkspaces,
    save, remove, removeImported, removeImportedVmware, toggleFav, duplicateHost, deleteHost, deleteHosts, placeHosts, reorderHosts, saveGroupOrder, bulkLogin,
  };
}
