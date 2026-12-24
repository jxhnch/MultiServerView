import { useCallback, useEffect, useRef, useState } from 'react';
import { api, type HostDiagnosis } from './bridge';
import { ContextMenu, type MenuItem } from './ContextMenu';
import { canvasToPng, parseKeys, pointerEvent, registerScreen, sleep, wheelEvent, charKey, type KeyDef, type MouseButton } from './mcpScreens';
import { HostUnreachable } from './HostCheck';
import { installRemoteKeys, keyboardLayoutId, SPECIAL_KEYS, sendSpecialKey, typeText } from './rdpInput';
import { SessionFrame } from './SessionFrame';
import { getUiSettings, onUiSettings, setUiSettings, type UiSettings } from './uiSettings';
import type { Server, SessionStatus } from './types';

const RETRY_SECONDS = [1, 2, 3, 5, 8, 12, 20, 30];
const NO_RETRY = /^(Authentication failed|Access denied|This host has no saved password)/;

/** How big the remote desktop is made: the window size, scaled by the quality setting (Retina = real pixels). */
function desktopSize(box: HTMLElement, quality: UiSettings['rdpQuality']): { width: number; height: number; scale: number } {
  const r = box.getBoundingClientRect();
  const ratio = window.devicePixelRatio || 1;
  const factor = quality === 'fast' ? 0.67 : quality === 'sharp' ? Math.min(ratio, 2) : 1;
  // xrdp and some servers need a width that is a multiple of 4
  return {
    width: Math.max(640, Math.round(r.width * factor) & ~3),
    height: Math.max(480, Math.round(r.height * factor)),
    scale: quality === 'sharp' && ratio > 1 ? Math.round(Math.min(ratio, 2) * 100) : 100,
  };
}

/**
 * RDP session drawn by the UI itself (IronRDP/WebAssembly in a canvas). Used where the native Windows RDP control
 * does not exist (Linux, macOS). The host only provides a local WebSocket proxy that does TCP + TLS for the page.
 */
