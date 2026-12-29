# Working on MultiServerView

Handover for anyone who continues the work. User documentation is in `README.md` and `docs/`, build and test commands are in `docs/development.md`. Update this file with every change to architecture, processes or open points.

## What it is

Desktop app for SSH, SFTP, RDP, VNC, Telnet, serial, WinRM, Android devices and web consoles with an encrypted vault. Windows, Linux and macOS share one host and one interface.

| Part | Role |
|---|---|
| `src/MultiServerView.Core` | Vault, crypto, sync sources, SSH/SFTP (SSH.NET), importers, MCP protocol. No UI, no platform code |
| `src/MultiServerView.Host` | `Bridge.*.cs` answers the calls of the interface, plus MCP tools, web proxy, RDP proxy, automatic saving |
| `src/MultiServerView.App` | Windows window (WinForms, WebView2), native RDP control, self-test in `MainForm.Smoke.cs` |
| `src/MultiServerView.Linux` | Linux and macOS window (Photino), self-test in `SelfTest.cs` |
| `src/MultiServerView.Cli` | `msv` command line tool |
| `ui/` | React and TypeScript, built into `src/MultiServerView.App/wwwroot` |

.NET 10 (support until November 2028), Node 24, React 18, Vite.

## How the parts talk

- The interface sends `{ id, method, params }`, `Bridge.DispatchAsync` answers `{ id, result }` or `{ id, error }`. The part of the method before the dot decides which file answers (`Bridge.Vault.cs`, `Bridge.Hosts.cs`, `Bridge.Terminal.cs` and so on), a new prefix has to be added there. Types: `ui/src/bridge.ts`. Every new method needs an entry in the mock there, so that `npm run dev` keeps working.
- The host pushes events (`ssh.data`, `vault.changed`, ...). The MCP terminals listen to the same events, so a tap runs for all terminal output and must stay cheap.
- MCP tools (`McpAppTools.cs`) call the same bridge methods as the interface. Limits (read only, workspaces, local files) and the confirmations are checked there.

## Unlocking with the device

`DeviceUnlock` (Core) encrypts the vault key for a P-256 key of the device (ECDH, HKDF, AES-GCM) after every unlock with the master password. `device-unlock.json` holds the public key and an encrypted handle, the result itself only lives in memory that a restart clears.

| | Key | Memory until the restart |
|---|---|---|
| Windows, `WindowsHelloKeys.cs` | The signature of Windows Hello over a fixed challenge decrypts the private key | Volatile registry key `HKCU\Software\MultiServerView\Session` |
| macOS, `TouchIdKeys.cs` and `packaging/macos/touchid` | Private key in the Secure Enclave, bound to the current fingerprints | POSIX shared memory |

The keychain is not an option on macOS: without an Apple developer signature it refuses entries with Touch ID (error -34018). The Swift library is built by `build-app.sh`, so Touch ID is only offered in the packaged app.

`Unlock.tsx` asks for the gesture by itself at the start, `offerDeviceUnlock.ts` asks once after an unlock with the master password whether to turn it on (`deviceUnlockAsked` in the interface settings).

## How the interface is built

`ui/src/App.tsx` holds the shared state and puts the parts together:

| File | Contents |
|---|---|
| `useTabs.ts`, `useTabDrag.ts` | Open tabs, split views, dragging tabs |
| `useHosts.ts`, `useImport.ts` | Saving, deleting and arranging hosts, workspaces, importing files |
| `useVmStates.ts`, `useMcpScreens.ts` | Power state of VMs, screens operated by AI tools |
| `useSavedTabs.ts`, `RestoreTabs.tsx` | Remembering the open tabs (`tabs.json` through `app.openTabs`) and offering them again. Tabs that need a visible window are `asleep` until they are shown |
| `TerminalView.tsx`, `TerminalFind.tsx`, `reconnect.ts` | Terminal, search in its output, connecting again after a lost connection |
| `useShortcuts.ts`, `useAutoLock.ts`, `useUpdateNotices.ts` | Keyboard, automatic lock, update messages |
| `TabBar.tsx`, `HomeNav.tsx`, `SessionViews.tsx` | Tab bar, left menu, content of all open tabs |
| `SftpView.tsx`, `SftpPane.tsx`, `useSftpPane.ts` | SFTP tab, one of its two panes, state of a pane |
| `useFileDrag.tsx`, `dragArrange.ts` | Dragging files, dragging in general |
| `appState.ts` | Shared types and constants |

### Web tabs

Windows shows a real browser (`BrowserManager.cs`) and the host commands it with `web.command`. Linux and macOS show a frame with the page from `WebProxy.cs`. There the interface keeps the history (`webHistory.ts`), because the history of the web view is shared by all frames of the window. Every page gets the script `WebRewriter.NavigationJs`, which reports its address to the interface. For the address bar, back, forward and reload, `web.navigate` returns a new single-use address for the frame. Addresses of other sites open in the system browser and never through a proxy: cookies do not know ports, so such a site could read the cookies of the devices on `127.0.0.1`.

## Dragging files

Inside the window the page drags on its own (`useFileDrag.tsx`), the same on every system. When the pointer leaves the window, `sftp.dragOut` continues with a drag of the system and reports the position with `sftp.dragMoved`; if the files are dropped back on the window, the page does the transfer. `FileDrag.cs` (Host) downloads the files.

