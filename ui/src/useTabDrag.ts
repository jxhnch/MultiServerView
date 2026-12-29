import { useRef, useState, type PointerEvent } from 'react';
import type { Tab } from './appState';
import { pointerDrag, useFlip } from './dragArrange';
import type { Tabs } from './useTabs';

export type SplitDrop = { side: 'left' | 'right'; partner: string } | { problem: string } | null;

/** Rearranging tabs by dragging, and pulling a terminal into the window for a split view. */
export function useTabDrag({ tabs, active, setActive, moveTab, isTerminalTab, splitPartner, mergeIntoSplit }: Tabs) {
  const [dragTab, setDragTab] = useState<string | null>(null);
  /** What a release over the window would do right now. */
  const [splitDrop, setSplitDrop] = useState<SplitDrop>(null);
  const tabbarRef = useRef<HTMLDivElement>(null);
  const bodyRef = useRef<HTMLDivElement>(null);
  useFlip(tabbarRef);

  function startTabDrag(down: PointerEvent<HTMLElement>, tab: Tab) {
    let drop: { side: 'left' | 'right'; partner: string } | null = null;
    const finish = () => {
      setDragTab(null);
      setSplitDrop(null);
    };
    pointerDrag(down, down.currentTarget, {
      onStart: () => setDragTab(tab.id),
      onOver: (hit, x, y) => {
        const bar = tabbarRef.current!.getBoundingClientRect();
        const body = bodyRef.current!.getBoundingClientRect();
        drop = null;
        if (y <= bar.bottom + 6) {
          // in the tab bar: change the order
          setSplitDrop(null);
          const over = hit?.closest<HTMLElement>('[data-tab]');
          if (over && over.dataset.tab !== tab.id) {
            const r = over.getBoundingClientRect();
            moveTab(tab.id, over.dataset.tab!, x > r.left + r.width / 2);
          } else if (hit?.closest('.tab-add')) {
            const last = [...tabbarRef.current!.querySelectorAll<HTMLElement>('[data-tab]')].pop()?.dataset.tab;
            if (last && last !== tab.id) moveTab(tab.id, last, true);
          }
          return;
        }
        // pulled into the window: the right or left half makes a split view
        if (!isTerminalTab(tab)) return setSplitDrop({ problem: 'Only terminals can be put side by side' });
        const partner = splitPartner(tab);
        if (!partner) return setSplitDrop({ problem: tabs.some((t) => t.id !== tab.id && isTerminalTab(t)) ? 'Open the terminal you want beside it first' : 'Open a second terminal for a split view' });
        const side = x > body.left + body.width / 2 ? 'right' : 'left';
        drop = { side, partner: partner.id };
        // show what the tab will stand beside
        if (active !== partner.id) setActive(partner.id);
        setSplitDrop(drop);
      },
      onDrop: () => {
        if (drop) mergeIntoSplit(tab.id, drop.partner, drop.side);
        finish();
      },
      onCancel: finish,
      landing: () => (drop ? null : (tabbarRef.current?.querySelector(`[data-tab="${tab.id}"]`) ?? null)),
    });
  }

  return { dragTab, splitDrop, tabbarRef, bodyRef, startTabDrag };
}
