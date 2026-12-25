import { useEffect, useRef } from 'react';
import type { Phase, ToastFn } from './appState';
import { api, isNative } from './bridge';
import { getUiSettings } from './uiSettings';
import { offerUpdate } from './updates';

export function useUpdateNotices(phase: Phase, toast: ToastFn) {
  const finishedAsked = useRef(false);
  useEffect(() => {
    if (!isNative || phase === 'loading' || finishedAsked.current) return;
    finishedAsked.current = true;
    void api
      .updateFinished()
      .then((u) => (u.version ? toast(`Update successful. You now have version ${u.version}.`, 'ok', 10_000) : undefined))
      .catch(() => undefined);
  }, [phase, toast]);

  // Once per start: look for a newer version (can be switched off in Settings).
  const updateAsked = useRef(false);
  useEffect(() => {
    if (!isNative || phase !== 'ready' || updateAsked.current || !getUiSettings().checkUpdates) return;
    updateAsked.current = true;
    void api
      .updateCheck()
      .then((u) => (u.available ? offerUpdate(u, toast) : undefined))
      .catch(() => undefined);
  }, [phase, toast]);
}
