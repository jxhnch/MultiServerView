# Installation

[← Back to the README](../README.md)

All downloads are on the [Releases page](https://github.com/jxhnch/MultiServerView/releases/latest). Each release includes `SHA256SUMS.txt` with checksums.

## Windows

| File | For |
|---|---|
| `MultiServerView-Setup-<version>.exe` | Installer wizard: no admin rights needed, Start menu entry, uninstaller. The app checks GitHub for a newer release at startup and installs it on request (switch off in *Settings → About*) |
| `MultiServerView-<version>-portable-win-x64.zip` | Portable: unpack anywhere and run `MultiServerView.exe` |

Nothing else has to be installed: .NET is bundled, and the WebView2 runtime is part of Windows 10/11.

### SmartScreen warning

If you see **"Windows protected your PC"**: the downloads are not code-signed yet. Code-signing certificates cost money and are tied to a verified identity, and SmartScreen also distrusts every new, little-downloaded program. The warning by itself does not mean the file is malware.

Click **More info → Run anyway**. To be sure you have the original, download only from this repository's Releases page. The whole source and the [build workflow](../.github/workflows/release.yml) are public, so you can also build it yourself.

## Linux

All Linux builds are `linux-x64`.

### Debian / Ubuntu

Installs the needed libraries automatically:

```bash
sudo apt install ./MultiServerView-<version>-linux-x64.deb
```

### Fedora / RHEL-based

Installs the needed libraries automatically:

```bash
sudo dnf install ./MultiServerView-<version>-linux-x64.rpm
```

### Arch-based

For Arch, Manjaro, EndeavourOS and CachyOS. Download the ready-made package and install it; pacman installs the needed libraries:

```bash
curl -LO https://github.com/jxhnch/MultiServerView/releases/latest/download/multiserverview-bin-x86_64.pkg.tar.zst
sudo pacman -U multiserverview-bin-x86_64.pkg.tar.zst
```

To update, run both commands again. To remove it: `sudo pacman -R multiserverview-bin`.

The package is not signed, so give pacman the downloaded file as above: with a web address instead of a file, pacman asks for a signature. Releases up to 1.11.0 have no ready-made package. You can also build it yourself with the [`PKGBUILD`](../packaging/linux/PKGBUILD) from a clone of this repository:

```bash
cd packaging/linux && makepkg -si
```

### AppImage or tar.gz

Run the AppImage:

```bash
chmod +x MultiServerView-*.AppImage && ./MultiServerView-*.AppImage
```

Or unpack the `.tar.gz` and run `multiserverview`.

Both need these packages from your distribution:

| Distribution | Packages |
|---|---|
| Debian / Ubuntu | `libwebkit2gtk-4.1-0 libgtk-3-0 libnotify4 xdg-utils` |
| Fedora / RHEL | `webkit2gtk4.1 gtk3 libnotify xdg-utils` |
| Arch | `webkit2gtk-4.1 gtk3 libnotify xdg-utils` (plus `fuse2` for AppImages, or run with `--appimage-extract-and-run`) |

### Differences to Windows

It is the same vault and UI, with these differences:

- RDP is drawn inside the app.
- The window uses the system title bar.
- Secrets are protected by a key file (mode 600) instead of DPAPI.
- Updates install themselves (*Install and restart*) for the **AppImage** (replaced in place) and for **.deb, .rpm and Arch packages** (the system asks for your administrator password once). A **.tar.gz** copy cannot update itself: download the new version from the Releases page.

`multiserverview --selftest <folder>` checks vault, vault sources, MCP and (with `MSV_SMOKE_SSH=host:port:user:password`) SSH/SFTP without opening a window.

## macOS

Needs macOS 12 or newer (Microsoft supports the bundled .NET 10 on macOS 15 and newer).

Download the `.dmg` (or `.zip`) for your Mac from the Releases page: **arm64** for Apple Silicon (M1 and newer), **x64** for Intel. Open the `.dmg` and drag *MultiServerView* into *Applications*.

The app is only ad-hoc signed, not notarized by Apple (that needs a paid developer account). The first time, macOS says it cannot verify the app. Start it once, then open *System Settings, Privacy & Security*, scroll down and click **Open Anyway** (macOS 15 and newer; on older versions a right click on the app, then Open, works too). Or run once in the Terminal:

```bash
xattr -dr com.apple.quarantine /Applications/MultiServerView.app
```

The command line tool `msv` is inside the app. To use it in any terminal:

```bash
sudo ln -s /Applications/MultiServerView.app/Contents/MacOS/msv /usr/local/bin/msv
```

It is the same app as on Linux (the system web view WKWebView instead of WebKitGTK), with these differences:

- RDP is drawn inside the app; *Remote → Open in the RDP client of this computer* uses the Microsoft "Windows App" if it is installed.
- Cmd shortcuts like other Mac apps (Cmd+K, Cmd+W, Cmd+1...9; switch off in Settings), and in an RDP screen Cmd works like Ctrl.
- Local terminals use zsh or bash. Files are moved to the Finder trash.
- Secrets are protected by a key file (mode 600) instead of DPAPI; data lives in `~/.config/MultiServerView`.
- Updates install themselves like on Windows (*Install and restart*), as long as the app sits in a folder you can write to (normally *Applications*).
- There is no SFTP-as-drive button.

## First start

You create a **master password** with at least 8 characters. **There is no recovery:** if you forget it, nobody can open your vault.

To remove your data completely, see [Start from zero](vault.md#start-from-zero).
