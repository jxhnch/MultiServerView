import { useEffect, useRef, useState } from 'react';
import { Terminal } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import { SearchAddon } from '@xterm/addon-search';
import { WebLinksAddon } from '@xterm/addon-web-links';
import '@xterm/xterm/css/xterm.css';
import { api, binaryToB64, fromB64, onEvent, toB64 } from './bridge';
import { IconSearch } from './Icons';
import { isMac } from './platform';
import { needsPerson, RETRY_SECONDS } from './reconnect';
import { SessionFrame } from './SessionFrame';
import { shortcut } from './shortcut';
import { TerminalFind } from './TerminalFind';
import { AppearanceMenu, SftpButton, SnippetMenu } from './TerminalTools';
import { findFont, findTheme, getTermSettings, onTermSettings, toXtermTheme } from './terminalThemes';
import { PasswordPrompt, isAuthError, type Credentials } from './PasswordPrompt';
import type { Server, SessionStatus } from './types';
import { getUiSettings } from './uiSettings';

/**
 * Turns off every input mode a remote program may have left on (mouse tracking of tmux/htop/Claude Code, ...), so the
 * next session does not get "35;171;12M" for every mouse move. Leaves the screen content and the cursor where they are.
 */
function resetModes(term: Terminal) {
  const fullScreen = term.buffer.active.type === 'alternate';
  term.write(
    '\x1b[?9l\x1b[?1000l\x1b[?1001l\x1b[?1002l\x1b[?1003l\x1b[?1004l\x1b[?1005l\x1b[?1006l\x1b[?1015l\x1b[?1016l' + // mouse + focus reports
      '\x1b[?2004l\x1b[?1l\x1b>' + // bracketed paste, cursor keys, keypad
      (fullScreen ? '\x1b[?1049l' : '') + // back from the full-screen buffer (only then: it also restores the cursor)
      '\x1b7\x1b[r\x1b8' + // whole screen scrolls again (resetting the region moves the cursor home: save/restore it)
      '\x1b[?25h\x1b[0m', // cursor visible, normal colours
  );
}

/**
 * An SSH terminal (xterm.js). Stays mounted as long as the tab is open - even when you switch to
 * another tab (it is only hidden then). That way scrollback and connection are not lost.
 */
