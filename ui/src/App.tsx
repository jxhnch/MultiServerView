import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { HOME, panesOf, type PanelState, type Phase, type Section, type Tab, type Theme, type Toast } from './appState';
import { api, isNative, onEvent } from './bridge';
import { CommandPalette, type PaletteAction } from './CommandPalette';
import { askConfirm, ConfirmHost } from './Confirm';
import { ForwardsPage } from './ForwardsPage';
import { HomeNav } from './HomeNav';
import { HostPanel } from './HostPanel';
import { HostsPage } from './HostsPage';
import { ImportPage } from './ImportPage';
import { Keychain } from './Keychain';
import { KnownHostsPage } from './KnownHostsPage';
import { LogsPage } from './LogsPage';
import { McpPage } from './McpPage';
import { PromptDialog } from './Prompt';
import { SessionViews } from './SessionViews';
import { SettingsPage } from './SettingsPage';
import { clearLastValues } from './snippetVars';
import { SnippetsPage } from './SnippetsPage';
import { SourceConflictDialog } from './SourceConflictDialog';
import { SourcePage } from './SourcePage';
import { offerDeviceUnlock } from './offerDeviceUnlock';
import { RestoreTabs } from './RestoreTabs';
import type { SplitPane } from './SplitView';
import { TabBar, type TabMenu } from './TabBar';
import { emptyServer, type Identity, type KeyInfo, type Server, type SourceInfo, type SourceStatus } from './types';
import { effectiveTheme, onTheme, setUiSettings } from './uiSettings';
import { Unlock } from './Unlock';
import { useAutoLock } from './useAutoLock';
import { useHosts } from './useHosts';
import { useImport } from './useImport';
import { useMcpScreens } from './useMcpScreens';
import { useSavedTabs } from './useSavedTabs';
import { useShortcuts } from './useShortcuts';
import { useTabDrag } from './useTabDrag';
import { useTabs } from './useTabs';
import { useUpdateNotices } from './useUpdateNotices';
import { useVmStates } from './useVmStates';
import { VmwareImportDialog } from './VmwareImport';

