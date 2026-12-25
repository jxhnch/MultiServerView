# Working on MultiServerView

Handover for anyone who continues the work. User documentation is in `README.md` and `docs/`, build and test commands are in `docs/development.md`. Update this file with every change to architecture, processes or open points.

## What it is

Desktop app for SSH, SFTP, RDP, VNC, Telnet, serial, WinRM and web consoles with an encrypted vault. Windows, Linux and macOS share one host and one interface.

| Part | Role |
|---|---|
| `src/MultiServerView.Core` | Vault, crypto, sync sources, SSH/SFTP (SSH.NET), importers, MCP protocol. No UI, no platform code |
| `src/MultiServerView.Host` | `Bridge.cs` answers the calls of the interface, plus MCP tools, web proxy, RDP proxy, automatic saving |
| `src/MultiServerView.App` | Windows window (WinForms, WebView2), native RDP control, self-test in `MainForm.Smoke.cs` |
| `src/MultiServerView.Linux` | Linux and macOS window (Photino), self-test in `SelfTest.cs` |
| `src/MultiServerView.Cli` | `msv` command line tool |
| `ui/` | React and TypeScript, built into `src/MultiServerView.App/wwwroot` |

.NET 10 (support until November 2028), Node 24, React 18, Vite.

## How the parts talk

- The interface sends `{ id, method, params }`, `Bridge.DispatchAsync` answers `{ id, result }` or `{ id, error }`. Types: `ui/src/bridge.ts`. Every new method needs an entry in the mock there, so that `npm run dev` keeps working.
- The host pushes events (`ssh.data`, `vault.changed`, ...). The MCP terminals listen to the same events, so a tap runs for all terminal output and must stay cheap.
- MCP tools (`McpAppTools.cs`) call the same bridge methods as the interface. Limits (read only, workspaces, local files) and the confirmations are checked there.

## Rules that must hold

- Secrets do not leave the host. Host lists carry `hasPassword`, the password itself is only read with `servers.password`. Keys, identities and tokens only have `has...` fields. `servers.save` without `password` keeps the stored one.
- The history never contains typed text or secrets: use `LogSecrets.Hide` and `HistoryStore.TypedText`.
- AI tools need a confirmation in the window for identities on new addresses, for removing a trusted server key and for remote port forwards.
- Files that must not get lost are written with `AtomicFile`.
- Terminal output goes through `SshPump`, which keeps the order.
- Web tabs stay on `127.0.0.1`. Another loopback address breaks the access cookie in WebKit.
- Features must not require a separate download of other software.
- No secrets, vault files or build output in the repository (it is public).

## Tests

- `dotnet test tests/MultiServerView.Core.Tests`. SSH tests are skipped without a local server, `scripts/test-sshd.sh` prepares one. The Check workflow runs them on Linux.
- `multiserverview --selftest <folder>` tests the Linux and macOS host. `selftest.yml` runs the Windows window with real connections (started by hand).
- The Windows app also compiles on Linux: `dotnet build src/MultiServerView.App -p:EnableWindowsTargeting=true`.
- The interface has a type check but no tests of its own.

## Versions and releases

The version is in `src/Directory.Build.props`. A tag `v*` starts `release.yml`.

## Open points

- `Bridge.cs` and `ui/src/App.tsx` are too long and should be split by area.
- Updates are checked against a checksum but not signed. A signature needs a key that is kept outside the repository.
- `VaultStore.List` and `Find` return the live objects. Use `Clone()` before changing one.
- An unknown server is recognized by its error text (`HostConfirmedAsync`), a typed exception would be safer.
