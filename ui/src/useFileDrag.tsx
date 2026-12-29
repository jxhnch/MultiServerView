import { useEffect, useRef, useState, type DragEvent, type PointerEvent } from 'react';
import { api, onEvent } from './bridge';
import { pointerDrag } from './dragArrange';
import type { Side } from './sftpUtil';
import type { FileEntry } from './types';

/** A pane, or a folder in it (a row of the list or a part of the path). */
export interface DropTarget {
  side: Side;
  folder: string | null;
}

interface Options {
  /** What a drop there does ("Upload to …"), or null if nothing can be dropped there. from null = files of another program. */
  describe: (from: Side | null, items: FileEntry[], target: DropTarget) => string | null;
  drop: (from: Side, items: FileEntry[], target: DropTarget) => void;
  dropFiles: (paths: string[], target: DropTarget) => void;
  /** Continues the drag outside the window, or null if the system has no such drag. */
  dragOut: ((from: Side, items: FileEntry[], transferId: string) => Promise<{ inside: boolean; x: number; y: number }>) | null;
  fail: (e: unknown) => void;
}

const under = (x: number, y: number): DropTarget | null => {
  const el = document.elementFromPoint(x, y);
  const side = el?.closest<HTMLElement>('[data-side]')?.dataset.side as Side | undefined;
  return side ? { side, folder: el!.closest<HTMLElement>('[data-folder]')?.dataset.folder ?? null } : null;
};

function ghostOf(row: HTMLElement, items: FileEntry[]) {
  const ghost = document.createElement('div');
  ghost.className = 'file-ghost';
  const icon = row.querySelector('.f-ico')?.cloneNode(true);
  const name = document.createElement('span');
  name.textContent = items.length === 1 ? items[0].name : `${items.length} items`;
  if (icon) ghost.append(icon);
  ghost.append(name);
  return ghost;
}

/**
 * Dragging files between the panes, out of the window and into it. Inside the window the page moves the files itself; when the
 * pointer leaves the window, the host continues with a drag of the system and reports where the pointer is.
 */
export function useFileDrag(options: Options) {
  const [over, setOver] = useState<(DropTarget & { label: string }) | null>(null);
  const latest = useRef(options);
  latest.current = options;
  const outside = useRef<{ id: string; from: Side; items: FileEntry[] } | null>(null);

  const look = (from: Side | null, items: FileEntry[], x: number, y: number): DropTarget | null => {
    let target = under(x, y);
    let label = target && latest.current.describe(from, items, target);
    if (target?.folder && !label) {
      target = { ...target, folder: null };
      label = latest.current.describe(from, items, target);
    }
    const next = target && label ? { ...target, label } : null;
    setOver((prev) => (prev?.side === next?.side && prev?.folder === next?.folder && prev?.label === next?.label ? prev : next));
    return next;
  };

  useEffect(
    () =>
      onEvent((e) => {
        const drag = outside.current;
        if (e.event !== 'sftp.dragMoved' || !drag || e.transferId !== drag.id) return;
        if (e.inside) look(drag.from, drag.items, e.x, e.y);
        else setOver(null);
      }),
    [],
  );

  const continueOutside = (from: Side, items: FileEntry[]) => {
    const dragOut = latest.current.dragOut;
    if (!dragOut) return false;
    const id = crypto.randomUUID();
    outside.current = { id, from, items };
    setOver(null);
    dragOut(from, items, id)
      .then((r) => {
        const target = r.inside ? look(from, items, r.x, r.y) : null;
        if (target) latest.current.drop(from, items, target);
      })
      .catch((e: unknown) => latest.current.fail(e))
      .finally(() => {
        outside.current = null;
        setOver(null);
      });
    return true;
  };

  /** Call on pointerdown on a row. */
  const start = (e: PointerEvent<HTMLElement>, from: Side, items: FileEntry[], onStart: () => void) => {
    const row = e.currentTarget;
    let target: DropTarget | null = null;
    pointerDrag(e, row, {
      ghost: () => ghostOf(row, items),
      onStart,
      onOver: (_hit, x, y) => {
        target = look(from, items, x, y);
      },
      onLeave: () => continueOutside(from, items),
      onDrop: () => {
        setOver(null);
        if (target) latest.current.drop(from, items, target);
      },
      onCancel: () => setOver(null),
      landing: () => null,
    });
  };

  /** Files of another program. Everything else that is dragged over the page is refused, so it is never opened in the window. */
  const zone = {
    onDragOver: (e: DragEvent) => {
      e.preventDefault();
      const files = latest.current.dragOut && !outside.current && e.dataTransfer.types.includes('Files');
      const target = files ? look(null, [], e.clientX, e.clientY) : null;
      e.dataTransfer.dropEffect = target ? 'copy' : 'none';
    },
    onDragLeave: (e: DragEvent) => {
      if (!outside.current && !e.currentTarget.contains(e.relatedTarget as Node | null)) setOver(null);
    },
    onDrop: (e: DragEvent) => {
      e.preventDefault();
      if (outside.current) return;
      const target = latest.current.dragOut ? look(null, [], e.clientX, e.clientY) : null;
      setOver(null);
      if (!target) return;
      api
        .localDropped([...e.dataTransfer.files])
        .then((paths) => {
          if (paths.length === 0) throw new Error('These files cannot be read. Save them in a folder first.');
          latest.current.dropFiles(paths, target);
        })
        .catch((err: unknown) => latest.current.fail(err));
    },
  };

  return { over, start, zone };
}
