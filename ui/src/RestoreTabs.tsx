import { IconClose, IconRefresh } from './Icons';
import { shortcut } from './shortcut';

/** Offers the tabs that were open before the restart. */
export function RestoreTabs({ names, onRestore, onDismiss }: { names: string[]; onRestore: () => void; onDismiss: () => void }) {
  const shown = names.slice(0, 3).join(', ') + (names.length > 3 ? ` and ${names.length - 3} more` : '');
  return (
    <div className="restore-tabs" role="status">
      <div className="restore-text">
        <strong>{names.length === 1 ? 'One tab was open last time' : `${names.length} tabs were open last time`}</strong>
        <span title={names.join('\n')}>{shown}</span>
      </div>
      <button className="primary" onClick={onRestore}>
        <IconRefresh size={14} /> Open again <kbd>{shortcut('Ctrl+Shift+T', '⇧⌘T')}</kbd>
      </button>
      <button className="ghost icon-only" aria-label="Do not open again" title="Do not open again" onClick={onDismiss}>
        <IconClose size={15} />
      </button>
    </div>
  );
}
