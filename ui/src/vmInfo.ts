import type { Server } from './types';

/** Which virtual machine a host controls (Proxmox: "connection:node:vmid"), so it is clear what a power button starts. */
export interface VmInfo {
  /** "ID 112" */
  short: string;
  /** "Proxmox ID 112 on node pve" */
  long: string;
  id: string;
  node: string;
}

export function vmInfo(s: Pick<Server, 'proxmoxRef' | 'vmwareRef'>): VmInfo | null {
  const parts = s.proxmoxRef.split(':');
  if (parts.length === 3 && /^\d+$/.test(parts[2])) return { short: `ID ${parts[2]}`, long: `Proxmox ID ${parts[2]} on node ${parts[1]}`, id: parts[2], node: parts[1] };
  if (s.vmwareRef) {
    const file = s.vmwareRef.split(/[\\/]/).pop() ?? s.vmwareRef;
    return { short: file, long: `VMware ${s.vmwareRef}`, id: file, node: '' };
  }
  return null;
}
