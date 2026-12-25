import { useCallback, useEffect, useRef, useState } from 'react';
import { api, getPlatform, isNative, onEvent, type HostDiagnosis, type Rect } from './bridge';
import { HostUnreachable } from './HostCheck';
import type { MenuRect } from './ContextMenu';
import { useRdpToolbar } from './RdpToolbar';
import { RdpWebView } from './RdpWebView';
import { SessionFrame } from './SessionFrame';
import type { Server, SessionStatus } from './types';

/**
 * RDP session. The remote desktop is drawn by the native Windows RDP control, which the host places exactly
 * over the placeholder area (.rdp-box). That is why this element reports its position and
 * size (in real pixels) to the host, and whether it should be visible right now.
 */
type RdpProps = {
  tabId: string;
  server: Server;
  active: boolean;
  reconnectKey: number;
  onStatus: (tabId: string, status: SessionStatus) => void;
  onReconnect: () => void;
  onDuplicate: () => void;
  onEdit: () => void;
};

/** Linux draws RDP in the UI (IronRDP); Windows hosts the native control. */
export function RdpView(props: RdpProps) {
  const [platform, setPlatform] = useState<string | null>(null);
  useEffect(() => {
    void getPlatform().then((p) => setPlatform(p.platform));
  }, []);
  if (platform === null) return null;
  return platform !== 'windows' ? <RdpWebView {...props} /> : <RdpNativeView {...props} />;
}

