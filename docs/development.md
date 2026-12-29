# Development

[← Back to the README](../README.md)

Contributions are welcome: open an issue or a pull request. Please note the [license](../LICENSE) terms for contributions.

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Node.js 24+](https://nodejs.org)

## Build

Run the tests, build the UI and publish to `publish\MultiServerView.exe` (Windows):

```bat
scripts\publish.cmd
```

For quick experiments:

```bash
cd ui && npm install && npm run build
cd ..
dotnet run --project src/MultiServerView.App
```

> [!NOTE]
> `dotnet publish` does not rebuild the UI. Always run `npm run build` in `ui/` first.

## UI development

In the browser, with demo data and a demo shell:

```bash
cd ui && npm install && npm run dev
```

Against the real window with hot reload (Command Prompt, while `npm run dev` is running):

```bat
set MSV_DEV_URL=http://localhost:5173
dotnet run --project src/MultiServerView.App
```

## Tests

The tests also run on Linux and macOS:

```bash
dotnet test tests/MultiServerView.Core.Tests
```

The SSH/SFTP/tunnel integration tests need a local sshd on `127.0.0.1:2222` and `MSV_SSH_TEST_DIR` pointing to the folder with the test keys. Without it they are reported as skipped. On a Linux test machine `sudo scripts/test-sshd.sh /tmp/sshtest $USER` prepares both (it creates the user `msvtest` with a known password, so only use it on a throwaway machine; the server listens on localhost only). The Android test needs `MSV_ADB_TEST_SERIAL` (it operates the device: use an emulator, e.g. `emulator-5554`).

## Project layout

| Folder | Contents |
|---|---|
| `src/MultiServerView.Core` | Vault and crypto, vault sources (folder, GitHub, Supabase), SSH/SFTP/tunnels (SSH.NET), VNC bridge, importers. Platform independent (.NET 10) |
| `src/MultiServerView.Host` | Shared host logic: bridge to the UI, automatic saving to the vault source, MCP service, web proxy |
| `src/MultiServerView.App` | Windows app: WinForms window with WebView2, RDP hosting, DPAPI, self-test |
| `src/MultiServerView.Linux` | Linux app (Photino) and its self-test |
| `src/MultiServerView.Cli` | The `msv` command line tool |
| `ui/` | Interface in React and TypeScript (Vite), with xterm.js and noVNC |
| `tests/` | xUnit tests |
| `installer/` | Inno Setup script for the Windows installer |
| `packaging/linux/` | Linux packages and `PKGBUILD` |
| `docs/` | Documentation, Supabase SQL, screenshots |

## How RDP works

| | Windows | Linux and macOS |
|---|---|---|
| Remote screen | Native control `mstscax` over the page (`RdpManager.cs`, `RdpView.tsx`) | IronRDP in a canvas (`RdpWebView.tsx`), through the local proxy `RdpWebProxy.cs` |
| Special keys | `RdpKeys.cs` and `KeyboardText.cs`, sent with `SendKeys` of the control | Key events in the page (`rdpInput.ts`) |
| Full screen | Full screen of the control with its own bar | The window goes full screen, the page draws the bar |

The buttons and the *Remote* menu are one component for both (`RdpToolbar.tsx`). Add new entries there, so that the systems stay the same. The native control lies above the page: while the menu is open, the page reports its position and `RdpManager` leaves a hole there.

The workflow *Self-test (Windows, manual)* signs in to a real RDP session and checks the menu, typing and full screen.

Releases are built by [`release.yml`](../.github/workflows/release.yml) when a version tag (`v*`) is pushed.
