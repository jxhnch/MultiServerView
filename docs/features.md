# Features

[← Back to the README](../README.md)

- [Connections](#connections)
- [SFTP](#sftp)
- [Working with sessions](#working-with-sessions)
- [Organizing hosts](#organizing-hosts)
- [Import](#import)
- [msv command line](#msv-command-line)

## Connections

**SSH terminal.** A real terminal (xterm.js) with password or key login, host key verification (a new server's fingerprint has to be confirmed once), 10 color schemes, selectable fonts, and a password prompt after a failed login, just like PuTTY.

**RDP.** The native Windows RDP control (the same one `mstsc` and mRemoteNG use) right inside a tab. In the Linux and macOS apps, RDP is drawn inside the app. The bar above the screen is the same everywhere:

- **Remote menu** with Ctrl+Alt+Del, Task Manager, Start menu, Win+R/E/D/L, Alt+Tab, Alt+F4 and *Type the clipboard as key presses* (for login screens), and the RDP client of this computer.
- **Full screen** (⤢). Move the mouse to the top edge to leave it. On Windows, all key combinations such as Win+R and Alt+Tab then go to the remote PC.

Only in the Linux and macOS apps (adjustable under Settings, *Remote Desktop (RDP)*):

- **Cmd works like Ctrl** in the remote Windows screen (Cmd+C, V, A, Z, ...).
- **Signs in by itself** with the saved user and password, also on xrdp (Linux).
- **Keyboard layout** of this computer is passed on (or chosen in the settings), so that special characters arrive correctly.
- **Picture quality** Fast / Balanced / Sharp (Retina), also switchable during a session.
- **Reconnects automatically** after a lost connection, a network change or when the Mac wakes up.
- **Drop files** from the Finder onto the screen; they are copied to the remote PC (needs *Share clipboard*).

**VNC.** noVNC in a tab, including Ctrl+Alt+Del and clipboard.

**Local terminal.** A shell of this PC in a tab: PowerShell, Command Prompt, WSL or Git Bash on Windows, bash, zsh or fish on Linux. It is a real terminal (full-screen programs, Ctrl+C and resizing work), can be put into a split view and is found with `Ctrl+K`. Only these built-in shells can be started; nothing is saved in the vault, and the AI tools cannot open one.

**Telnet and serial.** The same terminal for network devices such as switches and routers: Telnet with proper option negotiation (not encrypted), and serial consoles (COM ports, `/dev/ttyUSB0`, any baud rate).

**WinRM (experimental).** A PowerShell prompt on a Windows server without SSH. HTTPS is recommended.

**Android.** The shell of an Android device in a terminal tab, through `adb`. Needs the Android SDK platform tools on this PC (Windows: `winget install Google.PlatformTools`, Linux: package `adb` or `android-tools`); they are looked for in the usual folders and in `ANDROID_HOME`.

- **Live screen:** *Screen* in the host details (or *Open live screen* in the context menu) shows the device in a tab, with the server of [scrcpy](https://github.com/Genymobile/scrcpy) that comes with the app. The mouse is the finger, the wheel scrolls, the right button is Back, the middle one Home, and you can type right away. `Ctrl+V` pastes the clipboard of this PC; characters without a key (umlauts, emoji) also go through the clipboard of the device. No sound. While the tab is open, a small program runs on the device; nothing stays installed. On Xiaomi devices, input needs *USB debugging (Security settings)* in the developer options.
- USB and emulators: serial number as address, port 0. The host details list the connected devices.
- Wi-Fi: address and port of *Wireless debugging*, after pairing once with the 6-digit code (also in the host details).
- Jump hosts can be used for network devices.
- AI tools can see and operate a device only if you allow it in its host details, see [AI tools](ai-tools.md).

**Web hosts (integrated browser).** Open the web page of a firewall, router, Proxmox or printer in a tab.

- On Windows it is a real browser (WebView2 with a private profile): pages look as usual, with back, forward, reload and an address bar. On macOS and Linux the page is shown through a local proxy, with the same buttons and address bar. There the tab only shows the host itself: other addresses open in the system browser.
- The saved user name and password are filled in on the device's own pages only, and sent once per tab. HTTP basic authentication works too.
- Jump hosts can be used.
- A self-signed certificate is accepted the first time and remembered like an SSH host key (see *Known Hosts*). A changed certificate is refused.
- The address does not need to be exact. When you open the host, the app tries http and https and the usual ports (443, 8443, 8006, 80, 8080), repairs typing mistakes such as `https//`, and saves the address that answers. An address typed with `https` is never changed to unencrypted `http`, and you get a message when only `http` works. Hosts behind a jump host are not tried.
- The page can also be opened in the system browser.

**TeamViewer.** Save a partner ID (and password) as a host and start the installed TeamViewer client with one click.

## SFTP

A two-pane file browser in the style of WinSCP. The left pane works on your PC too (recycle bin, Show in Explorer).

| Area | What you can do |
|---|---|
| **Transfer** | Drag & drop, whole folders, progress, speed and cancel, overwrite choices (all / only older / skip). Drop onto a folder or a part of the path to put files there; a note says what the drop will do |
| **Other programs** | On Windows and macOS drag files out of the window into Explorer, Finder, the desktop or another program, and from there onto the server. A download starts when you let go and runs in the background. On Windows, files of a server cannot be dropped directly on a program icon in Explorer, drop them into a folder first |
| **Navigate** | Editable path bar, back and forward history, bookmarks, sortable columns, filter, hidden-files switch; a reconnect opens the same folders again |
| **Select** | Multi-select with masks, right-click menus, move by dragging onto a folder. The buttons for the selected files are at the bottom of each side |
| **Edit** | Open remote files in your own editor (uploaded again on every save), or use the built-in text editor |
| **Inspect** | Change permissions (chmod, also recursive), folder sizes, SHA-256 checksums, compare folders |

**Safe transfers.** A file is first written next to its target and replaces it only when it is complete, so a cancelled transfer does not damage a file that was already there. Deleting or renaming a link acts on the link, never on what it points to. Links are not copied; a *move* then keeps the original.

**Two servers side by side.** Click the name *This PC* above the left pane to show another SSH host there. Copy and move then go straight from one server to the other: the data passes through your PC but is not written to its disk. Copying a folder onto or into itself is refused.

**F-keys:** F2 rename, F4 edit, F5 copy, F6 move, F7 new folder, Del delete, Alt+Enter properties.

## Working with sessions

- **Updates:** the app looks for a new version at the start, installs it on request and says after the restart that the update worked.
- **Host does not answer:** an RDP tab says after a few seconds what is wrong (machine off, port closed, Tailscale not running) and can start Tailscale and connect again with one click.
- **Jump hosts:** chain one or more SSH hosts for SSH, SFTP, tunnels, VNC, RDP and web hosts.
- **Port forwarding:** local (`-L`), remote (`-R`) and SOCKS5 (`-D`), start and stop with one click.
- **Session recording:** the *Rec* button of a terminal writes what it shows into a text file (no colours or control codes), or *Settings → Session recording* records every session automatically. Files go to `Documents/MultiServerView/Recordings` or a folder you choose. Typed passwords are not in them, but everything the server prints is.
- **Problems leave a trace:** if the window stops answering, a caught error happens or the browser part of the window crashes, a line goes into `crash.log` in the data folder (`%APPDATA%\MultiServerView`), with the bridge calls that were running at that moment. It contains no passwords. Windows itself records nothing for a frozen window.
- **Dropped connections:** an SSH terminal whose connection breaks (network gone, server restarted) connects again by itself, up to 8 times with growing pauses. After a network change or when the computer wakes up, it checks whether the server still answers. *Now* or `Ctrl+Shift+R` skips the wait, *Stop* ends it. After `exit`, a wrong password or a changed host key it stays closed, Enter reconnects. The new session is a fresh shell, so use tmux or screen for programs that must go on. Switch it off in *Settings → SSH and SFTP*. Modes the old session left on (mouse tracking of tmux, htop or Claude Code) are switched off, so the mouse does not type "35;171;12M" into the new shell.
- **Find in the terminal:** `Ctrl+Shift+F` (Mac `⌘F`) or the magnifier searches the whole scrollback, marks all matches and counts them. It starts at the newest one, Enter goes to older ones. In a split view it searches the terminal with the cursor.
- **Tabs of the last time:** after a start, an update or unlocking, the app offers to open the tabs again that were open before, split views included. Terminals connect right away, screens, web pages and SFTP when you open their tab. `Ctrl+Shift+T` (Mac `⇧⌘T`) does it by key, and also brings back a tab you closed. *Settings → Tabs* can open them without asking or leave them closed. Only the ids of the hosts are stored, on this computer (`tabs.json`).
- **Split view:** pull a terminal tab down into the window and drop it on the left or right half: it stands beside the terminal on screen (if you pull the tab you are looking at, beside the one you used before). Pull more tabs in to add them. The sessions keep running; nothing reconnects. A button on each pane gives it its own tab again. With broadcast you type once and send to all.
- **Virtual machine control:** hosts imported from Proxmox or VMware show a status dot. A small power button starts, shuts down, restarts, suspends or force-stops the VM.

## Organizing hosts

- **Workspaces:** one section per customer, teacher, project or lab, so you never stare at hundreds of hosts at once. Drag a workspace tab to rearrange the tabs; the order is saved in the vault, synced, and also used by the "All" view and by `msv`.
- **Quick switcher:** `Ctrl+K`, a search bar that also understands `ssh user@host`. Plus tabs, favorites, groups, OS logos, and a light and dark theme that follows your system unless you choose one.
- **Identities, keys and snippets:** reuse credentials across hosts, generate SSH keys, install the public key on a server with one click, and export a key as a file (the private key in OpenSSH format, or the `.pub` line) for ssh, Git or other programs. Snippets can contain `{{variables}}` that ask for values when you run them.
- **Groups in your order:** drag a group by its heading to move the whole group. `msv` lists them in the same order.
- **Groups by drag and drop:** drag a host (or several selected ones) onto another group to move it there. While you drag, areas appear at the bottom: one creates a new group, one takes the host out of its group.
- **Your own order:** drag a host to a new place in its section. Right-click and choose *Sort these hosts by name again* to undo it. `msv` lists the hosts in the same order.
- **Online status:** while the host list is on screen, each listed host gets a short TCP connection to its port once a minute (no login, nothing is sent). Green = it answers, orange = the machine answers but the port is closed, red = no answer. Hosts behind a jump host and serial hosts are not checked. Switch it off in *Settings → Host list*.
- **Wake-on-LAN:** enter a MAC address in the host details, then right-click the host and choose *Wake up*. It works in your own network.
- **Several hosts at once:** Ctrl+click or *Select*, then give them the same SSH key, identity or user name and password, move them to a workspace or delete them.
- **Signing in:** when a login is missing or fails, you can enter a password or pick an SSH key, and save it for the host.
- **Known hosts and history:** review and reset stored host keys (one by one or all at once), import the ones OpenSSH already knows (`~/.ssh/known_hosts` or any known_hosts file; hashed entries are matched to your hosts, a host you already trust with another key is never overwritten), and see your connection history (local only, no passwords).

## Import

Duplicates are skipped and existing hosts stay untouched.

| Source | Details | Saved passwords and keys |
|---|---|---|
| **Proxmox VE** | Read-only API token with certificate pinning. Adds VMs and containers with their IPs and operating systems, optionally with an SSH key as their login, and the Proxmox web interface as a *Web* host. The address may be typed without `https://` and port. Pools can become workspaces or groups. A VM that was off or had no guest agent keeps its name as address; *Find missing IPs* asks Proxmox again once it runs. The VM ID is shown on the host card, in the power menu and in the host form, so you know which machine a power button starts. Everything an import added can be deleted again with one click | Not readable |
| **VMware Workstation** | Reads your VM library, including addresses from running VMs and the VMware DHCP leases | Not readable |
| **mRemoteNG** | `confCons.xml` | Passwords, decrypted with its master password (default or custom) |
| **OpenSSH config** | `~/.ssh/config` | Keys referenced by `IdentityFile` |
| **PuTTY** | Directly from Windows or from a `.reg` file | Not readable |
| **CSV** | Your own list | Passwords |

PuTTY keys (`.ppk`) must be converted to OpenSSH format in PuTTYgen first. There is no Termius import.

## msv command line

Pick a server and connect from any terminal.

| Command | Result |
|---|---|
| `msv` | Pick from a list. Type to filter, Enter connects, Esc cancels |
| `msv <name>` | Connect right away, or pick from the matches |
| `msv list` | Print all servers |
| `msv --data <folder>` | Use another data folder |

It works for SSH, Telnet and serial hosts, in the same window. It asks for your master password and only reads the vault, so it also works while the app is open.

**Getting it on your PATH**

- **Windows installer:** tick the checkbox during setup.
- **Windows portable ZIP:** add the unpacked folder to your PATH yourself.
- **Linux packages** (`.deb`, `.rpm`): `msv` is installed in `/usr/bin`.
