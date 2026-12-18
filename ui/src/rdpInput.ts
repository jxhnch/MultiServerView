import { getUiSettings } from './uiSettings';
import { isMac } from './platform';

let captured = false;

/** true while the keyboard focus is in a remote screen that wants Cmd key presses for itself. */
export const remoteKeysCaptured = () => captured;

const sleep = (ms: number) => new Promise<void>((r) => window.setTimeout(r, ms));

function emit(type: 'keydown' | 'keyup', key: string, code: string, mods: { ctrl?: boolean; alt?: boolean; shift?: boolean; meta?: boolean } = {}) {
  window.dispatchEvent(new KeyboardEvent(type, { key, code, ctrlKey: !!mods.ctrl, altKey: !!mods.alt, shiftKey: !!mods.shift, metaKey: !!mods.meta, bubbles: true, cancelable: true }));
}

/**
 * On a Mac, Cmd belongs to the Mac shortcuts (Cmd+C, Cmd+V, ...). In a remote Windows screen they should act like Ctrl.
 * The remote screen reads the keyboard from the window, so Cmd is swallowed here and sent on as Ctrl.
 * (WebKit sends no key-up for a letter while Cmd is held: key down and up are therefore sent together.)
 */
export function installRemoteKeys(element: HTMLElement): () => void {
  let cmd = false;
  const focused = () => document.activeElement === element;
  const releaseCtrl = () => {
    if (!cmd) return;
    cmd = false;
    emit('keyup', 'Control', 'ControlLeft');
  };
  const onKey = (e: KeyboardEvent) => {
    if (!e.isTrusted) return;
    const mine = focused();
    captured = mine && isMac && getUiSettings().rdpMacKeys;
    if (!captured) {
      releaseCtrl();
      return;
    }
    const isMeta = e.code === 'MetaLeft' || e.code === 'MetaRight';
    if (!isMeta && !e.metaKey && !cmd) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    if (isMeta) {
      if (e.type === 'keydown' && !cmd) {
        cmd = true;
        emit('keydown', 'Control', 'ControlLeft');
      } else if (e.type === 'keyup') releaseCtrl();
      return;
    }
    if (e.type === 'keyup') return;
    if (!cmd) {
      cmd = true;
      emit('keydown', 'Control', 'ControlLeft');
    }
    const mods = { ctrl: true, shift: e.shiftKey, alt: e.altKey };
    emit('keydown', e.key, e.code, mods);
    emit('keyup', e.key, e.code, mods);
  };
  window.addEventListener('keydown', onKey, true);
  window.addEventListener('keyup', onKey, true);
  window.addEventListener('blur', releaseCtrl);
  return () => {
    window.removeEventListener('keydown', onKey, true);
    window.removeEventListener('keyup', onKey, true);
    window.removeEventListener('blur', releaseCtrl);
    releaseCtrl();
    captured = false;
  };
}

export interface SpecialKey {
  id: string;
  label: string;
  hint?: string;
}

export const SPECIAL_KEYS: SpecialKey[] = [
  { id: 'cad', label: 'Ctrl + Alt + Del' },
  { id: 'taskmgr', label: 'Task Manager', hint: 'Ctrl + Shift + Esc' },
  { id: 'win', label: 'Start menu', hint: 'Win' },
  { id: 'win+r', label: 'Run', hint: 'Win + R' },
  { id: 'win+e', label: 'Explorer', hint: 'Win + E' },
  { id: 'win+d', label: 'Show desktop', hint: 'Win + D' },
  { id: 'win+l', label: 'Lock', hint: 'Win + L' },
  { id: 'alt+tab', label: 'Switch window', hint: 'Alt + Tab' },
  { id: 'alt+f4', label: 'Close window', hint: 'Alt + F4' },
];

const KEYS: Record<string, [string, string]> = {
  win: ['Meta', 'MetaLeft'],
  ctrl: ['Control', 'ControlLeft'],
  shift: ['Shift', 'ShiftLeft'],
  alt: ['Alt', 'AltLeft'],
  r: ['r', 'KeyR'],
  e: ['e', 'KeyE'],
  d: ['d', 'KeyD'],
  l: ['l', 'KeyL'],
  tab: ['Tab', 'Tab'],
  f4: ['F4', 'F4'],
  esc: ['Escape', 'Escape'],
};

const COMBOS: Record<string, string[]> = {
  taskmgr: ['ctrl', 'shift', 'esc'],
  'win+r': ['win', 'r'],
  'win+e': ['win', 'e'],
  'win+d': ['win', 'd'],
  'win+l': ['win', 'l'],
  'alt+tab': ['alt', 'tab'],
  'alt+f4': ['alt', 'f4'],
};

export async function sendSpecialKey(ui: any, element: HTMLElement | null, id: string): Promise<void> {
  element?.focus();
  await sleep(30);
  if (id === 'cad') return ui.ctrlAltDel();
  if (id === 'win') return ui.metaKey();
  const combo = COMBOS[id];
  if (!combo) return;
  const down = combo.map((n) => KEYS[n]);
  for (const [key, code] of down) {
    emit('keydown', key, code);
    await sleep(40);
  }
  await sleep(id === 'alt+tab' ? 160 : 30);
  for (const [key, code] of [...down].reverse()) {
    emit('keyup', key, code);
    await sleep(25);
  }
}

/** Types text as key presses: for places where pasting does not work (login screens, remote clipboard off). */
export async function typeText(ui: any, element: HTMLElement | null, text: string): Promise<void> {
  element?.focus();
  await sleep(30);
  ui.setKeyboardUnicodeMode(true);
  try {
    for (const ch of text) {
      if (ch === '\r') continue;
      const [key, code] = ch === '\n' ? ['Enter', 'Enter'] : ch === '\t' ? ['Tab', 'Tab'] : [ch, ''];
      emit('keydown', key, code);
      emit('keyup', key, code);
      await sleep(8);
    }
  } finally {
    ui.setKeyboardUnicodeMode(false);
  }
}
