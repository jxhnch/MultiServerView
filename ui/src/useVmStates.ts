import { useCallback, useEffect, useMemo, useState } from 'react';
import type { ToastFn } from './appState';
import { api, isNative, type VmAction, type VmState } from './bridge';
import type { Server } from './types';
import { vmInfo } from './vmInfo';

/** Power state of imported VMs (Proxmox, VMware): looked at while the host list is visible. */
export function useVmStates(servers: Server[], visible: boolean, toast: ToastFn) {
  const [vmStates, setVmStates] = useState<Record<string, VmState>>({});
  const hasVms = useMemo(() => servers.some((s) => s.proxmoxRef || s.vmwareRef), [servers]);
  const loadVmStates = useCallback(() => {
    if (!isNative) return Promise.resolve();
    return api.vmsStatus().then(setVmStates).catch(() => undefined);
  }, []);
  useEffect(() => {
    if (!hasVms || !visible) return;
    void loadVmStates();
    const id = window.setInterval(() => void loadVmStates(), 15000);
    return () => window.clearInterval(id);
  }, [hasVms, visible, loadVmStates]);
  const vmPower = useCallback(
    async (s: Server, action: VmAction) => {
      const labels: Record<VmAction, string> = { start: 'Starting', shutdown: 'Shutting down', reboot: 'Restarting', suspend: 'Suspending', stop: 'Stopping' };
      try {
        await api.vmsPower(s.id, action);
        const vm = vmInfo(s);
        toast(`${labels[action]} ${s.name}${vm ? ` (${vm.short})` : ''}…`);
        // look again a few times: the state changes a moment later
        for (const wait of [1500, 3000, 5000, 8000]) {
          await new Promise((r) => setTimeout(r, wait));
          await loadVmStates();
        }
      } catch (e) {
        toast((e as Error).message, 'error');
      }
    },
    [toast, loadVmStates],
  );

  return { vmStates, vmPower };
}