export function TerminalView({
  tabId,
  server,
  active,
  reconnectKey,
  onStatus,
  onReconnect,
  onDuplicate,
  onEdit,
  onOpenSftp,
  onManageSnippets,
  bare,
  place,
  registerSender,
  onUserInput,
}: {
  /** Where the terminal is shown (a tab or a split view); changes when it is moved. */
  place?: string;
  tabId: string;
  server: Server;
  active: boolean;
  reconnectKey: number;
  onStatus: (tabId: string, status: SessionStatus) => void;
  onReconnect: () => void;
  onDuplicate: () => void;
  onEdit: () => void;
  onOpenSftp: () => void;
  onManageSnippets: () => void;
  /** Only the terminal, without toolbar (for the split view). */
  bare?: boolean;
  /** Registers a function that sends text into this terminal as if typed. */
  registerSender?: (send: ((text: string) => void) | null) => void;
  /** Called on every user input (for broadcast). */
  onUserInput?: (data: string) => void;
}) {
  const hostRef = useRef<HTMLDivElement>(null);
  const termRef = useRef<Terminal | null>(null);
  const fitRef = useRef<FitAddon | null>(null);
  const searchRef = useRef<SearchAddon | null>(null);
  /** Search bar: 0 = closed, every other value puts the cursor into it again. */
  const [find, setFind] = useState(0);
  const statusRef = useRef<SessionStatus>('connecting');
  const activeRef = useRef(active);
  const credRef = useRef<Credentials | undefined>(undefined);
  const [retry, setRetry] = useState(0);
  const [prompt, setPrompt] = useState<'none' | 'missing' | 'failed'>('none');
  const reconnectRef = useRef(onReconnect);
  const [status, setStatusState] = useState<SessionStatus>('connecting');
  // "The terminal does not react": typed keys, but nothing comes back (dead key stuck, focus lost, connection gone)
  const [stuck, setStuck] = useState(false);
  /** Path of the file this terminal is written into, or null. */
  const [recording, setRecording] = useState<string | null>(null);
  const recordingRef = useRef<string | null>(null);
  recordingRef.current = recording;
  const lastDataRef = useRef(Date.now());
  const keysSinceDataRef = useRef(0);
  const stuckTimerRef = useRef(0);
  const tailRef = useRef('');
  const [theme, setTheme] = useState(() => findTheme(getTermSettings().theme));
  /** The connection broke (it was not ended by the person or the server's shell): only then the terminal connects again by itself. */
  const lostRef = useRef(false);
  const attemptRef = useRef(0);
  /** The server answers the check whether the connection is alive. */
  const answersRef = useRef(false);
  const connectedAtRef = useRef(0);
  const waitTimerRef = useRef(0);
  const [waiting, setWaiting] = useState<{ attempt: number; seconds: number } | null>(null);
  activeRef.current = active;
  reconnectRef.current = onReconnect;
  const inputRef = useRef(onUserInput);
  inputRef.current = onUserInput;

  const setStatus = (s: SessionStatus) => {
    statusRef.current = s;
    setStatusState(s);
    onStatus(tabId, s);
  };

  const stopWaiting = () => {
    window.clearInterval(waitTimerRef.current);
    setWaiting(null);
  };

  /** Plans the next attempt. False if the terminal stays disconnected. */
  const reconnectLater = (): boolean => {
    window.clearInterval(waitTimerRef.current);
    const attempt = attemptRef.current;
    if (!lostRef.current || !getUiSettings().sshAutoReconnect || attempt >= RETRY_SECONDS.length) {
      setWaiting(null);
      return false;
    }
    attemptRef.current = attempt + 1;
    const due = Date.now() + RETRY_SECONDS[attempt] * 1000;
    setWaiting({ attempt: attempt + 1, seconds: RETRY_SECONDS[attempt] });
    waitTimerRef.current = window.setInterval(() => {
      const seconds = Math.ceil((due - Date.now()) / 1000);
      if (seconds > 0) return setWaiting({ attempt: attempt + 1, seconds });
      window.clearInterval(waitTimerRef.current);
      reconnectRef.current();
    }, 500);
    return true;
  };

  const giveUp = () => {
    lostRef.current = false;
    stopWaiting();
    termRef.current?.writeln('\x1b[2mPress Enter to reconnect.\x1b[0m');
    termRef.current?.focus();
  };

  // ---------------------------------------------------------------- Build the terminal once
  useEffect(() => {
    const st = getTermSettings();
    const term = new Terminal({
      fontFamily: findFont(st.font).css,
      fontSize: st.fontSize,
      lineHeight: 1.18,
      cursorBlink: st.cursorBlink,
      cursorStyle: st.cursorStyle,
      scrollback: st.scrollback,
      allowProposedApi: true,
      theme: toXtermTheme(findTheme(st.theme)),
    });
    const fit = new FitAddon();
    term.loadAddon(fit);
    const search = new SearchAddon();
    term.loadAddon(search);
    searchRef.current = search;
    term.loadAddon(
      new WebLinksAddon((event, uri) => {
        if (!event.ctrlKey && !event.metaKey) return;
        try {
          const parsed = new URL(uri);
          if (parsed.protocol === 'https:' || parsed.protocol === 'http:') window.open(parsed.toString(), '_blank', 'noopener,noreferrer');
        } catch {
          /* ignore invalid link */
        }
      }),
    );
    const hostEl = hostRef.current!;
    term.open(hostEl);
    termRef.current = term;
    fitRef.current = fit;

    const copySelection = () => {
      const text = term.getSelection();
      if (text) navigator.clipboard?.writeText(text).catch(() => undefined);
      return text.length > 0;
    };
    const paste = () => navigator.clipboard?.readText().then((t) => t && term.paste(t)).catch(() => undefined);

    // Copy/paste like in Windows Terminal.
    term.attachCustomKeyEventHandler((ev) => {
      if (ev.type !== 'keydown') return true;
      const k = ev.key.toLowerCase();
      // preventDefault: otherwise the browser also runs its own copy/paste and the text arrives twice (Linux)
      if (isMac && ev.metaKey && !ev.ctrlKey && !ev.shiftKey && !ev.altKey && k === 'c' && term.hasSelection()) {
        ev.preventDefault();
        copySelection();
        term.clearSelection();
        return false;
      }
      if (ev.ctrlKey && ev.shiftKey && k === 'c') {
        ev.preventDefault();
        copySelection();
        return false;
      }
      if (ev.ctrlKey && ev.shiftKey && k === 'v') {
        ev.preventDefault();
        void paste();
        return false;
      }
      if (ev.ctrlKey && !ev.shiftKey && !ev.altKey && k === 'c' && term.hasSelection()) {
        copySelection();
        term.clearSelection();
        return false;
      }
      return true;
    });
    const onContext = (e: MouseEvent) => {
      e.preventDefault();
      if (term.hasSelection()) {
        copySelection();
        term.clearSelection();
      } else void paste();
    };
    hostEl.addEventListener('contextmenu', onContext);

    // Dead keys (^, ´, `) or an input method can leave the hidden input field in a half finished state, then no key
    // arrives any more. If no key follows a dead key for a moment, the input field is reset.
    let deadTimer: number | undefined;
    const resetInput = () => {
      const ta = term.textarea;
      if (ta) {
        ta.blur();
        ta.value = '';
      }
      term.focus();
    };
    const onKeyCapture = (ev: KeyboardEvent) => {
      window.clearTimeout(deadTimer);
      if (ev.key === 'Dead') deadTimer = window.setTimeout(resetInput, 2500);
    };
    const onCompositionEnd = () => window.clearTimeout(deadTimer);
    hostEl.addEventListener('keydown', onKeyCapture, true);
    hostEl.addEventListener('compositionend', onCompositionEnd, true);
    // a click anywhere in the terminal area (also the padding) and coming back to the window give the keyboard back to the terminal
    const wrap = hostEl.parentElement;
    const inFind = (el: EventTarget | null) => el instanceof Element && !!el.closest('.term-find');
    const refocus = (e: Event) => {
      if (activeRef.current && !inFind(e.target) && !(e.type === 'focus' && inFind(document.activeElement))) term.focus();
    };
    wrap?.addEventListener('mousedown', refocus);
    window.addEventListener('focus', refocus);

    term.onData((d) => {
      if (statusRef.current === 'connected') {
        void api.sshInput(tabId, toB64(d)).catch(() => undefined);
        inputRef.current?.(d);
        keysSinceDataRef.current++;
        // Judge only after the first unanswered key had a fair chance: wait 6 s from that key, and flag only if still nothing came back
        if (keysSinceDataRef.current === 1) {
          window.clearTimeout(stuckTimerRef.current);
          stuckTimerRef.current = window.setTimeout(() => {
            if (
              keysSinceDataRef.current >= 4 &&
              statusRef.current === 'connected' &&
              term.buffer.active.type !== 'alternate' &&
              !/pass(word|phrase|wort)|\bpin\b|\[sudo\]/i.test(tailRef.current)
            )
              setStuck(true);
          }, 6000);
        }
      }
      else if (d === '\r' && (statusRef.current === 'closed' || statusRef.current === 'error')) reconnectRef.current();
    });
    term.onBinary((d) => {
      if (statusRef.current === 'connected') void api.sshInput(tabId, binaryToB64(d)).catch(() => undefined);
    });
    term.onResize(({ cols, rows }) => {
      if (statusRef.current === 'connected') void api.sshResize(tabId, cols, rows).catch(() => undefined);
    });

    // Follow the size when the container changes (only when visible).
    let raf = 0;
    const ro = new ResizeObserver(() => {
      cancelAnimationFrame(raf);
      raf = requestAnimationFrame(() => {
        if (hostRef.current && hostRef.current.clientWidth > 0 && hostRef.current.clientHeight > 0) fit.fit();
      });
    });
    ro.observe(hostRef.current!);

    // Events from the host for this session
    const off = onEvent((e) => {
      if (!('sessionId' in e) || e.sessionId !== tabId) return;
      if (e.event === 'ssh.data') {
        lastDataRef.current = Date.now();
        keysSinceDataRef.current = 0;
        window.clearTimeout(stuckTimerRef.current);
        tailRef.current = (tailRef.current + atob(e.data)).slice(-80);
        setStuck((v) => (v ? false : v));
        term.write(fromB64(e.data));
      }
      else if (e.event === 'ssh.info') term.writeln(`\x1b[2m${e.message}\x1b[0m`);
      else if (e.event === 'ssh.closed') {
        setStatus('closed');
        resetModes(term);
        // Only a session that held for a while starts counting again: a server that drops every login must not be asked forever.
        if (Date.now() - connectedAtRef.current > 30_000) attemptRef.current = 0;
        lostRef.current = server.protocol === 'ssh' && e.reason !== null;
        const again = reconnectLater();
        term.writeln(`\r\n\x1b[33m● Disconnected${e.reason ? ` (${e.reason})` : ''}.${again ? '' : ' Press Enter to reconnect.'}\x1b[0m`);
        if (recordingRef.current) {
          term.writeln(`\x1b[2m● Recording saved: ${recordingRef.current}\x1b[0m`);
          setRecording(null);
        }
      }
      else if (e.event === 'ssh.recording') {
        setRecording(e.path);
        if (e.path) term.writeln(`\r\n\x1b[2m● Recording to ${e.path}\x1b[0m`);
        else if (e.saved) term.writeln(`\r\n\x1b[2m● Recording saved: ${e.saved}\x1b[0m`);
      }
    });

    // Copy selected text automatically (if enabled in the settings)
    term.onSelectionChange(() => {
      if (getTermSettings().copyOnSelect && term.hasSelection() && !inFind(document.activeElement)) navigator.clipboard?.writeText(term.getSelection()).catch(() => undefined);
    });

    // Change appearance live (theme, font, size)
    const offSettings = onTermSettings((n) => {
      term.options.theme = toXtermTheme(findTheme(n.theme));
      term.options.fontFamily = findFont(n.font).css;
      term.options.fontSize = n.fontSize;
      term.options.cursorStyle = n.cursorStyle;
      term.options.cursorBlink = n.cursorBlink;
      term.options.scrollback = n.scrollback;
      setTheme(findTheme(n.theme));
      requestAnimationFrame(() => {
        try {
          if (hostRef.current && hostRef.current.clientWidth > 0) fit.fit();
        } catch {
          /* ignore */
        }
      });
    });

    return () => {
      off();
      offSettings();
      ro.disconnect();
      cancelAnimationFrame(raf);
      hostEl.removeEventListener('contextmenu', onContext);
      hostEl.removeEventListener('keydown', onKeyCapture, true);
      hostEl.removeEventListener('compositionend', onCompositionEnd, true);
      wrap?.removeEventListener('mousedown', refocus);
      window.removeEventListener('focus', refocus);
      window.clearTimeout(deadTimer);
      window.clearInterval(waitTimerRef.current);
      term.dispose();
      termRef.current = null;
      fitRef.current = null;
      searchRef.current = null;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tabId]);

  // ---------------------------------------------------------------- (Re)connect
  useEffect(() => {
    const term = termRef.current;
    const fit = fitRef.current;
    if (!term || !fit) return;
    let cancelled = false;
    stopWaiting();
    const byItself = lostRef.current;

    // Modes the previous program switched on (mouse tracking of tmux/htop, ...) must not survive into the new session:
    // otherwise every mouse move is typed into the new shell as "35;171;12M"
    resetModes(term);
    if (reconnectKey > 0) term.writeln('\x1b[2m────────── new connection ──────────\x1b[0m');
    term.writeln(
      server.protocol === 'local'
        ? `\x1b[2mStarting ${server.name} …\x1b[0m`
        : server.protocol === 'serial'
        ? `\x1b[2mOpening ${server.host} at ${server.port} baud …\x1b[0m`
        : server.protocol === 'android'
        ? `\x1b[2mConnecting to ${server.host}${server.port ? ':' + server.port : ''} through adb …\x1b[0m`
        : `\x1b[2m${server.protocol === 'telnet' ? 'Telnet: connecting to ' : 'Connecting to '}${server.username && server.protocol === 'ssh' ? server.username + '@' : ''}${server.host}:${server.port} …\x1b[0m`,
    );
    const cred = credRef.current;
    credRef.current = undefined;

    // Password host without a saved password: ask right away, like PuTTY.
    if (!cred && server.protocol === 'ssh' && server.auth === 'password' && !server.hasPassword && !server.identityId) {
      term.writeln('\x1b[2mNo password saved – please enter it.\x1b[0m');
      setStatus('error');
      setPrompt('missing');
      return;
    }
    setStatus('connecting');

    try {
      if (hostRef.current && hostRef.current.clientWidth > 0) fit.fit();
    } catch {
      /* container has no size yet */
    }

    const cols = term.cols || 120;
    const rows = term.rows || 30;
    // A shell of this PC is not a saved host: it is named by its id (the host field).
    (server.protocol === 'local' ? api.shellOpen(tabId, server.host, cols, rows) : api.sshOpen(tabId, server.id, cols, rows, cred))
      .then(() => {
        if (cancelled) return;
        setStatus('connected');
        lostRef.current = false;
        connectedAtRef.current = Date.now();
        // a fresh, empty input field: WebKit (Linux) sometimes keeps the old one in a state where no key arrives
        // (but do not take the keyboard away from another terminal or the search bar when this one came back by itself)
        const focused = document.activeElement;
        if (activeRef.current && (!byItself || !focused || focused === document.body || hostRef.current?.contains(focused))) {
          term.textarea?.blur();
          if (term.textarea) term.textarea.value = '';
          term.focus();
        }
        // Report the size once more to be safe (the layout may have changed while connecting)
        void api.sshResize(tabId, term.cols, term.rows).catch(() => undefined);
      })
      .catch((err: Error) => {
        if (cancelled) return;
        setStatus('error');
        term.writeln(`\r\n\x1b[31m✖ ${err.message}\x1b[0m`);
        if (needsPerson(err.message)) lostRef.current = false;
        if (!reconnectLater()) term.writeln('\x1b[2mPress Enter to try again.\x1b[0m');
        if (isAuthError(err.message)) setPrompt('failed');
      });

    return () => {
      cancelled = true;
      void api.sshClose(tabId).catch(() => undefined);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tabId, reconnectKey, retry]);

  // ---------------------------------------------------------------- Network change and wake-up
  useEffect(() => {
    if (server.protocol !== 'ssh') return;
    let gone = false;
    let checking = false;
    const pause = (ms: number) => new Promise((r) => window.setTimeout(r, ms));
    /** After waking up a dead connection can look alive for minutes. It gets some time, because the network comes back late. */
    const check = async () => {
      if (checking || !getUiSettings().sshAutoReconnect || statusRef.current !== 'connected' || !answersRef.current) return;
      checking = true;
      const since = connectedAtRef.current;
      const same = () => !gone && statusRef.current === 'connected' && connectedAtRef.current === since;
      const asked = Date.now();
      let alive = false;
      for (let i = 0; i < 4 && !alive && same(); i++) {
        const answer = api.sshPing(tabId).then(
          (ok) => void (alive = alive || ok),
          () => undefined,
        );
        await Promise.race([answer, pause(5000)]);
        alive = alive || lastDataRef.current > asked;
        if (!alive && i < 3) await pause(1000);
      }
      checking = false;
      if (alive || !same()) return;
      lostRef.current = true;
      attemptRef.current = 0;
      termRef.current?.writeln('\r\n\x1b[33m● The connection does not answer any more.\x1b[0m');
      reconnectRef.current();
    };
    const onOnline = () => {
      if (statusRef.current === 'connected') void check();
      else if (lostRef.current && statusRef.current !== 'connecting' && getUiSettings().sshAutoReconnect) {
        attemptRef.current = 0;
        reconnectRef.current();
      }
    };
    let lastTick = Date.now();
    const timer = window.setInterval(() => {
      const now = Date.now();
      if (now - lastTick > 20_000) void check();
      lastTick = now;
    }, 5000);
    window.addEventListener('online', onOnline);
    return () => {
      gone = true;
      window.clearInterval(timer);
      window.removeEventListener('online', onOnline);
    };
  }, [tabId, server.protocol]);

  // Some devices (switches, routers) do not answer the check at all: for them it says nothing about the connection.
  useEffect(() => {
    answersRef.current = false;
    if (status !== 'connected' || server.protocol !== 'ssh') return;
    const id = window.setTimeout(() => void api.sshPing(tabId).then((ok) => (answersRef.current = ok), () => undefined), 3000);
    return () => window.clearTimeout(id);
  }, [tabId, status, server.protocol]);

  // ---------------------------------------------------------------- Search
  const bareRef = useRef(bare);
  bareRef.current = bare;
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key.toLowerCase() !== 'f' || e.altKey || !activeRef.current) return;
      const mac = isMac && e.metaKey && !e.ctrlKey && !e.shiftKey && getUiSettings().macShortcuts;
      if (!mac && !(e.ctrlKey && e.shiftKey && !e.metaKey)) return;
      // in a split view the terminal with the cursor is meant; a dialog above the terminal keeps its keys
      const focused = document.activeElement;
      const mine = hostRef.current?.closest('.session')?.contains(focused);
      if (!mine && (bareRef.current || (focused && focused !== document.body && !focused.closest('.tabbar')))) return;
      e.preventDefault();
      e.stopPropagation();
      setFind((n) => n + 1);
    };
    window.addEventListener('keydown', onKey, true);
    return () => window.removeEventListener('keydown', onKey, true);
  }, []);
  const closeFind = () => {
    setFind(0);
    termRef.current?.focus();
  };

  // ---------------------------------------------------------------- Sender for broadcast
  useEffect(() => {
    registerSender?.((text) => {
      if (statusRef.current === 'connected') void api.sshInput(tabId, toB64(text)).catch(() => undefined);
    });
    return () => registerSender?.(null);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tabId]);

  // ---------------------------------------------------------------- Moved between a tab and a split view
  const placeRef = useRef(place);
  useEffect(() => {
    if (placeRef.current === place) return;
    placeRef.current = place;
    const id = requestAnimationFrame(() => {
      const term = termRef.current;
      if (!term) return;
      try {
        fitRef.current?.fit();
      } catch {
        /* no size yet */
      }
      term.scrollToBottom(); // moving the element resets its scroll position
      term.refresh(0, term.rows - 1);
      if (activeRef.current) term.focus();
    });
    return () => cancelAnimationFrame(id);
  }, [place]);

  // ---------------------------------------------------------------- Focus when switching
  useEffect(() => {
    if (!active) return;
    const id = requestAnimationFrame(() => {
      try {
        fitRef.current?.fit();
      } catch {
        /* ignore */
      }
      termRef.current?.focus();
    });
    return () => cancelAnimationFrame(id);
  }, [active]);

  /** Resets the keyboard input of the terminal and checks that the connection still answers. */
  const fixInput = async () => {
    const term = termRef.current;
    if (!term) return;
    const ta = term.textarea;
    if (ta) {
      ta.blur();
      ta.value = '';
    }
    term.focus();
    if (statusRef.current !== 'connected') return;
    const alive = await api.sshPing(tabId).catch(() => false);
    if (alive) {
      setStuck(false);
      keysSinceDataRef.current = 0;
      term.writeln('\r\n\x1b[2m● Connection is alive, input was reset.\x1b[0m');
    } else {
      setStuck(false);
      setStatus('error');
      term.writeln('\r\n\x1b[31m✖ The connection does not answer any more. Press Enter to reconnect.\x1b[0m');
    }
  };

  const stuckBanner = stuck && status === 'connected' && (
    <div className="term-stuck" role="alert">
      <span>The terminal does not react.</span>
      <button className="primary" onClick={() => void fixInput()}>
        Check and fix
      </button>
      <button onClick={onReconnect}>Reconnect</button>
      <button className="ghost" onClick={() => setStuck(false)} aria-label="Hide">
        ×
      </button>
    </div>
  );

  const again = waiting !== null || (status === 'connecting' && lostRef.current);
  const lostBanner = again && (
    <div className="term-stuck" role="status">
      <span>
        {waiting ? `Connection lost. Connecting again in ${waiting.seconds} s` : 'Connection lost. Connecting again …'} (attempt {Math.max(1, attemptRef.current)} of {RETRY_SECONDS.length})
      </span>
      {waiting && (
        <button className="primary" title={shortcut('Ctrl+Shift+R', '⌘R')} onClick={onReconnect}>
          Now
        </button>
      )}
      {waiting && <button onClick={giveUp}>Stop</button>}
    </div>
  );

  const passwordModal = prompt !== 'none' && (
    <PasswordPrompt
      server={server}
      failed={prompt === 'failed'}
      onCancel={() => setPrompt('none')}
      onSubmit={(cred) => {
        credRef.current = cred;
        setPrompt('none');
        setRetry((n) => n + 1);
      }}
    />
  );

  return (
    <SessionFrame
      bare={bare}
      server={server}
      status={status}
      quiet={again}
      onReconnect={onReconnect}
      onDuplicate={onDuplicate}
      onEdit={onEdit}
      extraActions={
        <>
          <SnippetMenu
            server={server}
            onSend={(text) => {
              if (statusRef.current === 'connected') void api.sshInput(tabId, toB64(text)).catch(() => undefined);
              termRef.current?.focus();
            }}
            onManage={onManageSnippets}
          />
          <button title={`Find in the output (${shortcut('Ctrl+Shift+F', '⌘F')})`} aria-label="Find in the output" onClick={() => setFind((n) => n + 1)}>
            <IconSearch size={15} />
          </button>
          <AppearanceMenu />
          <button
            className={'ghost rec-button' + (recording ? ' on' : '')}
            title={recording ? `Recording to ${recording} - click to stop` : 'Record this session into a text file'}
            onClick={() => void api.sshRecord(tabId, !recording).catch((err: Error) => termRef.current?.writeln(`\r\n\x1b[31m✖ ${err.message}\x1b[0m`))}
            disabled={status !== 'connected'}
          >
            <i className="rec-dot" />
            {recording ? 'Stop' : 'Rec'}
          </button>
          <button className="ghost" title="Terminal does not react? Resets the keyboard input and checks the connection" onClick={() => void fixInput()} disabled={status !== 'connected'}>
            Fix input
          </button>
          {server.protocol === 'ssh' && <SftpButton onClick={onOpenSftp} />}
        </>
      }
    >
      <div className="term-wrap" style={{ background: theme.bg }}>
        <div className="term-host" ref={hostRef} />
        {find > 0 && termRef.current && searchRef.current && <TerminalFind term={termRef.current} search={searchRef.current} theme={theme} focusKey={find} onClose={closeFind} />}
        {stuckBanner}
        {lostBanner}
      </div>
      {passwordModal}
    </SessionFrame>
  );
}
