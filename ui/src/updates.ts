import { api, getPlatform, type UpdateStatus } from './bridge';
import { askConfirm } from './Confirm';

/** Shows "new version available" and, if the user agrees, installs it (installed app) or opens the download page. */
export async function offerUpdate(u: UpdateStatus, toast: (msg: string, kind?: 'ok' | 'error') => void): Promise<void> {
  const notes = u.notes.trim().split('\n').slice(0, 8).join('\n');
  if (u.canInstall) {
    const yes = await askConfirm(`Version ${u.version} is available (you have ${u.current}).${notes ? '\n\n' + notes : ''}\n\nInstall it now? MultiServerView closes and starts again by itself.${u.installHint ? '\n\n' + u.installHint : ''}`, {
      title: 'Update available',
      confirmLabel: 'Install and restart',
    });
    if (!yes) return;
    toast('Downloading the update, the app restarts by itself…');
    try {
      await api.updateInstall();
    } catch (e) {
      toast((e as Error).message, 'error');
    }
    return;
  }
  const { platform } = await getPlatform();
  const reason =
    platform === 'macos'
      ? 'This copy cannot replace itself (the app is not in a folder you can write to). Move it to Applications, or download the new version from the releases page.'
      : platform === 'linux'
      ? 'This copy cannot update itself (it is not an AppImage or an installed package). Download the new version from the releases page.'
      : 'This copy cannot update itself (portable version).';
  const yes = await askConfirm(`Version ${u.version} is available (you have ${u.current}).${notes ? '\n\n' + notes : ''}\n\n${reason} Open the download page?`, {
    title: 'Update available',
    confirmLabel: 'Open download page',
  });
  if (yes && u.pageUrl) {
    try {
      const parsed = new URL(u.pageUrl);
      if (parsed.protocol === 'https:') window.open(parsed.toString(), '_blank', 'noopener,noreferrer');
    } catch {
      /* ignore invalid URL */
    }
  }
}
