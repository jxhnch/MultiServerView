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

export const KEYBOARD_LAYOUTS: { id: number; label: string; languages: string[] }[] = [
  { id: 0x807, label: 'Swiss German', languages: ['de-CH'] },
  { id: 0x100c, label: 'Swiss French', languages: ['fr-CH'] },
  { id: 0x407, label: 'German', languages: ['de', 'de-DE', 'de-AT'] },
  { id: 0x409, label: 'English (US)', languages: ['en', 'en-US'] },
  { id: 0x809, label: 'English (UK)', languages: ['en-GB'] },
  { id: 0x40c, label: 'French', languages: ['fr', 'fr-FR'] },
  { id: 0x80c, label: 'Belgian', languages: ['fr-BE', 'nl-BE'] },
  { id: 0x410, label: 'Italian', languages: ['it', 'it-IT'] },
  { id: 0x40a, label: 'Spanish', languages: ['es', 'es-ES'] },
  { id: 0x816, label: 'Portuguese', languages: ['pt', 'pt-PT'] },
  { id: 0x416, label: 'Portuguese (Brazil)', languages: ['pt-BR'] },
  { id: 0x413, label: 'Dutch', languages: ['nl', 'nl-NL'] },
  { id: 0x41d, label: 'Swedish', languages: ['sv', 'sv-SE'] },
  { id: 0x414, label: 'Norwegian', languages: ['nb', 'no', 'nb-NO'] },
  { id: 0x406, label: 'Danish', languages: ['da', 'da-DK'] },
  { id: 0x40b, label: 'Finnish', languages: ['fi', 'fi-FI'] },
  { id: 0x415, label: 'Polish', languages: ['pl', 'pl-PL'] },
  { id: 0x405, label: 'Czech', languages: ['cs', 'cs-CZ'] },
];

/** The layout to announce to the server: the chosen one, else the one of this computer, else a guess from the language (0 = server default). */
export const keyboardLayoutId = (detected: number) => getUiSettings().rdpKeyboard || detected || KEYBOARD_LAYOUTS.find((l) => l.languages.includes(navigator.language))?.id || 0;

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
