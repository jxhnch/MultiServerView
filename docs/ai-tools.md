# AI tools (MCP server)

[← Back to the README](../README.md)

An optional MCP server lets AI tools use the app the way you do. It is **off by default**.

## Setup

1. Open **AI tools** in the left menu and switch the server on.
2. Pick your tool: **Claude Code, Codex, Cursor, VS Code Copilot, Antigravity, Claude Desktop** or any other MCP client.
3. The page shows the exact command or config text, and can write it into the tool's config file with one click.

## What the AI can do

| Area | Actions |
|---|---|
| **Servers** | Run commands; read, write, upload, download, rename and delete files and change their permissions over SSH/SFTP; work in interactive terminals (sudo, top, editors, installers) |
| **Without SSH** | Telnet and serial consoles (switches, routers), and PowerShell on Windows servers through WinRM |
| **Android devices** | Screenshots, a list of the texts and buttons on the screen, taps, swipes, typing and keys, open, install and remove apps, copy files, read the system log, shell commands. Works without an open tab |
| **Virtual machines** | See the power state of Proxmox and VMware hosts and start, shut down, restart, suspend or force-stop them |
| **Remote desktops** | See and operate VNC screens, the live screen of Android devices (and RDP screens in the Linux app): screenshots, clicks, drag, scroll, typing and shortcuts |
| **Management** | Add, change and delete hosts, generate and install SSH keys, manage snippets, identities and port forwards |
| **This PC** | List, read, write and move files (deleting goes to the recycle bin) |

## Android

1. Save the device as an **Android** host and connect once, so the device accepts this PC.
2. Switch on **Allow AI tools to use this device** in the host details.
3. Ask your AI tool, for example: *"Open the settings on Pixel 8 and tell me the Android version."*

With the `android_*` tools no tab has to be open. If you want to watch, ask for the live screen (*"Open the screen of Pixel 8 and ..."*): the AI then uses the same tab as you, and text with umlauts or emoji works there. It goes through the clipboard of the device.

Installing an app from this PC and copying files to or from the device (`android_install`, `android_push`, `android_pull`) also need **Files on this PC** on the **AI tools** page.

Limits of the `android_*` tools: `adb` types only the characters of a US keyboard. Apps can block screenshots (the picture is black then). Text fields for passwords are listed without their content, but a screenshot shows what is visible on the device.

## Security

> [!WARNING]
> Anything that has the token can use these actions while the vault is unlocked. Only enable the server when you want that.

- It listens on `127.0.0.1` only and needs the token shown on the **AI tools** page.
- Saved passwords and private keys are never shown to the AI.
- Every connection it makes appears under **Logs**.
- An Android device is off for AI tools until you switch on *Allow AI tools to use this device* in its host details. The AI cannot switch it on, and it goes off when the AI changes the address of the host. It also counts for a live screen you opened yourself.

If you want it to do less:

- **Read-only mode** offers only tools that look.
- You can limit it to selected workspaces.
