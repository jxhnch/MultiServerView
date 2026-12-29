export type Protocol = 'ssh' | 'rdp' | 'vnc' | 'teamviewer' | 'telnet' | 'serial' | 'winrm' | 'web' | 'android' | 'local';

/** Protocols that are a text terminal (the same terminal view). */
export const isTerminalProtocol = (p: Protocol) => p === 'ssh' || p === 'telnet' || p === 'serial' || p === 'winrm' || p === 'android' || p === 'local';
export type AuthMethod = 'password' | 'key';

export interface Server {
  id: string;
  name: string;
  host: string;
  port: number;
  protocol: Protocol;
  username: string;
  /** Only set while editing: a saved password stays in the host (C#). Missing = unchanged. */
  password?: string;
  hasPassword?: boolean;
  auth: AuthMethod;
  keyId: string;
  identityId: string;
  jumpHostId: string;
  os: string;
  /** Top level (e.g. a teacher): the UI shows only one workspace at a time. */
  workspace: string;
  /** Origin if the host was imported from Proxmox (empty = created by hand). */
  proxmoxRef: string;
  /** Origin if the host was imported from VMware Workstation (path of the .vmx, lowercase). */
  vmwareRef: string;
  /** For Wake-on-LAN. */
  macAddress?: string;
  /** Android only: AI tools (MCP) may see and operate this device. */
  aiAccess?: boolean;
  group: string;
  /** Position chosen by drag and drop; 0 or missing = by name. */
  sortOrder?: number;
  tags: string[];
  favorite: boolean;
  lastUsed: string | null;
  notes: string;
}

/** A device adb sees on this PC. */
export interface AndroidDeviceInfo {
  serial: string;
  /** device = ready, unauthorized = not confirmed on the device yet, offline ... */
  state: string;
  model: string;
}

/** Private keys stay in the host (C#). The UI only sees this info. */
export interface KeyInfo {
  id: string;
  name: string;
  kind: string;
  hasPassphrase: boolean;
  publicKey: string;
  fingerprint: string;
  updatedAt: string;
}

/** Reusable credentials. The password itself stays in the host. */
export interface Identity {
  id: string;
  name: string;
  username: string;
  hasPassword: boolean;
  auth: AuthMethod;
  keyId: string;
}

export interface Snippet {
  id: string;
  name: string;
  command: string;
  autoRun: boolean;
}

export type ForwardType = 'local' | 'remote' | 'dynamic';
export interface ForwardRule {
  id: string;
  name: string;
  serverId: string;
  type: ForwardType;
  bindHost: string;
  bindPort: number;
  destHost: string;
  destPort: number;
}
export interface ForwardItem {
  rule: ForwardRule;
  running: boolean;
}

export interface KnownHost {
  id: string;
  fingerprint: string;
}

export interface HistoryEntry {
  id: string;
  serverId: string;
  serverName: string;
  host: string;
  kind: 'ssh' | 'sftp' | 'rdp' | 'vnc' | 'forward' | 'mcp' | 'android';
  startedAt: string;
  endedAt: string | null;
  result: 'running' | 'ok' | 'error';
  message: string;
}

export interface FileEntry {
  name: string;
  path: string;
  isDir: boolean;
  size: number;
  modified: string;
  mode: string;
  isLink?: boolean;
}
export interface FileStat {
  name: string;
  path: string;
  isDir: boolean;
  isLink: boolean;
  size: number;
  items: number;
  /** Unix permission bits (e.g. 493 = 0755); -1 for local files. */
  permissions: number;
  mode: string;
  owner: number;
  group: number;
  modified: string;
  accessed: string;
}
export interface BrowseResult {
  path: string;
  parent: string;
  entries: FileEntry[];
}

/** Settings of the host process (C#). */
export interface HostSettings {
  sshKeepAliveSeconds: number;
  sshConnectTimeoutSeconds: number;
  /** Write every terminal session into a text file. */
  recordSessions: boolean;
  /** Empty = Documents/MultiServerView/Recordings. */
  recordFolder: string;
  rdpColorDepth: number;
  rdpClipboard: boolean;
  rdpDrives: boolean;
  rdpDynamicResize: boolean;
  rdpWarnOnCertificate: boolean;
  mcpEnabled: boolean;
  mcpPort: number;
  mcpToken: string;
  mcpReadOnly: boolean;
  mcpLocalFiles: boolean;
  mcpAllowedWorkspaces: string[];
}

export type SourceMode = 'local' | 'folder' | 'gist' | 'supabase';

/** Where the vault is stored. */
export interface SourceInfo {
  configured: boolean;
  mode: SourceMode;
  folder: string;
  url: string;
  anonKey: string;
  email: string;
  hasPassword: boolean;
  lastSaved: string | null;
}

export type SourceState = 'local' | 'ready' | 'pending' | 'conflict' | 'error';
export interface SourceStatus {
  kind: string;
  state: SourceState;
  message: string;
  lastSaved?: string | null;
}

/** Lifecycle of a session (for the dot on the tab). */
export type SessionStatus = 'connecting' | 'connected' | 'closed' | 'error';

export const DEFAULT_PORT: Record<Protocol, number> = { ssh: 22, rdp: 3389, vnc: 5900, teamviewer: 0, telnet: 23, serial: 9600, winrm: 5986, web: 443, android: 0, local: 0 };

export const PROTOCOL_LABEL: Record<Protocol, string> = { ssh: 'SSH', rdp: 'RDP', vnc: 'VNC', teamviewer: 'TeamViewer', telnet: 'Telnet', serial: 'Serial', winrm: 'WinRM', web: 'Web', android: 'Android', local: 'This PC' };

export function emptyServer(): Server {
  return {
    id: '',
    name: '',
    host: '',
    port: 22,
    protocol: 'ssh',
    username: '',
    auth: 'password',
    keyId: '',
    identityId: '',
    jumpHostId: '',
    os: '',
    workspace: '',
    proxmoxRef: '',
    vmwareRef: '',
    group: '',
    tags: [],
    favorite: false,
    lastUsed: null,
    notes: '',
  };
}

/** A saved Proxmox connection. The token secret stays in the host (C#). */
export interface ProxmoxInfo {
  id: string;
  name: string;
  url: string;
  tokenId: string;
  hasSecret: boolean;
  /** Pinned certificate fingerprint ('' = the certificate is trusted system-wide). */
  certFingerprint: string;
  updatedAt: string;
}

export interface ProxmoxCert {
  /** The address that answered, with https and port filled in. */
  url: string;
  fingerprint: string;
  subject: string;
  notAfter: string;
  trusted: boolean;
}

export interface ProxmoxVmInfo {
  node: string;
  vmid: number;
  type: 'qemu' | 'lxc';
  name: string;
  status: string;
  pool: string;
  tags: string[];
  template: boolean;
  imported: boolean;
}

/** A VM from the VMware Workstation library. */
export interface VmwareVmInfo {
  vmx: string;
  name: string;
  guestOs: string;
  os: string;
  protocol: Protocol;
  connection: string;
  running: boolean;
  ip: string | null;
  imported: boolean;
}