export function RdpWebView({
  tabId,
  server,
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
  const statusRef = useRef<SessionStatus>('connecting');
  const uiRef = useRef<any>(null);
  const elementRef = useRef<HTMLElement | null>(null);
  const providerRef = useRef<any>(null);
  const onReconnectRef = useRef(onReconnect);
  onReconnectRef.current = onReconnect;
  const lostRef = useRef(false);
  const attemptRef = useRef(0);
  const [retry, setRetry] = useState<{ attempt: number; seconds: number } | null>(null);
  const [menu, setMenu] = useState<{ x: number; y: number } | null>(null);
  const [fullscreen, setFullscreen] = useState(false);
  const [dropping, setDropping] = useState(false);
  const [note, setNote] = useState('');
  const settings = useSettings();

  const applySize = useCallback((quality: UiSettings['rdpQuality']) => {
    const box = boxRef.current;
    const ui = uiRef.current;
    if (!box || !ui) return;
    const size = desktopSize(box, quality);
    if (box.getBoundingClientRect().width < 100) return;
    try {
      ui.resize(size.width, size.height, size.scale);
    } catch {
      /* the server does not support resizing */
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    let ui: any = null;
    let element: HTMLElement | null = null;
    let resizeTimer: number | undefined;
    let retryTimer: number | undefined;
    let unregister: (() => void) | undefined;
    let removeKeys: (() => void) | undefined;
    let removeDrop: (() => void) | undefined;
    const setStatus = (s: SessionStatus, msg = '') => {
      if (cancelled) return;
      statusRef.current = s;
      setStatusState(s);
      setMessage(msg);
      onStatus(tabId, s);
    };
    const scheduleRetry = (reason: string) => {
      if (cancelled || !getUiSettings().rdpAutoReconnect || !lostRef.current || NO_RETRY.test(reason)) return;
      const attempt = attemptRef.current;
      if (attempt >= RETRY_SECONDS.length) return;
      attemptRef.current = attempt + 1;
      let left = RETRY_SECONDS[attempt];
      setRetry({ attempt: attempt + 1, seconds: left });
      retryTimer = window.setInterval(() => {
        left -= 1;
        if (left <= 0) {
          window.clearInterval(retryTimer);
          setRetry(null);
          onReconnectRef.current();
        } else setRetry({ attempt: attempt + 1, seconds: left });
      }, 1000);
    };
    setRetry(null);
    setDiagnosis(null);
    setStatus('connecting');

    api
      .hostDiagnose(server.id)
      .then((d) => {
        if (cancelled || statusRef.current === 'connected' || (d.state !== 'down' && d.state !== 'closed')) return;
        setDiagnosis(d);
        if (statusRef.current === 'connecting') setStatus('error', d.message);
      })
      .catch(() => undefined);

    const box = boxRef.current!;
    const ro = new ResizeObserver(() => {
      window.clearTimeout(resizeTimer);
      resizeTimer = window.setTimeout(() => applySize(getUiSettings().rdpQuality), 300);
    });
    ro.observe(box);

    let lastTick = Date.now();
    const wakeTimer = window.setInterval(() => {
      const now = Date.now();
      const slept = now - lastTick > 8000;
      lastTick = now;
      if (slept && statusRef.current === 'connected' && getUiSettings().rdpAutoReconnect) {
        lostRef.current = true;
        attemptRef.current = 0;
        try {
          ui?.shutdown();
        } catch {
          /* already closed */
        }
        window.setTimeout(() => !cancelled && onReconnectRef.current(), 800);
      }
    }, 2000);
    const onOnline = () => {
      if (statusRef.current !== 'connected' && lostRef.current && getUiSettings().rdpAutoReconnect) {
        window.clearInterval(retryTimer);
        setRetry(null);
        onReconnectRef.current();
      }
    };
    window.addEventListener('online', onOnline);

    void (async () => {
      try {
        const [{ Backend, init, displayControl, credentialsCallback, enableCredssp, keyboardLayout, RdpFileTransferProvider }] = await Promise.all([import('@devolutions/iron-remote-desktop-rdp'), import('@devolutions/iron-remote-desktop')]);
        await init('warn');
        if (cancelled) return;

        const [info, hostSettings] = await Promise.all([api.rdpWeb(tabId, server.id), api.settingsGet().catch(() => null)]);
        if (cancelled) return;
        if (!info.password) throw new Error('This host has no saved password. Edit the host and enter one to connect inside the app.');

        element = document.createElement('iron-remote-desktop');
        element.setAttribute('scale', 'fit');
        element.setAttribute('flexcenter', 'true');
        (element as any).module = Backend;
        element.style.cssText = 'display:block;width:100%;height:100%';
        box.appendChild(element);
        elementRef.current = element;

        ui = await new Promise<any>((resolve) => element!.addEventListener('ready', (e) => resolve((e as CustomEvent).detail.irgUserInteraction), { once: true }));
        if (cancelled) return;
        uiRef.current = ui;

        const size = desktopSize(box, getUiSettings().rdpQuality);
        const config = ui
          .configBuilder()
          .withDestination(`${info.host}:${server.port || 3389}`)
          .withProxyAddress(info.url)
          .withAuthToken('local')
          .withDesktopSize({ width: size.width, height: size.height })
          .withExtension(displayControl(true))
          .withExtension(credentialsCallback(() => ({ username: info.username, password: info.password, domain: info.domain || undefined })))
          // Offering CredSSP keeps IronRDP from asking for an automatic logon, so xrdp would show its login window
          .withExtension(enableCredssp(info.credssp))
          .withExtension(keyboardLayout(keyboardLayoutId(info.keyboardLayout)))
          .build();
        const clipboard = hostSettings ? hostSettings.rdpClipboard : false;
        if (clipboard && getUiSettings().rdpFileDrop) {
          const provider = new RdpFileTransferProvider();
          ui.enableFileTransfer(provider);
          providerRef.current = provider;
        } else providerRef.current = null;
        ui.setEnableClipboard(clipboard);
        const session = await ui.connect(config);
        if (cancelled) {
          try {
            ui.shutdown();
          } catch {
            /* already shut down */
          }
          return;
        }
        ui.setVisibility(true);
        lostRef.current = true;
        attemptRef.current = 0;
        setDiagnosis(null);
        setStatus('connected');
        if (size.scale !== 100) applySize(getUiSettings().rdpQuality);
        removeKeys = installRemoteKeys(element);
        removeDrop = installDrop(box, providerRef.current, ui, setDropping, setNote);
        unregister = registerRemoteScreen(tabId, server.id, server.name, () => statusRef.current, () => element, ui);
        void session.run().then(
          (end: { reason: () => string }) => {
            setStatus('closed', end.reason());
            scheduleRetry(end.reason());
          },
          (err: unknown) => {
            setStatus('closed', describe(err));
            scheduleRetry(describe(err));
          },
        );
      } catch (err) {
        const text = describe(err);
        setStatus('error', text);
        scheduleRetry(text);
      }
    })();

    return () => {
      cancelled = true;
      unregister?.();
      removeKeys?.();
      removeDrop?.();
      ro.disconnect();
      window.removeEventListener('online', onOnline);
      window.clearInterval(wakeTimer);
      window.clearInterval(retryTimer);
      window.clearTimeout(resizeTimer);
      try {
        ui?.shutdown();
      } catch {
        /* already closed */
      }
      element?.remove();
      uiRef.current = null;
      elementRef.current = null;
      void api.rdpClose(tabId).catch(() => undefined);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tabId, reconnectKey]);

  useEffect(() => {
    if (!fullscreen) return;
    void api.windowCommand('fullscreen').catch(() => undefined);
    return () => void api.windowCommand('fullscreen').catch(() => undefined);
  }, [fullscreen]);

  useEffect(() => {
    if (!note) return;
    const t = window.setTimeout(() => setNote(''), 6000);
    return () => window.clearTimeout(t);
  }, [note]);

  const connected = status === 'connected';
  const setQuality = (q: UiSettings['rdpQuality']) => {
    setUiSettings({ rdpQuality: q });
    applySize(q);
  };
  const items = (): MenuItem[] => [
    ...SPECIAL_KEYS.map((k, i) => ({
      label: k.hint ? `${k.label}   (${k.hint})` : k.label,
      disabled: !connected,
      separator: i === 2,
      onClick: () => void sendSpecialKey(uiRef.current, elementRef.current, k.id),
    })),
    {
      label: 'Type the clipboard as key presses',
      disabled: !connected,
      separator: true,
      onClick: () =>
        void navigator.clipboard
          ?.readText()
          .then((t) => (t ? typeText(uiRef.current, elementRef.current, t) : undefined))
          .catch(() => setNote('The clipboard could not be read.')),
    },
    ...(['fast', 'balanced', 'sharp'] as const).map((q, i) => ({
      label: `${settings.rdpQuality === q ? '✓ ' : '    '}${q === 'fast' ? 'Fast (fewer pixels)' : q === 'balanced' ? 'Balanced' : 'Sharp (Retina)'}`,
      disabled: !connected,
      separator: i === 0,
      onClick: () => setQuality(q),
    })),
    { label: fullscreen ? 'Leave full screen' : 'Full screen', separator: true, onClick: () => setFullscreen((f) => !f) },
  ];
  const openMenu = (e: React.MouseEvent) => {
    const r = (e.currentTarget as HTMLElement).getBoundingClientRect();
    setMenu({ x: r.left, y: r.bottom + 4 });
  };

  const actions = (
    <>
      <button title="Special keys, quality and more" onClick={openMenu}>
        Remote ▾
      </button>
      <button title="Full screen" onClick={() => setFullscreen((f) => !f)} disabled={!connected}>
        ⤢
      </button>
    </>
  );

  return (
    <SessionFrame variant="bar" server={server} status={status} extraActions={actions} onReconnect={onReconnect} onDuplicate={onDuplicate} onEdit={onEdit}>
      <div className={'rdp-box rdp-web' + (fullscreen ? ' fs' : '')} ref={boxRef}>
        {fullscreen && (
          <div className="rdp-fs-bar">
            <button onClick={openMenu}>Remote ▾</button>
            <button onClick={() => setFullscreen(false)}>Leave full screen</button>
          </div>
        )}
        {dropping && <div className="rdp-drop">Drop files to copy them to the remote PC</div>}
        {note && <div className="rdp-note">{note}</div>}
        {status !== 'connected' && (
          <div className="overlay-msg">
            {status === 'connecting' && <div className="muted">Connecting to {server.host} …</div>}
            {(status === 'error' || status === 'closed') && (
              <>
                {diagnosis ? (
                  <HostUnreachable diagnosis={diagnosis} onRetry={onReconnect} />
                ) : (
                  <div className={status === 'error' ? 'error' : 'muted'}>{message || 'Disconnected.'}</div>
                )}
                {retry && (
                  <div className="muted">
                    Reconnecting in {retry.seconds} s (attempt {retry.attempt} of {RETRY_SECONDS.length})
                  </div>
                )}
                {!diagnosis && (
                  <button className="primary" onClick={onReconnect}>
                    {retry ? 'Reconnect now' : 'Reconnect'}
                  </button>
                )}
              </>
            )}
          </div>
        )}
      </div>
      {menu && <ContextMenu x={menu.x} y={menu.y} items={items()} onClose={() => setMenu(null)} />}
    </SessionFrame>
  );
}

function useSettings(): UiSettings {
  const [s, setS] = useState(getUiSettings());
  useEffect(() => onUiSettings(setS), []);
  return s;
}

/** Files dropped on the remote screen are offered to the remote PC as copied files; Ctrl+V there pastes them. */
function installDrop(box: HTMLElement, provider: any, ui: any, setDropping: (v: boolean) => void, setNote: (s: string) => void): () => void {
  if (!provider) return () => undefined;
  const hasFiles = (e: DragEvent) => Array.from(e.dataTransfer?.types ?? []).includes('Files');
  const over = (e: DragEvent) => {
    if (!hasFiles(e)) return;
    e.preventDefault();
    setDropping(true);
  };
  const leave = (e: DragEvent) => {
    if (e.target === box || !box.contains(e.relatedTarget as Node | null)) setDropping(false);
  };
  const drop = (e: DragEvent) => {
    if (!hasFiles(e)) return;
    e.preventDefault();
    setDropping(false);
    void (async () => {
      try {
        const files = await provider.handleDrop(e);
        if (!files.length) return;
        const count = files.filter((f: { isDirectory?: boolean }) => !f.isDirectory).length;
        const handle = provider.uploadFiles(files);
        if (getUiSettings().rdpAutoPaste) {
          await sleep(350);
          ui.ctrlV();
          setNote(`${count} file${count === 1 ? '' : 's'} are being copied to the remote PC (pasted where you dropped them).`);
        } else setNote(`${count} file${count === 1 ? '' : 's'} ready: press Ctrl+V in an Explorer window on the remote PC.`);
        void handle.completion?.catch?.(() => setNote('Copying the files failed.'));
      } catch {
        setNote('The files could not be sent to the remote PC.');
      }
    })();
  };
  box.addEventListener('dragover', over);
  box.addEventListener('dragenter', over);
  box.addEventListener('dragleave', leave);
  box.addEventListener('drop', drop);
  return () => {
    box.removeEventListener('dragover', over);
    box.removeEventListener('dragenter', over);
    box.removeEventListener('dragleave', leave);
    box.removeEventListener('drop', drop);
  };
}

/**
 * Lets an AI tool (MCP) see and operate this RDP screen: screenshots come from the canvas, input is sent as the same
 * mouse and keyboard events a person would cause, so the RDP client turns them into RDP input.
 */
function registerRemoteScreen(tabId: string, serverId: string, name: string, state: () => SessionStatus, getElement: () => HTMLElement | null, ui: any): () => void {
  const canvas = () => {
    const c = getElement()?.shadowRoot?.querySelector('canvas') as HTMLCanvasElement | null;
    if (!c) throw new Error('The remote screen is not ready.');
    return c;
  };
  const target = () => canvas();
  const key = (def: Pick<KeyDef, 'key' | 'code'>, down: boolean, mods: { ctrl: boolean; alt: boolean; shift: boolean; meta: boolean }) =>
    window.dispatchEvent(new KeyboardEvent(down ? 'keydown' : 'keyup', { key: def.key, code: def.code, ctrlKey: mods.ctrl, altKey: mods.alt, shiftKey: mods.shift, metaKey: mods.meta, bubbles: true, cancelable: true }));
  const focus = () => getElement()?.focus();

  return registerScreen({
    id: tabId,
    kind: 'rdp',
    serverId,
    name,
    state,
    size: () => {
      try {
        const c = canvas();
        return { width: c.width, height: c.height };
      } catch {
        return null;
      }
    },
    screenshot: () => canvasToPng(canvas()),
    async move(x, y) {
      pointerEvent(target(), canvas(), 'mousemove', x, y);
    },
    async click(x, y, button: MouseButton, double) {
      const c = canvas();
      pointerEvent(target(), c, 'mousemove', x, y);
      await sleep(40);
      for (let i = 0; i < (double ? 2 : 1); i++) {
        pointerEvent(target(), c, 'mousedown', x, y, button);
        await sleep(40);
        pointerEvent(target(), c, 'mouseup', x, y, button);
        await sleep(60);
      }
      focus();
    },
    async drag(fromX, fromY, toX, toY) {
      const c = canvas();
      pointerEvent(target(), c, 'mousemove', fromX, fromY);
      await sleep(60);
      pointerEvent(target(), c, 'mousedown', fromX, fromY);
      const steps = 8;
      for (let i = 1; i <= steps; i++) {
        await sleep(30);
        pointerEvent(target(), c, 'mousemove', fromX + ((toX - fromX) * i) / steps, fromY + ((toY - fromY) * i) / steps);
      }
      await sleep(60);
      pointerEvent(target(), c, 'mouseup', toX, toY);
    },
    async scroll(x, y, amount) {
      const c = canvas();
      pointerEvent(target(), c, 'mousemove', x, y);
      wheelEvent(target(), c, x, y, amount * 100);
    },
    async type(text, method) {
      focus();
      await sleep(30);
      const none = { ctrl: false, alt: false, shift: false, meta: false };
      if (method === 'keys') {
        // Real key presses (US layout): works with every server.
        for (const ch of text) {
          const k = ch === '\n' || ch === '\r' ? { key: 'Enter', code: 'Enter', shift: false } : ch === '\t' ? { key: 'Tab', code: 'Tab', shift: false } : charKey(ch);
          if (!k) continue; // not on a US keyboard: use method=unicode for such characters
          const mods = { ...none, shift: k.shift };
          // Some servers drop a key that follows the Shift press too quickly: give them a moment.
          if (k.shift) {
            key({ key: 'Shift', code: 'ShiftLeft' }, true, mods);
            await sleep(30);
          }
          // the event carries the lower case key plus the Shift state, like a real keyboard under the Shift key
          const ev = { key: k.key.toLowerCase(), code: k.code };
          key(ev, true, mods);
          await sleep(k.shift ? 30 : 10);
          key(ev, false, mods);
          if (k.shift) {
            await sleep(30);
            key({ key: 'Shift', code: 'ShiftLeft' }, false, none);
          }
          await sleep(12);
        }
        return;
      }
      // Printable characters are sent as unicode (independent of the keyboard layout), Enter and Tab as keys.
      ui.setKeyboardUnicodeMode(true);
      try {
        for (const ch of text) {
          if (ch === '\n' || ch === '\r') {
            key({ key: 'Enter', code: 'Enter' }, true, none);
            key({ key: 'Enter', code: 'Enter' }, false, none);
          } else if (ch === '\t') {
            key({ key: 'Tab', code: 'Tab' }, true, none);
            key({ key: 'Tab', code: 'Tab' }, false, none);
          } else {
            key({ key: ch, code: '' }, true, none);
            key({ key: ch, code: '' }, false, none);
          }
          await sleep(8);
        }
      } finally {
        ui.setKeyboardUnicodeMode(false);
      }
    },
    async key(keys) {
      focus();
      await sleep(30);
      for (const combo of parseKeys(keys)) {
        const names = combo.map((k) => k.code).join('+');
        // The browser cannot send these itself: the RDP client has them built in.
        if (names === 'ControlLeft+AltLeft+Delete') {
          ui.ctrlAltDel();
          await sleep(60);
          continue;
        }
        if (names === 'MetaLeft') {
          ui.metaKey();
          await sleep(60);
          continue;
        }
        const mods = { ctrl: false, alt: false, shift: false, meta: false };
        const down: KeyDef[] = [];
        for (const k of combo) {
          if (k.modifier) mods[k.modifier] = true;
          const withShift = charKey(k.key.length === 1 ? k.key : '')?.shift;
          if (withShift) mods.shift = true;
          key(k, true, mods);
          down.push(k);
          await sleep(25);
        }
        for (const k of down.reverse()) {
          key(k, false, mods);
          await sleep(25);
        }
        await sleep(40);
      }
    },
  });
}

/** IronRDP errors carry a kind; translate the common ones. */
function describe(err: unknown): string {
  const e = err as { kind?: () => number; backtrace?: () => string; message?: string };
  try {
    switch (e?.kind?.()) {
      case 1:
      case 2:
        return 'Authentication failed. Check the user name and password of this host.';
      case 3:
        return 'Access denied by the server.';
      case 4:
      case 5:
        return 'Could not reach the RDP server. Check the address, the port and the firewall.';
      case 6:
        return 'The server and the client could not agree on a security protocol (NLA/TLS).';
    }
    const bt = e?.backtrace?.();
    if (bt) return bt.split('\n')[0];
  } catch {
    /* fall through */
  }
  return e?.message ?? String(err);
}
