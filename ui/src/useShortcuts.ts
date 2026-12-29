import { useEffect } from 'react';
import { HOME, type Phase } from './appState';
import { isMac } from './platform';
import { remoteKeysCaptured } from './rdpInput';
import { getUiSettings } from './uiSettings';
import type { Tabs } from './useTabs';

interface Options {
  phase: Phase;
  tabs: Tabs;
  duplicate: (id: string) => void;
  newHost: () => void;
  togglePalette: () => void;
  reconnectActive: () => void;
  reopenTabs: () => void;
}

export function useShortcuts({ phase, tabs: { tabs, active, setActive, cycle, closeTab, shiftTab }, duplicate, newHost, togglePalette, reconnectActive, reopenTabs }: Options) {
  // Inside a terminal, plain Ctrl combinations belong to the shell (Ctrl+K, Ctrl+W, ...). Therefore:
  //   Ctrl+K  (not in a terminal)  /  Ctrl+Shift+K (everywhere)  -> quick connect
  //   Ctrl+Tab, Ctrl+Shift+Tab  -> switch tab          Ctrl+1…9 -> tab directly
  //   Ctrl+Shift+W / N / D      -> close tab / new host / duplicate session
  //   Ctrl+Shift+R / T          -> reconnect / open closed tabs again (Ctrl+Shift+F, find: TerminalView)
  useEffect(() => {
    if (phase !== 'ready') return;
    function onKey(e: KeyboardEvent) {
      if (!e.ctrlKey && !e.metaKey) return;
      if (e.metaKey && remoteKeysCaptured()) return;
      const key = e.key.toLowerCase();
      const inTerminal = !!(document.activeElement as HTMLElement | null)?.closest('.xterm');
      let handled = true;

      if (isMac && e.metaKey && !e.ctrlKey && !e.altKey && getUiSettings().macShortcuts) {
        const code = e.code;
        if (key === 'k' && !e.shiftKey) togglePalette();
        else if (key === 'w' && !e.shiftKey) {
          if (active !== HOME) closeTab(active);
        } else if (key === 'n' && !e.shiftKey) newHost();
        else if (key === 'd' && !e.shiftKey) {
          if (active !== HOME) duplicate(active);
        } else if (key === 'r' && !e.shiftKey) {
          if (!e.repeat) reconnectActive();
        } else if (key === 't' && e.shiftKey) reopenTabs();
        else if (/^[1-9]$/.test(e.key) && !e.shiftKey) {
          const n = Number(e.key);
          setActive(n === 1 ? HOME : (tabs[n - 2]?.id ?? active));
        } else if (e.shiftKey && (code === 'BracketLeft' || code === 'BracketRight')) cycle(code === 'BracketLeft' ? -1 : 1);
        else if (e.shiftKey && (e.key === 'ArrowLeft' || e.key === 'ArrowRight') && active !== HOME) shiftTab(active, e.key === 'ArrowLeft' ? -1 : 1);
        else handled = false;
        if (handled) {
          e.preventDefault();
          e.stopPropagation();
          return;
        }
        handled = true;
      }

      if (key === 'k' && (e.shiftKey || !inTerminal)) togglePalette();
      else if (e.key === 'Tab') cycle(e.shiftKey ? -1 : 1);
      else if (/^[1-9]$/.test(e.key) && !e.shiftKey) {
        const n = Number(e.key);
        setActive(n === 1 ? HOME : (tabs[n - 2]?.id ?? active));
      } else if (e.shiftKey && (e.key === 'PageUp' || e.key === 'PageDown')) {
        if (active !== HOME) shiftTab(active, e.key === 'PageUp' ? -1 : 1);
      } else if (key === 'w' && e.shiftKey) {
        if (active !== HOME) closeTab(active);
      } else if (key === 'n' && e.shiftKey) newHost();
      else if (key === 'd' && e.shiftKey) {
        if (active !== HOME) duplicate(active);
      } else if (key === 'r' && e.shiftKey) {
        if (!e.repeat) reconnectActive();
      } else if (key === 't' && e.shiftKey) reopenTabs();
      else handled = false;

      if (handled) {
        e.preventDefault();
        e.stopPropagation();
      }
    }
    window.addEventListener('keydown', onKey, true); // capture: before xterm
    return () => window.removeEventListener('keydown', onKey, true);
  }, [phase, tabs, active, cycle, closeTab, duplicate, newHost, shiftTab, togglePalette, reconnectActive, reopenTabs, setActive]);
}