function RdpNativeView({
  tabId,
  server,
  active,
  reconnectKey,
  onStatus,
  onReconnect,
  onDuplicate,
  onEdit,
}: {
  tabId: string;
  server: Server;
  active: boolean;
  reconnectKey: number;
  onStatus: (tabId: string, status: SessionStatus) => void;
  onReconnect: () => void;
  onDuplicate: () => void;
  onEdit: () => void;
}) {
  const boxRef = useRef<HTMLDivElement>(null);
  const [status, setStatusState] = useState<SessionStatus>('connecting');
  const [message, setMessage] = useState('');
  const [diagnosis, setDiagnosis] = useState<HostDiagnosis | null>(null);
  const showNative = useRef(false);
  const [menuOpen, setMenuOpen] = useState(false);
  const menuRect = useRef<MenuRect | null>(null);
  const [fullscreen, setFullscreen] = useState(false);
  const [note, setNote] = useState('');
  const activeRef = useRef(active);
  activeRef.current = active;

  const setStatus = useCallback(
    (s: SessionStatus, msg = '') => {
      setStatusState(s);
      setMessage(msg);
      onStatus(tabId, s);
    },
    [onStatus, tabId],
  );

  const rect = useCallback((): Rect | null => {
    const el = boxRef.current;
    if (!el) return null;
    const r = el.getBoundingClientRect();
    const d = window.devicePixelRatio || 1;
    if (r.width < 10 || r.height < 10) return null;
    return { x: Math.round(r.left * d), y: Math.round(r.top * d), w: Math.round(r.width * d), h: Math.round(r.height * d) };
  }, []);

  const pushLayout = useCallback(() => {
    const r = rect();
    const visible = activeRef.current && showNative.current;
    const m = menuRect.current;
    const d = window.devicePixelRatio || 1;
    const cutout = m && { x: Math.floor(m.left * d), y: Math.floor(m.top * d), w: Math.ceil(m.width * d), h: Math.ceil(m.height * d), radius: Math.round(m.radius * d) };
    if (r) void api.rdpLayout(tabId, r, visible, cutout).catch(() => undefined);
    else if (!visible) void api.rdpLayout(tabId, { x: 0, y: 0, w: 1, h: 1 }, false).catch(() => undefined);
  }, [rect, tabId]);

  // Open / reopen the session
  useEffect(() => {
    if (!isNative) {
      setStatus('error', 'RDP only works in the Windows app.');
      return;
    }
    let cancelled = false;
    let connected = false;
    setDiagnosis(null);
    setFullscreen(false);
    setStatus('connecting');
    showNative.current = true;

    // Open only after the layout, so the control is created in the right size right away.
    const raf = requestAnimationFrame(() => {
      const r = rect() ?? { x: 0, y: 0, w: 1024, h: 768 };
      api.rdpOpen(tabId, server.id, r).catch((err: Error) => {
        if (cancelled) return;
        showNative.current = false;
        setStatus('error', err.message);
      });
    });

    // The Windows control tries for a long time and then only says that it failed: ask at the same time whether the host is there.
    api
      .hostDiagnose(server.id)
      .then((d) => {
        if (cancelled || connected || (d.state !== 'down' && d.state !== 'closed')) return;
        showNative.current = false;
        setDiagnosis(d);
        setStatus('error', d.message);
        pushLayout();
        void api.rdpClose(tabId).catch(() => undefined);
      })
      .catch(() => undefined);

    const off = onEvent((e) => {
      if (cancelled) return;
      if (e.event === 'rdp.fullscreen' && e.sessionId === tabId) {
        setFullscreen(e.active);
        if (!e.active) pushLayout();
        return;
      }
      if (e.event !== 'rdp.status' || e.sessionId !== tabId) return;
      if (e.state === 'connected') {
        connected = true;
        setStatus('connected');
      }
      else if (e.state === 'connecting') setStatus('connecting');
      else {
        // Hide the control so the message underneath becomes visible.
        showNative.current = false;
        setStatus('closed', e.message);
        pushLayout();
      }
    });

    return () => {
      cancelled = true;
      cancelAnimationFrame(raf);
      off();
      void api.rdpClose(tabId).catch(() => undefined);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tabId, reconnectKey]);

  // Keep position/size/visibility up to date
  useEffect(() => {
    if (!isNative) return;
    pushLayout();
    const ro = new ResizeObserver(() => pushLayout());
    if (boxRef.current) ro.observe(boxRef.current);
    window.addEventListener('resize', pushLayout);
    return () => {
      ro.disconnect();
      window.removeEventListener('resize', pushLayout);
    };
  }, [pushLayout, active, status]);

  useEffect(() => {
    if (!note) return;
    const t = window.setTimeout(() => setNote(''), 6000);
    return () => window.clearTimeout(t);
  }, [note]);

  const fail = (e: Error) => setNote(e.message);
  const typeClipboard = async () => {
    const text = await navigator.clipboard.readText().catch(() => null);
    if (text === null) return setNote('The clipboard could not be read.');
    if (!text) return;
    const { skipped } = await api.rdpType(tabId, text);
    if (skipped > 0) setNote(`${skipped} character${skipped === 1 ? '' : 's'} left out: not on your keyboard.`);
  };
  const toolbar = useRdpToolbar({
    connected: status === 'connected',
    fullscreen,
    onFullscreen: () => void api.rdpFullscreen(tabId).catch(fail),
    onKey: (id) => void api.rdpKeys(tabId, id).catch(fail),
    onType: () => void typeClipboard().catch(fail),
    onExternal: () => void api.rdpExternal(server.id).catch(fail),
    onMenuRect: (r) => {
      menuRect.current = r;
      setMenuOpen(r !== null);
      pushLayout();
    },
  });

  return (
    <SessionFrame
      variant="bar"
      server={server}
      status={status}
      onReconnect={onReconnect}
      onDuplicate={onDuplicate}
      onEdit={onEdit}
      extraActions={
        <>
          {note && <span className="rdp-bar-note">{note}</span>}
          {toolbar.buttons}
        </>
      }
    >
      <div className={'rdp-box' + (menuOpen && status === 'connected' ? ' menu-open' : '')} ref={boxRef}>
        {status !== 'connected' && (
          <div className="overlay-msg">
            {status === 'connecting' && <div className="muted">Connecting to {server.host} …</div>}
            {diagnosis && status !== 'connecting' && <HostUnreachable diagnosis={diagnosis} onRetry={onReconnect} />}
            {!diagnosis && (status === 'error' || status === 'closed') && (
              <>
                <div className={status === 'error' ? 'error' : 'muted'}>{message || 'Disconnected.'}</div>
                {isNative && (
                  <button className="primary" onClick={onReconnect}>
                    Reconnect
                  </button>
                )}
              </>
            )}
          </div>
        )}
      </div>
      {toolbar.menu}
    </SessionFrame>
  );
}
