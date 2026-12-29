import { useState } from 'react';
import type { ToastFn } from './appState';
import { api } from './bridge';
import { readTextAuto } from './files';
import type { ImportKind } from './ImportPage';

export function useImport(activeWorkspace: string, refresh: () => Promise<void>, toast: ToastFn) {
  /** The file that waits for its mRemoteNG master password. */
  const [mpwPrompt, setMpwPrompt] = useState<string | null>(null);

  async function importFile(kind: ImportKind, file?: File, textOverride?: string, masterPassword?: string) {
    try {
      const text = textOverride ?? (file ? await readTextAuto(file) : '');
      const r =
        kind === 'mremoteng' ? await api.importMremoteng(text, activeWorkspace, masterPassword)
        : kind === 'sshconfig' ? await api.importSshConfig(text, activeWorkspace)
        : kind === 'csv' ? await api.importCsv(text, activeWorkspace)
        : await api.importPutty(kind === 'putty-reg' ? text : undefined, activeWorkspace);
      await refresh();
      const parts = [`${r.imported} host${r.imported === 1 ? '' : 's'} imported`];
      if (r.duplicates) parts.push(`${r.duplicates} already present`);
      if (r.skipped) parts.push(`${r.skipped} skipped (not supported)`);
      if (r.keysImported) parts.push(`${r.keysImported} key${r.keysImported === 1 ? '' : 's'} imported`);
      if (r.keysSkipped) parts.push(`${r.keysSkipped} key file${r.keysSkipped === 1 ? '' : 's'} not usable (missing or protected by a passphrase)`);
      if (r.passwordsFailed) parts.push(`${r.passwordsFailed} password${r.passwordsFailed === 1 ? '' : 's'} could not be decrypted`);
      toast(parts.join(', ') + '.');
    } catch (e) {
      const msg = (e as Error).message;
      if (kind === 'mremoteng' && msg.includes('MREMOTENG_PASSWORD')) {
        setMpwPrompt(textOverride ?? (file ? await readTextAuto(file) : ''));
        return;
      }
      toast(msg, 'error');
    }
  }

  return { mpwPrompt, setMpwPrompt, importFile };
}
