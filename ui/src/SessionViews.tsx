import { lazy, Suspense, useRef } from 'react';
import { panesOf, type Section, type ToastFn } from './appState';
import { RdpView } from './RdpView';
import { SessionCloseContext } from './SessionFrame';
import { SftpView } from './SftpView';
import { SplitView } from './SplitView';
import { TerminalPool, TerminalSlot } from './TerminalPool';
import { isTerminalProtocol, type Server } from './types';
import type { Tabs } from './useTabs';
import { WebView } from './WebView';

const TerminalView = lazy(() => import('./TerminalView').then((m) => ({ default: m.TerminalView })));
const VncView = lazy(() => import('./VncView').then((m) => ({ default: m.VncView })));

interface Props {
  tabs: Tabs;
  servers: Server[];
  byId: Map<string, Server>;
  open: (s: Server, forceNew?: boolean, kind?: 'session' | 'sftp') => Promise<void>;
  duplicate: (id: string) => void;
  openPanel: (s: Server) => void;
  goTo: (s: Section) => void;
  toast: ToastFn;
}

/** The content of all open tabs. They stay mounted, only the active one is shown. */
export function SessionViews({ tabs: { tabs, setTabs, statuses, active, setStatus, closeTab, reconnect, popOut }, servers, byId, open, duplicate, openPanel, goTo, toast }: Props) {
  const terminals = useRef(new Map<string, HTMLDivElement>());
  const senders = useRef(new Map<string, (text: string) => void>());

  return (
    <>
      {[...tabs].sort((a, b) => a.id.localeCompare(b.id)).map((t) => {
        if (t.kind === 'split') {
          return (
            <div key={t.id} className={'view' + (active === t.id ? ' on' : '')}>
              <SplitView
                panes={t.panes ?? []}
                byId={byId}
                statuses={statuses}
                nodes={terminals.current}
                broadcast={!!t.broadcast}
                onBroadcast={(on) => setTabs((prev) => prev.map((x) => (x.id === t.id ? { ...x, broadcast: on } : x)))}
                onReconnect={(pane) => setTabs((prev) => prev.map((x) => (x.id === t.id ? { ...x, panes: x.panes!.map((p) => (p.id === pane ? { ...p, reconnectKey: p.reconnectKey + 1 } : p)) } : x)))}
                onClosePane={(pane) => setTabs((prev) => prev.map((x) => (x.id === t.id ? { ...x, panes: x.panes!.filter((p) => p.id !== pane) } : x)))}
                onPopOut={(pane) => popOut(t.id, pane)}
                onEdit={openPanel}
              />
            </div>
          );
        }
        const s = byId.get(t.serverId);
        if (!s) return null;
        const common = {
          tabId: t.id,
          server: s,
          active: active === t.id,
          reconnectKey: t.reconnectKey,
          onStatus: setStatus,
          onReconnect: () => reconnect(t.id),
          onDuplicate: () => duplicate(t.id),
          onEdit: () => openPanel(s),
        };
        return (
          <div key={t.id} className={'view' + (active === t.id ? ' on' : '')}>
            <SessionCloseContext.Provider value={() => closeTab(t.id)}>
            {t.kind === 'sftp' && <SftpView {...common} servers={servers} />}
            {t.kind === 'session' && isTerminalProtocol(s.protocol) && <TerminalSlot nodes={terminals.current} id={t.id} />}
            {t.kind === 'session' && s.protocol === 'vnc' && <Suspense fallback={null}><VncView {...common} /></Suspense>}
            {t.kind === 'session' && s.protocol === 'rdp' && <RdpView {...common} />}
            {t.kind === 'session' && s.protocol === 'web' && (
              <WebView
                {...common}
                onCorrected={(host, address) =>
                  toast(
                    `${host.name}: address corrected to ${address}` +
                      (address.startsWith('http://') ? ' (not encrypted: the password travels in clear text)' : ''),
                    address.startsWith('http://') ? 'error' : 'ok',
                  )
                }
              />
            )}
            </SessionCloseContext.Provider>
          </div>
        );
      })}
      <TerminalPool
        nodes={terminals.current}
        items={tabs.flatMap((t) => {
          if (t.kind === 'sftp') return [];
          return panesOf(t).flatMap((pane) => {
            const s = byId.get(pane.serverId);
            if (!s || !isTerminalProtocol(s.protocol)) return [];
            const inSplit = t.kind === 'split';
            return [
              {
                id: pane.id,
                content: (
                  <SessionCloseContext.Provider value={() => closeTab(t.id)}>
                    <Suspense fallback={null}>
                      <TerminalView
                        tabId={pane.id}
                        server={s}
                        active={active === t.id}
                        reconnectKey={pane.reconnectKey}
                        onStatus={setStatus}
                        onReconnect={() =>
                          inSplit
                            ? setTabs((prev) => prev.map((x) => (x.id === t.id ? { ...x, panes: x.panes!.map((p) => (p.id === pane.id ? { ...p, reconnectKey: p.reconnectKey + 1 } : p)) } : x)))
                            : reconnect(t.id)
                        }
                        onDuplicate={() => duplicate(t.id)}
                        onEdit={() => openPanel(s)}
                        onOpenSftp={() => void open(s, false, 'sftp')}
                        onManageSnippets={() => goTo('snippets')}
                        bare={inSplit}
                        place={t.id}
                        registerSender={(fn) => (fn ? senders.current.set(pane.id, fn) : senders.current.delete(pane.id))}
                        onUserInput={(data) => {
                          if (!inSplit || !t.broadcast) return;
                          for (const other of t.panes ?? []) if (other.id !== pane.id) senders.current.get(other.id)?.(data);
                        }}
                      />
                    </Suspense>
                  </SessionCloseContext.Provider>
                ),
              },
            ];
          });
        })}
      />
    </>
  );
}
