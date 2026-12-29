import { isMac } from './platform';
import { getUiSettings } from './uiSettings';

/** The key combination of an app command for tooltips, e.g. "Ctrl+Shift+D" or on the Mac "⌘D". */
export const shortcut = (ctrl: string, mac: string): string => (isMac && getUiSettings().macShortcuts ? mac : ctrl);
