import { api } from './bridge';
import { askConfirm } from './Confirm';
import { isMac } from './platform';
import { getUiSettings, setUiSettings } from './uiSettings';

/** Asks once, after unlocking with the master password, whether Windows Hello or Touch ID should be turned on. */
export async function offerDeviceUnlock(toast: (msg: string, kind?: 'ok' | 'error') => void) {
  if (getUiSettings().deviceUnlockAsked) return;
  const device = await api.deviceStatus().catch(() => null);
  if (!device?.available || device.enabled) return;

  const gesture = isMac ? 'your fingerprint' : 'your face, fingerprint or PIN';
  const yes = await askConfirm(
    `Open the vault with ${gesture} from now on? Anyone who can unlock this device that way can open the vault too. After a restart the master password is needed once.\n\nYou can change this at any time under Settings, Security.`,
    { title: `Unlock with ${device.name}?`, confirmLabel: 'Turn on', cancelLabel: 'No thanks' },
  );
  setUiSettings({ deviceUnlockAsked: true });
  if (!yes) return;
  try {
    if ((await api.deviceEnable()).enabled) toast(`${device.name} is turned on.`);
    else toast(`${device.name} was not turned on. You can do that later under Settings, Security.`);
  } catch (e) {
    toast((e as Error).message, 'error');
  }
}
