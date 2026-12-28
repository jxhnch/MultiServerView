import { useCallback, useEffect, useState } from 'react';
import { api } from './bridge';
import type { AndroidDeviceInfo } from './types';

const STATE: Record<string, string> = { device: 'ready', unauthorized: 'waiting for your OK on the device', offline: 'offline' };

/** Host details of an Android device: pick a connected one, pair over Wi-Fi, allow AI tools. */
export function AndroidCard({
  aiAccess,
  onAiAccess,
  onPick,
  toast,
}: {
  aiAccess: boolean;
  onAiAccess: (on: boolean) => void;
  /** Port 0 = USB: host is the serial number. */
  onPick: (host: string, port: number, model: string) => void;
  toast: (msg: string, kind?: 'ok' | 'error') => void;
}) {
  const [found, setFound] = useState<{ available: boolean; devices: AndroidDeviceInfo[] } | null>(null);
  const [error, setError] = useState('');
  const [address, setAddress] = useState('');
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);

  const load = useCallback(() => {
    setError('');
    return api
      .androidDevices()
      .then(setFound)
      .catch((e: Error) => setError(e.message));
  }, []);
  useEffect(() => void load(), [load]);

  function pick(d: AndroidDeviceInfo) {
    const m = /^\[?([^\]]+?)\]?:(\d{1,5})$/.exec(d.serial);
    if (m) onPick(m[1], Number(m[2]), d.model);
    else onPick(d.serial, 0, d.model);
  }

  async function pair() {
    setBusy(true);
    try {
      await api.androidPair(address.trim(), code.trim());
      toast('Paired. Now enter the address and port shown on the Wireless debugging page of the device.');
      setCode('');
      await load();
    } catch (e) {
      toast((e as Error).message, 'error');
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <div className="group-card">
        <h3>Device</h3>
        {found && !found.available && (
          <p className="hint">
            adb was not found on this PC. Install the Android SDK platform tools (Windows: <code>winget install Google.PlatformTools</code>, Linux: package <code>adb</code> or{' '}
            <code>android-tools</code>) or set <code>ANDROID_HOME</code>.
          </p>
        )}
        {error && <div className="error">{error}</div>}
        {found?.available && found.devices.length === 0 && <p className="hint">No device connected. Switch on USB debugging in the developer options of the device and plug it in, or pair it over Wi-Fi.</p>}
        {found?.devices.map((d) => (
          <button type="button" key={d.serial} onClick={() => pick(d)} title="Use this device" style={{ whiteSpace: 'normal', overflowWrap: 'anywhere', textAlign: 'left' }}>
            {d.model ? `${d.model} (${d.serial})` : d.serial}, {STATE[d.state] ?? d.state}
          </button>
        ))}
        <button type="button" className="link" onClick={() => void load()}>
          Search again
        </button>
        <p className="hint">
          USB and emulators: serial number and port 0. Wi-Fi: address and port of the Wireless debugging page; this port changes when wireless debugging is switched on again. Port 5555 (<code>adb tcpip</code>) is not encrypted, use it only in trusted networks or through a jump host.
        </p>
        <details className="small">
          <summary>Pair over Wi-Fi (Android 11 and later)</summary>
          <p className="hint">On the device: Developer options, Wireless debugging, Pair device with pairing code.</p>
          <label className="field">
            <span>Pairing address and port</span>
            <input value={address} onChange={(e) => setAddress(e.target.value)} placeholder="192.168.1.20:37123" spellCheck={false} />
          </label>
          <label className="field">
            <span>Pairing code</span>
            <input value={code} onChange={(e) => setCode(e.target.value)} placeholder="6 digits" inputMode="numeric" autoComplete="off" />
          </label>
          <button type="button" disabled={busy || !address.trim() || !code.trim()} onClick={() => void pair()}>
            {busy ? 'One moment…' : 'Pair'}
          </button>
        </details>
      </div>

      <div className="group-card">
        <h3>AI tools</h3>
        <label className="toggle-row">
          <span>Allow AI tools to use this device</span>
          <input type="checkbox" checked={aiAccess} onChange={(e) => onAiAccess(e.target.checked)} />
        </label>
        <p className="hint">
          Off by default. When on, an AI tool with the MCP token can see everything on the screen (also messages and one-time codes) and operate the device, unless read-only mode is on. It switches itself off when an AI tool changes the address.
        </p>
      </div>
    </>
  );
}
