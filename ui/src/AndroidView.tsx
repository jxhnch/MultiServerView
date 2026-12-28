import { useEffect, useRef, useState, type ClipboardEvent, type FormEvent, type KeyboardEvent, type PointerEvent } from 'react';
import { api } from './bridge';
import { canvasToPng, parseKeys, registerScreen, sleep } from './mcpScreens';
import { Action, FINGER, KEY, MOUSE, VideoDrawer, VideoParser, androidKey, keyMessages, metaState, pasteMessage, scrollMessage, textMessages, touchMessage, type Point } from './scrcpy';
import { SessionFrame } from './SessionFrame';
import type { Server, SessionStatus } from './types';

/** Live screen of an Android device (scrcpy): mouse = finger, right button = Back, middle button = Home, keyboard types. */
export function AndroidView({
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
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const inputRef = useRef<HTMLTextAreaElement>(null);
  const socketRef = useRef<WebSocket | null>(null);
  const [status, setStatusState] = useState<SessionStatus>('connecting');
  const [message, setMessage] = useState('');
  const [notice, setNotice] = useState('');
  const statusRef = useRef<SessionStatus>('connecting');
  const activeRef = useRef(active);
  activeRef.current = active;
  /** Fingers that are down: pointer id of the browser -> id for the device. */
  const fingers = useRef(new Map<number, number>());

  const setStatus = (s: SessionStatus, msg = '') => {
    statusRef.current = s;
    setStatusState(s);
    setMessage(msg);
    onStatus(tabId, s);
  };

  const send = (...messages: Uint8Array[]) => {
    const ws = socketRef.current;
    if (ws?.readyState !== WebSocket.OPEN) throw new Error('The screen is not connected.');
    for (const m of messages) ws.send(m);
  };
  /** For the mouse and the keyboard: input for a screen that is just closing is dropped, other problems are shown. */
  const trySend = (create: () => Uint8Array[]) => {
    if (statusRef.current !== 'connected') return;
    try {
      send(...create());
      setNotice('');
    } catch (e) {
      setNotice((e as Error).message);
    }
  };

  useEffect(() => {
    let ended = false;
    let ws: WebSocket | null = null;
    let drawer: VideoDrawer | null = null;
    let unregister: (() => void) | undefined;
    let timer = 0;
    fingers.current.clear();
    setNotice('');
    setStatus('connecting');

    const finish = (s: 'closed' | 'error', msg: string) => {
      if (ended) return;
      ended = true;
      window.clearTimeout(timer);
      unregister?.();
      drawer?.close();
      ws?.close();
      socketRef.current = null;
      void api.scrcpyClose(tabId).catch(() => undefined);
      setStatus(s, msg);
    };

    if (!('VideoDecoder' in window)) {
      finish('error', 'The web view of this system cannot decode video (WebCodecs is missing). The terminal and the AI tools work without it.');
      return;
    }

    api
      .scrcpyOpen(server.id, tabId)
      .then(({ url }) => {
        if (ended || !canvasRef.current) return;
        const parser = new VideoParser();
        drawer = new VideoDrawer(
          canvasRef.current,
          () => {
            if (ended || statusRef.current === 'connected') return;
            window.clearTimeout(timer);
            setStatus('connected');
            unregister = registerAndroidScreen(tabId, server.id, server.name, () => statusRef.current, () => canvasRef.current, send);
            if (activeRef.current) inputRef.current?.focus({ preventScroll: true });
          },
          (e) => finish('error', 'The video could not be decoded: ' + e.message),
        );
        ws = new WebSocket(url, 'binary');
        ws.binaryType = 'arraybuffer';
        socketRef.current = ws;
        timer = window.setTimeout(() => finish('error', 'The device sent no picture.'), 20_000);
        ws.onmessage = (e) => {
          if (ended) return;
          try {
            for (const packet of parser.push(new Uint8Array(e.data as ArrayBuffer))) drawer!.push(packet);
          } catch (err) {
            finish('error', (err as Error).message);
          }
        };
        ws.onclose = () => (statusRef.current === 'connected' ? finish('closed', '') : finish('error', 'The device closed the connection.'));
      })
      .catch((err: Error) => finish('error', err.message));

    return () => {
      if (ended) return;
      ended = true;
      window.clearTimeout(timer);
      unregister?.();
      drawer?.close();
      ws?.close();
      socketRef.current = null;
      void api.scrcpyClose(tabId).catch(() => undefined);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tabId, reconnectKey]);

  useEffect(() => {
    if (active) inputRef.current?.focus({ preventScroll: true });
    else inputRef.current?.blur();
  }, [active]);

  // React listens to the wheel passively
  useEffect(() => {
    const canvas = canvasRef.current!;
    const onWheel = (e: WheelEvent) => {
      e.preventDefault();
      const unit = e.deltaMode === WheelEvent.DOM_DELTA_PIXEL ? 100 : e.deltaMode === WheelEvent.DOM_DELTA_LINE ? 3 : 1;
      trySend(() => [scrollMessage(pointOf(canvas, e), -e.deltaX / unit, -e.deltaY / unit)]);
    };
    canvas.addEventListener('wheel', onWheel, { passive: false });
    return () => canvas.removeEventListener('wheel', onWheel);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const pointerDown = (e: PointerEvent<HTMLCanvasElement>) => {
    e.preventDefault(); // keeps the focus in the input field
    inputRef.current?.focus({ preventScroll: true });
    if (e.pointerType === 'mouse' && e.button !== 0) {
      if (e.button === 2) press(KEY.back);
      else if (e.button === 1) press(KEY.home);
      return;
    }
    const finger = e.pointerType === 'touch' ? e.pointerId : FINGER;
    e.currentTarget.setPointerCapture(e.pointerId);
    fingers.current.set(e.pointerId, finger);
    trySend(() => [touchMessage(Action.down, finger, pointOf(e.currentTarget, e))]);
  };
  const pointerMove = (e: PointerEvent<HTMLCanvasElement>) => {
    const finger = fingers.current.get(e.pointerId);
    if (finger !== undefined) trySend(() => [touchMessage(Action.move, finger, pointOf(e.currentTarget, e))]);
  };
  const pointerUp = (e: PointerEvent<HTMLCanvasElement>) => {
    const finger = fingers.current.get(e.pointerId);
    if (finger === undefined || (e.type === 'pointerup' && e.pointerType === 'mouse' && e.button !== 0)) return;
    fingers.current.delete(e.pointerId);
    trySend(() => [touchMessage(Action.up, finger, pointOf(e.currentTarget, e))]);
  };

  const press = (key: number, meta = 0) => trySend(() => keyMessages(key, meta));

  /** Text comes from the input event of the hidden field (dead keys and input methods work there), other keys are sent as such. */
  const keyDown = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.nativeEvent.isComposing) return;
    const altGraph = e.getModifierState('AltGraph');
    const ctrl = e.ctrlKey && !altGraph;
    const alt = e.altKey && !altGraph;
    if (ctrl && !alt && !e.metaKey && e.code === 'KeyV') return; // paste event
    const isText = e.key.length === 1 || e.key === 'Dead' || e.key === 'Process';
    if (isText && !ctrl && !alt && !e.metaKey) return;
    // for shortcuts the letter counts, not its place: on a German keyboard Ctrl+Z is on another key
    const key = androidKey(/^[a-z]$/i.test(e.key) ? 'Key' + e.key.toUpperCase() : e.code);
    if (key === undefined) return;
    e.preventDefault();
    press(key, metaState({ shift: e.shiftKey, alt, ctrl, meta: e.metaKey }));
  };
  const flush = (field: HTMLTextAreaElement) => {
    const text = field.value;
    field.value = '';
    if (text) trySend(() => textMessages(text));
  };
  const input = (e: FormEvent<HTMLTextAreaElement>) => {
    if (!(e.nativeEvent as InputEvent).isComposing) flush(e.currentTarget);
  };
  const paste = (e: ClipboardEvent<HTMLTextAreaElement>) => {
    e.preventDefault();
    const text = e.clipboardData.getData('text/plain');
    if (text) trySend(() => [pasteMessage(text)]);
  };
  const sendClipboard = async () => {
    let text = '';
    try {
      text = await navigator.clipboard.readText();
    } catch {
      setNotice('The clipboard could not be read. Click the screen and press Ctrl+V.');
    }
    if (text) trySend(() => [pasteMessage(text)]);
    inputRef.current?.focus({ preventScroll: true });
  };

  const button = (label: string, title: string, key: number) => (
    <button
      title={title}
      disabled={status !== 'connected'}
      onClick={() => {
        press(key);
        inputRef.current?.focus({ preventScroll: true });
      }}
    >
      {label}
    </button>
  );

  return (
    <SessionFrame
      server={server}
      status={status}
      onReconnect={onReconnect}
      onDuplicate={onDuplicate}
      onEdit={onEdit}
      extraActions={
        <>
          {button('Back', 'Back (right mouse button)', KEY.back)}
          {button('Home', 'Home (middle mouse button)', KEY.home)}
          {button('Recents', 'Recent apps', KEY.recents)}
          {button('Power', 'Power button: screen on or off', KEY.power)}
          <button title="Paste the clipboard of this PC (Ctrl+V)" onClick={() => void sendClipboard()} disabled={status !== 'connected'}>
            Paste
          </button>
        </>
      }
    >
      <div className="android-wrap">
        <canvas
          ref={canvasRef}
          onPointerDown={pointerDown}
          onPointerMove={pointerMove}
          onPointerUp={pointerUp}
          onPointerCancel={pointerUp}
          onLostPointerCapture={pointerUp}
          onContextMenu={(e) => e.preventDefault()}
        />
        <textarea
          ref={inputRef}
          className="android-input"
          aria-label="Keyboard input for the device"
          autoComplete="off"
          autoCapitalize="off"
          autoCorrect="off"
          spellCheck={false}
          onKeyDown={keyDown}
          onInput={input}
          onCompositionEnd={(e) => flush(e.currentTarget)}
          onPaste={paste}
        />
        {notice && status === 'connected' && <div className="android-notice">{notice}</div>}
        {(status === 'error' || status === 'closed') && (
          <div className="overlay-msg">
            <div className={status === 'error' ? 'error' : 'muted'}>{message || 'Disconnected.'}</div>
            <button className="primary" onClick={onReconnect}>
              Reconnect
            </button>
          </div>
        )}
      </div>
    </SessionFrame>
  );
}

/** Place in the picture of the device, also if a drag leaves the canvas. */
function pointOf(canvas: HTMLCanvasElement, e: { clientX: number; clientY: number }): Point {
  const r = canvas.getBoundingClientRect();
  const inside = (value: number, size: number) => Math.max(0, Math.min(size - 1, value));
  return {
    x: inside(((e.clientX - r.left) * canvas.width) / r.width, canvas.width),
    y: inside(((e.clientY - r.top) * canvas.height) / r.height, canvas.height),
    width: canvas.width,
    height: canvas.height,
  };
}

/** Lets an AI tool (MCP) see and operate this screen; the host checks for every action whether the device is allowed. */
function registerAndroidScreen(tabId: string, serverId: string, name: string, state: () => SessionStatus, getCanvas: () => HTMLCanvasElement | null, send: (...m: Uint8Array[]) => void): () => void {
  const canvas = () => getCanvas() ?? (() => { throw new Error('The screen is not ready.'); })();
  const at = (x: number, y: number): Point => {
    const { width, height } = canvas();
    if (x < 0 || y < 0 || x >= width || y >= height) throw new Error(`The point is outside the screen (${width}x${height}).`);
    return { x, y, width, height };
  };
  const special = KEY as Record<string, number>;

  return registerScreen({
    id: tabId,
    kind: 'android',
    serverId,
    name,
    state,
    size: () => {
      const c = getCanvas();
      return c ? { width: c.width, height: c.height } : null;
    },
    screenshot: () => canvasToPng(canvas()),
    async move(x, y) {
      send(touchMessage(Action.hover, MOUSE, at(x, y)));
    },
    async click(x, y, button, double) {
      const p = at(x, y);
      if (button !== 'left') return send(...keyMessages(button === 'right' ? KEY.back : KEY.home));
      for (let i = 0; i < (double ? 2 : 1); i++) {
        if (i > 0) await sleep(80);
        send(touchMessage(Action.down, FINGER, p));
        await sleep(50);
        send(touchMessage(Action.up, FINGER, p));
      }
    },
    async drag(fromX, fromY, toX, toY) {
      const from = at(fromX, fromY);
      const to = at(toX, toY);
      const steps = 20;
      send(touchMessage(Action.down, FINGER, from));
      for (let i = 1; i <= steps; i++) {
        await sleep(16);
        send(touchMessage(Action.move, FINGER, { ...from, x: from.x + ((to.x - from.x) * i) / steps, y: from.y + ((to.y - from.y) * i) / steps }));
      }
      await sleep(60); // stand still first, otherwise the list keeps rolling
      send(touchMessage(Action.move, FINGER, to), touchMessage(Action.up, FINGER, to));
    },
    async scroll(x, y, amount) {
      send(scrollMessage(at(x, y), 0, -amount));
    },
    async type(text) {
      send(...textMessages(text));
    },
    async key(keys) {
      for (const name of keys.trim().split(/\s+/)) {
        const button = special[name.toLowerCase()];
        if (button !== undefined) {
          send(...keyMessages(button));
        } else {
          const combo = parseKeys(name)[0];
          const has = (m: string) => combo.some((k) => k.modifier === m);
          const meta = metaState({ shift: has('shift'), alt: has('alt'), ctrl: has('ctrl'), meta: has('meta') });
          const main = combo.filter((k) => !k.modifier);
          const code = main.length === 1 ? androidKey(main[0].code) : undefined;
          if (code === undefined) throw new Error(`The key "${name}" does not exist on Android.`);
          send(...keyMessages(code, meta));
        }
        await sleep(60);
      }
    },
  });
}