export function App() {
  const [phase, setPhase] = useState<Phase>('loading');
  const [vaultExists, setVaultExists] = useState(true);
  const justStarted = useRef(true);
  const unlockedWithPassword = useRef(false);
  const [servers, setServers] = useState<Server[]>([]);
  const [keys, setKeys] = useState<KeyInfo[]>([]);
  const [identities, setIdentities] = useState<Identity[]>([]);
  const [groupOrder, setGroupOrder] = useState<string[]>([]);
  const [workspaceOrder, setWorkspaceOrder] = useState<string[]>([]);
  const [sourceInfo, setSourceInfo] = useState<SourceInfo | null>(null);
  const [sourceStatus, setSourceStatus] = useState<SourceStatus>({ kind: 'local', state: 'local', message: '' });
  const [conflictHidden, setConflictHidden] = useState(false);
  const [section, setSection] = useState<Section>('hosts');
  const [query, setQuery] = useState('');
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [panel, setPanel] = useState<PanelState | null>(null);
  const [toasts, setToasts] = useState<Toast[]>([]);
  const [theme, setThemeState] = useState<Theme>(effectiveTheme);
  const [mcpRunning, setMcpRunning] = useState(false);
  // Shells of this PC can be opened like hosts, but they are not saved anywhere.
  const [shells, setShells] = useState<{ id: string; name: string }[]>([]);
  const [shellsKnown, setShellsKnown] = useState(false);
  const shellHosts = useMemo<Server[]>(
    () => shells.map((sh) => ({ ...emptyServer(), id: `local:${sh.id}`, name: sh.name, host: sh.id, port: 0, protocol: 'local' })),
    [shells],
  );
  const byId = useMemo(() => new Map([...servers, ...shellHosts].map((s) => [s.id, s])), [servers, shellHosts]);
  const tabState = useTabs(byId, () => setPanel(null));
  const { tabs, setTabs, setStatuses, active, setActive, closeTab } = tabState;
  useEffect(() => {
    void api
      .shellList()
      .then(setShells)
      .catch(() => undefined)
      .finally(() => setShellsKnown(true));
  }, []);
  const groups = useMemo(() => [...new Set(servers.map((s) => s.group).filter(Boolean))].sort(), [servers]);
  const openServerIds = useMemo(() => new Set(tabs.map((t) => t.serverId)), [tabs]);
  const themeClass = theme === 'light' ? 'theme-light' : 'theme-dark';

  const toggleTheme = () => setUiSettings({ themeMode: theme === 'light' ? 'dark' : 'light' });
  useEffect(() => onTheme(setThemeState), []);

  // Never let dropping a local file or link navigate the app window away from the trusted UI.
  useEffect(() => {
    const prevent = (e: DragEvent) => e.preventDefault();
    window.addEventListener('dragover', prevent);
    window.addEventListener('drop', prevent);
    return () => {
      window.removeEventListener('dragover', prevent);
      window.removeEventListener('drop', prevent);
    };
  }, []);

  // ---------------------------------------------------------------- Toasts
  const toast = useCallback((msg: string, kind: 'ok' | 'error' = 'ok', ms = kind === 'error' ? 7000 : 3200) => {
    const id = Date.now() + Math.random();
    setToasts((prev) => [...prev, { id, msg, kind }]);
    setTimeout(() => setToasts((prev) => prev.filter((t) => t.id !== id)), ms);
  }, []);

  // ---------------------------------------------------------------- Loading
  const refresh = useCallback(async () => {
    const [s, k, ids, src, order, wsOrder] = await Promise.all([api.serversList(), api.keysList(), api.identitiesList(), api.sourceGet(), api.groupsList(), api.workspacesList()]);
    setGroupOrder(order);
    setWorkspaceOrder(wsOrder);
    setServers(s);
    setKeys(k);
    setIdentities(ids);
    setSourceInfo(src.info);
    setSourceStatus(src.status);
  }, []);

  const hosts = useHosts({ servers, setServers, groupOrder, setGroupOrder, workspaceOrder, setWorkspaceOrder, setPanel, tabs: tabState, refresh, toast });
  const { workspaces, activeWorkspace, setWorkspace, rememberWorkspaces, save, remove } = hosts;
  const { mpwPrompt, setMpwPrompt, importFile } = useImport(activeWorkspace, refresh, toast);

  useEffect(() => {
    api.vaultStatus().then(async (st) => {
      setVaultExists(st.exists);
      if (st.unlocked) {
        await refresh();
        setPhase('ready');
      } else setPhase('locked');
    });
  }, [refresh]);

  useEffect(() => {
    void api.mcpStatus().then((m) => setMcpRunning(m.running)).catch(() => undefined);
  }, []);

  useEffect(
    () =>
      onEvent((e) => {
        if (e.event === 'source.status') {
          setSourceStatus({ kind: e.kind, state: e.state, message: e.message, lastSaved: e.lastSaved });
          if (e.state !== 'conflict') setConflictHidden(false);
        } else if (e.event === 'mcp.status') setMcpRunning(e.running);
        else if (e.event === 'vault.changed') void refresh();
        else if (e.event === 'sftp.externalLost') toast(`The last change to "${e.name}" could not be uploaded: ${e.error} Your copy is in ${e.folder}`, 'error', 30000);
        else if (e.event === 'confirm.request')
          void askConfirm(e.message, { title: e.title, confirmLabel: e.confirm, danger: true }).then((ok) => api.confirmReply(e.requestId, ok));
      }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [refresh],
  );

  async function onUnlocked(withPassword: boolean) {
    await refresh();
    unlockedWithPassword.current = withPassword;
    setPhase('ready');
  }

  useEffect(() => {
    if (phase !== 'ready' || !unlockedWithPassword.current) return;
    unlockedWithPassword.current = false;
    void offerDeviceUnlock(toast);
  }, [phase, toast]);

  async function lock() {
    await api.vaultLock();
    setServers([]);
    setKeys([]);
    setIdentities([]);
    setTabs([]);
    setStatuses({});
    setPanel(null);
    setActive(HOME);
    justStarted.current = false;
    setVaultExists(true);
    setPhase('locked');
  }

  // ---------------------------------------------------------------- Tabs
  const goTo = useCallback((s: Section) => {
    setSection(s);
    setActive(HOME);
    setPanel(null);
  }, []);

  const open = useCallback(
    async (s: Server, forceNew = false, kind: 'session' | 'sftp' | 'screen' = 'session') => {
      setPaletteOpen(false);
      setPanel(null);
      setQuery('');
      if (s.protocol === 'teamviewer') {
        try {
          await api.teamviewerOpen(s.id);
          toast(`Opening TeamViewer for ${s.name}…`);
          const updated = await api.serversTouch(s.id);
          setServers((prev) => prev.map((x) => (x.id === updated.id ? updated : x)));
        } catch (e) {
          toast((e as Error).message, 'error');
        }
        return;
      }
      const existing = forceNew ? undefined : tabs.find((t) => t.serverId === s.id && t.kind === kind);
      if (existing) setActive(existing.id);
      else {
        const t: Tab = { id: crypto.randomUUID(), serverId: s.id, kind, reconnectKey: 0 };
        setTabs((prev) => [...prev, t]);
        setActive(t.id);
      }
      if (s.protocol === 'local') return;
      try {
        const updated = await api.serversTouch(s.id);
        setServers((prev) => prev.map((x) => (x.id === updated.id ? updated : x)));
      } catch {
        /* "last used" is not critical */
      }
    },
    [tabs, toast],
  );

  useMcpScreens({ open, serversById: byId, setActive, closeTab, active, tabs, statuses: tabState.statuses, reconnect: tabState.reconnect });

  const duplicate = useCallback(
    (id: string) => {
      const t = tabs.find((x) => x.id === id);
      if (!t) return;
      if (t.kind === 'split') {
        // clone the whole split view: same hosts, new sessions
        const panes: SplitPane[] = (t.panes ?? []).map((p) => ({ id: crypto.randomUUID(), serverId: p.serverId, reconnectKey: 0 }));
        const copy: Tab = { id: crypto.randomUUID(), serverId: t.serverId, kind: 'split', panes, reconnectKey: 0 };
        setTabs((prev) => {
          const i = prev.findIndex((x) => x.id === id);
          return [...prev.slice(0, i + 1), copy, ...prev.slice(i + 1)];
        });
        setActive(copy.id);
        return;
      }
      const s = byId.get(t.serverId);
      if (s) void open(s, true, t.kind);
    },
    [tabs, byId, open],
  );

  const { vmStates, vmPower } = useVmStates(servers, active === HOME && section === 'hosts', toast);

  const [tabMenu, setTabMenu] = useState<TabMenu | null>(null);

  const { dragTab, splitDrop, tabbarRef, bodyRef, startTabDrag } = useTabDrag(tabState);

  // ---------------------------------------------------------------- Panel
  const openPanel = useCallback((server: Server) => {
    if (server.protocol !== 'local') setPanel((p) => ({ server, key: (p?.key ?? 0) + 1 }));
  }, []);
  const newHost = useCallback(() => {
    setSection('hosts');
    setActive(HOME);
    openPanel({ ...emptyServer(), workspace: activeWorkspace });
  }, [openPanel, activeWorkspace]);

  const togglePalette = useCallback(() => setPaletteOpen((o) => !o), []);
  const savedTabs = useSavedTabs(phase, tabState, byId, shellsKnown);
  const reopenTabs = useCallback(() => {
    if (!savedTabs.restore() && !tabState.reopenClosed()) toast('There is no closed tab to open again.');
  }, [savedTabs, tabState, toast]);
  const reconnectActive = useCallback(async () => {
    const tab = tabs.find((t) => t.id === active);
    if (!tab) return;
    const all = panesOf(tab).map((p) => p.id);
    const broken = all.filter((id) => tabState.statuses[id] !== 'connected');
    if (
      broken.length === 0 &&
      !(await askConfirm('The connection is still open. Programs running in it are ended when you connect again.', { title: 'Reconnect', confirmLabel: 'Reconnect' }))
    )
      return;
    if (tab.kind === 'split') tabState.reconnectPanes(tab.id, broken.length ? broken : all);
    else tabState.reconnect(tab.id);
  }, [tabs, active, tabState]);
  useShortcuts({ phase, tabs: tabState, duplicate, newHost, togglePalette, reconnectActive, reopenTabs });

  useAutoLock(phase, lock);

  // An open edit drawer follows the tab: switching to another host tab shows that host's edit panel
  // (a split tab or an unsaved new host keeps / closes it as before).
  useEffect(() => {
    if (active === HOME) return;
    const tab = tabs.find((t) => t.id === active);
    setPanel((p) => {
      if (!p || !p.server.id) return p;
      if (!tab || tab.kind === 'split') return null;
      const s = byId.get(tab.serverId);
      if (!s || s.id === p.server.id) return p;
      if (s.protocol === 'local') return null;
      return { server: s, key: p.key + 1 };
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [active]);

  useUpdateNotices(phase, toast);

  // RDP is a native window above the UI -> hide it briefly while overlays are open
  const drawerOpen = panel !== null && active !== HOME;
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [vmwareOpen, setVmwareOpen] = useState(false);
  const overlayOpen = paletteOpen || drawerOpen || confirmOpen || vmwareOpen || tabMenu !== null || splitDrop !== null; // the tab menu hangs over the RDP area too
  useEffect(() => {
    if (isNative && phase === 'ready') void api.rdpSuspend(overlayOpen).catch(() => undefined);
  }, [overlayOpen, phase]);

  async function connectFromPanel(draft: Server) {
    const saved = await save(draft);
    await open(saved);
  }

  async function sftpFromPanel(draft: Server) {
    const saved = await save(draft);
    await open(saved, false, 'sftp');
  }

  async function screenFromPanel(draft: Server) {
    const saved = await save(draft);
    await open(saved, false, 'screen');
  }

  /** After "Clear vault": close everything that is open and reload. */
  async function afterVaultCleared() {
    setTabs([]);
    setStatuses({});
    setPanel(null);
    setActive(HOME);
    setWorkspace('');
    rememberWorkspaces([]);
    clearLastValues();
    await refresh();
  }

  function onPaletteAction(a: PaletteAction) {
    setPaletteOpen(false);
    if (a === 'new') newHost();
    else if (a === 'settings') goTo('settings');
    else if (a === 'keys') goTo('keys');
    else if (a === 'cloud') goTo('cloud');
    else if (a === 'reopen') reopenTabs();
    else void lock();
  }

  // ---------------------------------------------------------------- Render
  const toastsEl = (
    <div className="toasts" role="status">
      {toasts.map((t) => (
        <div key={t.id} className={'toast ' + t.kind}>
          {t.msg}
        </div>
      ))}
    </div>
  );
  if (phase === 'loading') return <div className={`fill center muted ${themeClass}`}>Loading…</div>;
  if (phase === 'locked')
    return (
      <div className={`fill ${themeClass}`}>
        <Unlock exists={vaultExists} atStart={justStarted.current} onDone={onUnlocked} onVaultInstalled={() => setVaultExists(true)} />
        {toastsEl}
      </div>
    );

  const panelEl = panel && (
    <HostPanel
      key={panel.key}
      initial={panel.server}
      drawer={active !== HOME}
      groups={groups}
      workspaces={workspaces}
      keys={keys}
      identities={identities}
      jumpCandidates={servers}
      onSave={save}
      onConnect={connectFromPanel}
      onSftp={sftpFromPanel}
      onScreen={screenFromPanel}
      onDelete={remove}
      onClose={() => setPanel(null)}
      onGoToKeys={() => goTo('keys')}
      toast={toast}
    />
  );

  return (
    <div className={`app ${themeClass}`}>
      {vmwareOpen && (
        <VmwareImportDialog
          servers={servers}
          identities={identities}
          workspaces={workspaces}
          activeWorkspace={activeWorkspace}
          onClose={() => setVmwareOpen(false)}
          onRemoveImported={hosts.removeImportedVmware}
          onDone={async (text) => {
            setVmwareOpen(false);
            await refresh();
            setWorkspace(''); // "All" shows everything new right away, even if it ended up in another workspace
            toast(text);
          }}
        />
      )}
      <ConfirmHost onOpenChange={setConfirmOpen} />
      <TabBar
        tabs={tabState}
        byId={byId}
        barRef={tabbarRef}
        dragTab={dragTab}
        startTabDrag={startTabDrag}
        tabMenu={tabMenu}
        setTabMenu={setTabMenu}
        duplicate={duplicate}
        sourceInfo={sourceInfo}
        sourceStatus={sourceStatus}
        goTo={goTo}
        openPalette={() => setPaletteOpen(true)}
        lock={lock}
      />

      <div className="body" ref={bodyRef}>
        {splitDrop && (
          <div className="split-drop">
            {'problem' in splitDrop ? (
              <div className="split-drop-note">{splitDrop.problem}</div>
            ) : (
              <div className={'split-drop-half ' + splitDrop.side}>
                <span>
                  Beside {tabState.tabName(splitDrop.partner)}
                </span>
              </div>
            )}
          </div>
        )}
        <div className={'view' + (active === HOME ? ' on' : '')}>
          <div className="home-shell">
            <HomeNav section={section} goTo={goTo} mcpRunning={mcpRunning} theme={theme} toggleTheme={toggleTheme} />

            <div className="home-main">
              {section === 'hosts' && (
                <HostsPage
                  visible={active === HOME}
                  onWake={(s) =>
                    void api
                      .hostsWake(s.id)
                      .then(() => toast(`Wake-up packet sent to ${s.name}. It takes a moment until the machine answers.`))
                      .catch((e: Error) => toast(e.message, 'error'))
                  }
                  servers={servers}
                  vmStates={vmStates}
                  onVmPower={(s, action) => void vmPower(s, action)}
                  query={query}
                  setQuery={setQuery}
                  selectedId={panel?.server.id || undefined}
                  openServerIds={openServerIds}
                  onSelect={openPanel}
                  onConnect={(s, forceNew) => void open(s, forceNew)}
                  onSftp={(s) => void open(s, false, 'sftp')}
                  onScreen={(s) => void open(s, false, 'screen')}
                  onFav={(s) => void hosts.toggleFav(s)}
                  onDuplicateHost={(s) => void hosts.duplicateHost(s)}
                  onDelete={(s) => void hosts.deleteHost(s)}
                  shells={shellHosts}
                  onShell={(sh) => void open(sh, true)}
                  onNew={newHost}
                  onQuick={(draft) => openPanel({ ...emptyServer(), workspace: activeWorkspace, ...draft })}
                  workspace={activeWorkspace}
                  workspaces={workspaces}
                  onWorkspace={setWorkspace}
                  onCreateWorkspace={hosts.createWorkspace}
                  onRenameWorkspace={(from, to) => void hosts.renameWorkspace(from, to)}
                  onWorkspaceOrder={(names) => void hosts.reorderWorkspaces(names)}
                  onDissolveWorkspace={(name) => void hosts.dissolveWorkspace(name)}
                  onMove={(list, target) => hosts.moveToWorkspace(list, target)}
                  keys={keys}
                  identities={identities}
                  onReorder={(ids, reset) => hosts.reorderHosts(ids, reset)}
                  groupOrder={groupOrder}
                  onGroupOrder={(keys) => void hosts.saveGroupOrder(keys)}
                  onPlace={(list, ws, group, order) => hosts.placeHosts(list, ws, group, order)}
                  onBulkLogin={(list, login) => void hosts.bulkLogin(list, login)}
                  onDeleteMany={hosts.deleteHosts}
                />
              )}
              {section === 'keys' && <Keychain keys={keys} identities={identities} servers={servers} onChanged={refresh} toast={toast} />}
              {section === 'snippets' && <SnippetsPage toast={toast} />}
              {section === 'forwards' && <ForwardsPage servers={servers} toast={toast} />}
              {section === 'knownhosts' && <KnownHostsPage toast={toast} />}
              {section === 'logs' && <LogsPage toast={toast} />}
              {section === 'import' && (
                <ImportPage
                  servers={servers}
                  onRemoveProxmoxImported={hosts.removeImported}
                  onVmware={() => setVmwareOpen(true)}
                  onImport={importFile}
                  identities={identities}
                  keys={keys}
                  workspaces={workspaces}
                  activeWorkspace={activeWorkspace}
                  onProxmoxImported={async () => {
                    await refresh();
                    setWorkspace(''); // "All" shows everything new right away, even if it ended up in other workspaces
                    goTo('hosts');
                  }}
                  toast={toast}
                />
              )}
              {section === 'mcp' && <McpPage toast={toast} workspaces={workspaces} />}
              {section === 'cloud' && <SourcePage info={sourceInfo} status={sourceStatus} onChanged={refresh} onReplaced={() => void lock()} toast={toast} />}
              {section === 'settings' && <SettingsPage onLock={() => void lock()} onCleared={afterVaultCleared} toast={toast} />}
            </div>

            {active === HOME && section === 'hosts' && panelEl}
          </div>
        </div>

        <SessionViews tabs={tabState} servers={servers} byId={byId} open={open} duplicate={duplicate} openPanel={openPanel} goTo={goTo} toast={toast} />
      </div>

      {drawerOpen && panelEl}

      {mpwPrompt !== null && (
        <PromptDialog
          title="mRemoteNG master password"
          label="This file uses a custom master password. Enter it to import the saved passwords."
          confirmLabel="Import"
          secret
          onClose={() => setMpwPrompt(null)}
          onSubmit={(pw) => {
            const text = mpwPrompt;
            setMpwPrompt(null);
            void importFile('mremoteng', undefined, text, pw);
          }}
        />
      )}

      {sourceStatus.state === 'conflict' && !conflictHidden && sourceInfo?.configured && (
        <SourceConflictDialog
          mode={sourceInfo.mode}
          message={sourceStatus.message}
          onLater={() => setConflictHidden(true)}
          onDone={refresh}
          onReplaced={() => void lock()}
        />
      )}

      {paletteOpen && (
        <CommandPalette
          servers={[...servers, ...shellHosts]}
          openServerIds={openServerIds}
          onOpen={(s, forceNew) => void open(s, forceNew)}
          onAction={onPaletteAction}
          onClose={() => setPaletteOpen(false)}
        />
      )}

      {active === HOME && savedTabs.offered.length > 0 && <RestoreTabs names={savedTabs.offered} onRestore={savedTabs.restore} onDismiss={savedTabs.dismiss} />}
      {toastsEl}
      {!isNative && <div className="devbadge">Browser mock (unencrypted)</div>}
    </div>
  );
}
