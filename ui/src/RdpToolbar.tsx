import { useState } from 'react';
import { ContextMenu, type MenuItem, type MenuRect } from './ContextMenu';
import { SPECIAL_KEYS } from './rdpInput';

export interface RdpMenu {
  x: number;
  y: number;
}

/** The buttons and the "Remote" menu of an RDP session: the same on every system, whichever way the remote screen is drawn. */
export function useRdpToolbar({
  connected,
  fullscreen,
  onFullscreen,
  onKey,
  onType,
  onExternal,
  extra = [],
  onMenuRect,
}: {
  connected: boolean;
  fullscreen: boolean;
  onFullscreen: () => void;
  onKey: (id: string) => void;
  onType: () => void;
  onExternal: () => void;
  /** Entries that only one kind of session has. */
  extra?: MenuItem[];
  /** Where the open menu is, null = closed. */
  onMenuRect?: (rect: MenuRect | null) => void;
}) {
  const [menu, setMenu] = useState<RdpMenu | null>(null);
  const openMenu = (e: React.MouseEvent) => {
    const r = (e.currentTarget as HTMLElement).getBoundingClientRect();
    setMenu({ x: r.left, y: r.bottom + 4 });
  };
  const close = () => {
    setMenu(null);
    onMenuRect?.(null);
  };

  const items: MenuItem[] = [
    ...SPECIAL_KEYS.map((k, i) => ({
      label: k.hint ? `${k.label}   (${k.hint})` : k.label,
      disabled: !connected,
      separator: i === 2,
      onClick: () => onKey(k.id),
    })),
    { label: 'Type the clipboard as key presses', disabled: !connected, separator: true, onClick: onType },
    ...extra,
    { label: fullscreen ? 'Leave full screen' : 'Full screen', disabled: !connected && !fullscreen, separator: true, onClick: onFullscreen },
    { label: 'Open in the RDP client of this computer', onClick: onExternal },
  ];

  return {
    openMenu,
    buttons: (
      <>
        <button title="Special keys, full screen and more" onClick={openMenu}>
          Remote ▾
        </button>
        <button title="Full screen" aria-label="Full screen" onClick={onFullscreen} disabled={!connected}>
          ⤢
        </button>
      </>
    ),
    menu: menu && <ContextMenu x={menu.x} y={menu.y} items={items} onClose={close} onPlaced={onMenuRect} />,
  };
}
