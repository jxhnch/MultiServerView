import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { api, onEvent, type Rect } from './bridge';
import { IconArrowLeft, IconArrowRight, IconGlobe, IconRefresh } from './Icons';
import { SessionFrame } from './SessionFrame';
import { canGo, move, report, reportUnknown, startHistory, visit, type WebHistory } from './webHistory';
import type { Server, SessionStatus } from './types';

/**
 * Integrated browser: the page of a device (firewall, Proxmox, ...) in a tab.
 * Windows: a real browser control that the host places exactly over the area below the address bar (.web-box), so this view
 * only reports position, size and visibility. Linux and macOS: the host serves the page through a local proxy and it is shown in a
 * frame. The page reports its address (WebRewriter.NavigationJs), the history is kept here and the host is asked for every address.
 */
export function WebView({
  tabId,
  server,
  active,
  reconnectKey,
  onStatus,
  onReconnect,
  onDuplicate,
  onEdit,
  onCorrected,
}: {
  /** The app found that another address works and saved it. */
  onCorrected: (server: Server, address: string) => void;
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
  const frameRef = useRef<HTMLIFrameElement>(null);
  const [mode, setMode] = useState<'native' | 'frame' | null>(null);
  const [frameUrl, setFrameUrl] = useState('');
  const [status, setStatusState] = useState<SessionStatus>('connecting');
  const [message, setMessage] = useState('');
  const [address, setAddress] = useState('');
  const [typing, setTyping] = useState<string | null>(null);
  const [history, setHistory] = useState({ back: false, forward: false });
  const activeRef = useRef(active);
  activeRef.current = active;
  const failed = useRef(false);
  const [trail, setTrail] = useState<WebHistory>(() => startHistory(''));
  const [notice, setNotice] = useState('');
  /** A link in the page that leaves the device. */
  const [outside, setOutside] = useState('');
  /** Origin of the local proxy and of the device it shows. */
  const origins = useRef({ proxy: '', device: '' });
  /** The document in the frame has not reported its address. */
  const [silent, setSilent] = useState(true);
  const silentRef = useRef(true);
  const navigation = useRef(0);
  const start = useRef('');

  const setStatus = (s: SessionStatus, msg = '') => {
    failed.current = s === 'error';
    setStatusState(s);
    setMessage(msg);
    onStatus(tabId, s);
  };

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
    const visible = activeRef.current && !failed.current;
    void api.webLayout(tabId, r ?? { x: 0, y: 0, w: 1, h: 1 }, visible && r !== null).catch(() => undefined);
  }, [rect, tabId]);

  // Open / reopen
  useEffect(() => {
    let cancelled = false;
    setStatus('connecting');
    setMode(null);
    setFrameUrl('');
    setAddress('');
    setTyping(null);
    setNotice('');
    setTrail(startHistory(''));
    setOutside('');
    origins.current = { proxy: '', device: '' };
    silentRef.current = true;
    navigation.current++;

    const off = onEvent((e) => {
      if (cancelled || e.event !== 'web.status' || e.sessionId !== tabId) return;
      if (e.url) setAddress(e.url);
      setHistory({ back: e.canGoBack, forward: e.canGoForward });
      if (e.state === 'connected' || e.state === 'connecting') setStatus(e.state);
      else if (e.state === 'error') setStatus('error', e.message);
    });

    const raf = requestAnimationFrame(() => {
      api
        .webOpen(server.id, tabId, rect() ?? { x: 0, y: 0, w: 1024, h: 768 })
        .then(({ native, url, address: first, origin, correction }) => {
          if (correction) onCorrected(server, correction);
          if (cancelled) return;
          setMode(native ? 'native' : 'frame');
          if (native) setAddress(url);
          else if (url) {
            origins.current = { proxy: new URL(url).origin, device: origin };
            start.current = first;
            setTrail(startHistory(first));
            setFrameUrl(url);
          }
        })
        .catch((e: Error) => {
          if (!cancelled) setStatus('error', e.message);
        });
    });

    return () => {
      cancelled = true;
      cancelAnimationFrame(raf);
      off();
      void api.webClose(tabId).catch(() => undefined);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [server.id, tabId, reconnectKey]);

  // Keep position, size and visibility of the native browser up to date
  useEffect(() => {
    if (mode !== 'native') return;
    pushLayout();
    const ro = new ResizeObserver(() => pushLayout());
    if (boxRef.current) ro.observe(boxRef.current);
    window.addEventListener('resize', pushLayout);
    return () => {
      ro.disconnect();
      window.removeEventListener('resize', pushLayout);
    };
  }, [mode, pushLayout, active, status]);

  const openExternal = useCallback(
    (url: string) => {
      setOutside('');
      void api.webOpenExternal(tabId, url).catch((e: Error) => setNotice(e.message));
    },
    [tabId],
  );

  /** Shows an address of the device in the frame, another site in the system browser. Replacing keeps the shared history of the window free of our own steps. */
  const navigate = useCallback(
    (url: string, typed: boolean, next: (h: WebHistory, address: string) => WebHistory) => {
      const mine = ++navigation.current;
      setNotice('');
      setOutside('');
      api
        .webNavigate(tabId, url, typed)
        .then((page) => {
          const target = frameRef.current?.contentWindow;
          if (mine !== navigation.current || !target) return;
          if (!page.url) {
            openExternal(page.address);
            setNotice('This address is not on this host. It was opened in the system browser.');
            return;
          }
          silentRef.current = true;
          setSilent(false);
          setTrail((h) => next(h, page.address));
          target.location.replace(page.url);
        })
        .catch((e: Error) => {
          if (mine === navigation.current) setNotice(e.message);
        });
    },
    [tabId, openExternal],
  );

  useEffect(() => {
    if (mode !== 'frame') return;
    const onMessage = (e: MessageEvent) => {
      const { proxy, device } = origins.current;
      if (!proxy || e.origin !== proxy || e.source !== frameRef.current?.contentWindow) return;
      const data = e.data as { msv?: unknown; url?: unknown; length?: unknown; load?: unknown } | null;
      if (data?.msv === 'gone') {
        silentRef.current = true;
        return;
      }
      if (typeof data?.url !== 'string') return;
      if (data.msv === 'open') {
        // the page itself must not be able to open the system browser, so the person confirms it
        if (/^https?:\/\//.test(data.url)) setOutside(data.url);
        return;
      }
      if (data.msv !== 'page' || !data.url.startsWith(e.origin + '/')) return;
      const { length, load } = data;
      const shown = device + data.url.slice(e.origin.length);
      if (load === true) {
        silentRef.current = false;
        setSilent(false);
        setOutside('');
      }
      setTrail((h) => report(h, shown, typeof length === 'number' ? length : 0, load === true));
    };
    window.addEventListener('message', onMessage);
    return () => window.removeEventListener('message', onMessage);
  }, [mode]);

  const frameLoaded = () => {
    setStatus('connected');
    // the report of a short page can arrive just after its load event
    const mine = navigation.current;
    setTimeout(() => {
      if (!silentRef.current || mine !== navigation.current) return;
      setSilent(true);
      setTrail(reportUnknown);
    }, 150);
  };

  const current = trail.entries[trail.index] ?? '';
  const shownAddress = mode === 'native' ? address : silent && !trail.pending ? '' : current;
  const can = mode === 'native' ? history : { back: canGo(trail, -1), forward: canGo(trail, 1) };

  const step = (by: -1 | 1) => {
    const url = trail.entries[trail.index + by];
    if (mode === 'native') command(by < 0 ? 'back' : 'forward');
    else if (url) navigate(url, false, (h) => move(h, by));
  };

  const home = () => {
    if (mode === 'native') {
      setStatus('connecting');
      command('home');
    } else if (start.current) navigate(start.current, false, visit);
  };

  const command = (c: 'back' | 'forward' | 'reload' | 'home' | 'go' | 'external', url = '') => void api.webCommand(tabId, c, url).catch(() => undefined);

  const go = (e: FormEvent) => {
    e.preventDefault();
    if (typing !== null && mode === 'frame') navigate(typing, true, visit);
    else if (typing !== null) {
      setStatus('connecting');
      command('go', typing);
    }
    setTyping(null);
    (document.activeElement as HTMLElement | null)?.blur();
  };

  const reload = () => {
    if (mode === 'native') {
      setStatus('connecting');
      command('reload');
    } else if (current) navigate(current, false, (h) => ({ ...h, pending: true }));
  };

  return (
    <SessionFrame
      server={server}
      status={status}
      variant="bar"
      extraActions={
        <button title="Open in the system browser" onClick={() => (mode === 'native' ? command('external') : openExternal(current))}>
          <IconGlobe size={15} />
        </button>
      }
      onReconnect={onReconnect}
      onDuplicate={onDuplicate}
      onEdit={onEdit}
    >
      <div className="web-view">
        {mode !== null && (
          <div className="web-nav">
            <button title="Back" disabled={!can.back} onClick={() => step(-1)}>
              <IconArrowLeft size={15} />
            </button>
            <button title="Forward" disabled={!can.forward} onClick={() => step(1)}>
              <IconArrowRight size={15} />
            </button>
            <button title="Reload" disabled={mode === 'frame' && !current} onClick={reload}>
              <IconRefresh size={15} />
            </button>
            <button title="Start page of this host" onClick={home}>
              <IconGlobe size={15} />
            </button>
            <form onSubmit={go}>
              <input
                aria-label="Address"
                spellCheck={false}
                placeholder={mode === 'frame' && silent && !trail.pending ? 'The address of this page is not known' : ''}
                value={typing ?? shownAddress}
                onFocus={(e) => e.target.select()}
                onChange={(e) => setTyping(e.target.value)}
                onBlur={() => setTyping(null)}
              />
            </form>
            {outside && (
              <button className="web-outside" title={outside} onClick={() => openExternal(outside)}>
                Open {new URL(outside).host} in the system browser
              </button>
            )}
            {notice && (
              <span className="web-notice" role="alert">
                {notice}
              </span>
            )}
          </div>
        )}
        <div className="web-box" ref={boxRef}>
          {mode === 'frame' && frameUrl && (
            <iframe
              ref={frameRef}
              key={frameUrl}
              className="web-frame"
              src={frameUrl}
              title={server.name}
              sandbox="allow-scripts allow-forms allow-same-origin allow-downloads allow-modals allow-popups"
              allow="clipboard-write; fullscreen"
              onLoad={frameLoaded}
            />
          )}
          {status === 'error' && (
            <div className="web-error">
              <strong>Could not open the page</strong>
              <p>{message}</p>
            </div>
          )}
        </div>
      </div>
    </SessionFrame>
  );
}