- Windows (`App/FileDrag.cs`): programs get the paths while the mouse moves, the download into a private temporary folder starts only after the drop. Explorer reads the paths several times while it stands still and then once more in the background (`IDataObjectAsyncCapability`, after `StartOperation`): only then the download starts. Other programs wait in the drop, `KeepAnswering` keeps this window alive meanwhile. Dropping server files on a program icon in Explorer therefore does not work, the transfer list says so.
- The start of a drag must not wait for anything (no disk, no network): if the button is released before the system has taken over, the drop is lost. The window may lose the focus at any time, Explorer takes it shortly after a drop (`blur` in `dragArrange.ts`).
- Temporary folders: a window only removes its own when it is locked or closed (`PrivateTemp.RemoveOwn`), another one may still be downloading. What is left over goes after a day.
- macOS (`Linux/MacFileDrag.cs`): file promises, Finder names the target after the drop. The page never sees the button being released, so a release is sent to it at the end, otherwise it ignores the next press. Written against the Objective-C runtime, without another package.
- Files dropped on the window: on Windows their paths come with the message of the page (`postMessageWithAdditionalObjects`), on macOS from the pasteboard of the drag. Linux has neither direction.

## Android

`Core/Android` runs `adb` of the Android platform tools, `Bridge.Android.cs` answers `android.*` and `scrcpy.*`, `AndroidService.cs` serves the `android_*` tools.

- `adb` is only looked for in fixed folders and `ANDROID_HOME` (`Adb.Find`), never in the `PATH`. Arguments are passed as a list, serial numbers go through `AdbAddress`. The adb server belongs to all programs of the PC: never stop it.
- A host has two kinds of tabs: `session` is the shell, `screen` the live screen (`AndroidView.tsx`).
- Live screen: `ScrcpySession` copies the embedded scrcpy server to the device and joins its two sockets into one stream, which `WebSocketTcpProxy` passes to the page. `scrcpy.ts` reads the video (WebCodecs) and writes the input. Server and `scrcpy.ts` must have the same version, see `Core/Android/scrcpy/README.md`.
- `ServerEntry.AiAccess` allows AI tools to use a device. It is off by default, only the person can switch it on, `update_host` takes it away when the address changes. It is checked for every call, also for `screen_*` on a tab the person opened.

## Rules that must hold

- Secrets do not leave the host. Host lists carry `hasPassword`, the password itself is only read with `servers.password`. Keys, identities and tokens only have `has...` fields. `servers.save` without `password` keeps the stored one.
- The history never contains typed text or secrets: use `LogSecrets.Hide` and `HistoryStore.TypedText`.
- AI tools need a confirmation in the window for identities on new addresses, for removing a trusted server key and for remote port forwards.
- Unlocking with Windows Hello or Touch ID (`DeviceUnlock.cs`) must stay bound to a key that the system releases only after the gesture, never just a yes or no in front of a stored key. The vault key does not go on disk for it: the first unlock after a restart needs the master password.
- Files that must not get lost are written with `AtomicFile`.
- Terminal output goes through `SshPump`, which keeps the order. Input goes through `sshInput` in `bridge.ts`: the host answers calls in parallel, so the next keys wait until the ones before have arrived.
- `ssh.closed` has a reason only when the connection was lost. The terminal reconnects by itself only then.
- A terminal that reconnects by itself must not take the keyboard away from another terminal.
- The Linux and macOS window uses the same few ports at every start (`StaticFileServer`). The web view keeps the interface settings per port, a random one would lose them.
- Web tabs stay on `127.0.0.1`. Another loopback address breaks the access cookie in WebKit.
- Features must not require a separate download of other software. Exception: Android hosts need `adb`, the host details say so if it is missing.
- No secrets, vault files or build output in the repository (it is public).

## Tests

- `dotnet test tests/MultiServerView.Core.Tests`. SSH tests are skipped without a local server, `scripts/test-sshd.sh` prepares one. The Check workflow runs them on Linux. The Android test needs `MSV_ADB_TEST_SERIAL` and operates that device, so use an emulator.
- `multiserverview --selftest <folder>` tests the Linux and macOS host. `selftest.yml` runs the Windows window with real connections and real mouse drags to and from Explorer (started by hand).
- The Windows app also compiles on Linux: `dotnet build src/MultiServerView.App -p:EnableWindowsTargeting=true`.
- The interface has a type check but no tests of its own.

## Versions and releases

The version is in `src/Directory.Build.props`. A tag `v*` starts `release.yml`.

## Open points

- Android was only tried with an emulator on Windows: Wi-Fi pairing, jump hosts, real devices and the live screen in the web views of Linux and macOS (WebCodecs) are untested.
- The dialogs of Windows Hello and Touch ID cannot be tested on the build machines (no PIN, no finger). After changes there, try them once on real devices.
- Updates are checked against a checksum but not signed. A signature needs a key that is kept outside the repository.
- `VaultStore.List` and `Find` return the live objects. Use `Clone()` before changing one.
- An unknown server is recognized by its error text (`HostConfirmedAsync`), a typed exception would be safer.
