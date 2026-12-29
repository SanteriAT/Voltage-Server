# Voltage Server for Linux

The same server as on Windows and Mac, with the Mac version's window (Avalonia). Phones pair and
connect the same way, and backups work on all three.

## Install

You need a 64-bit desktop Linux with glibc (Ubuntu 22.04, Debian 12, Fedora 40 or newer, and others
of the same age). Pick the package for your processor: `x64` for Intel and AMD, `arm64` for ARM, such
as a Raspberry Pi with a 64-bit system.

```bash
tar -xzf VoltageServer-linux-x64-<version>.tar.gz
./VoltageServer-linux-x64-<version>/install.sh
```

Then open **Voltage Server** from the app menu. The installer needs no administrator rights: the
program goes to `~/.local/opt/voltage-server`. To update, install the newer package the same way; it
stops the running server first, and your data, settings and paired phones stay.

To remove the program, run `~/.local/opt/voltage-server/uninstall.sh`. The data and backups stay.

## Firewall and router

If the PC has a firewall, open only the server's port (5443 unless you changed it):

```bash
sudo ufw allow 5443/tcp                                                              # Ubuntu, Debian, Mint
sudo firewall-cmd --permanent --add-port=5443/tcp && sudo firewall-cmd --reload     # Fedora, openSUSE
```

On the router, forward that one TCP port to the PC's local address, and enter your public address on
the Connection tab.

## What's where

| | |
|---|---|
| Data | `Voltage Server` in your documents folder |
| Backups | `Voltage Server Backups` in your documents folder |
| "Remember on this PC" | the desktop's keyring (GNOME Keyring, KWallet), through `secret-tool` |
| Lock file, pending restore | `~/.local/share/Voltage Server` |
| Start at sign-in | `~/.config/autostart/voltage-server.desktop` |

"Remember on this PC" needs `secret-tool`: the package is `libsecret-tools` on Debian and Ubuntu and
`libsecret` on Fedora and Arch. Without it the master password is asked at every start.

## Good to know

- Closing the window keeps the server running. Get the window back from the tray icon, or by opening
  Voltage Server from the app menu again; GNOME has no tray icons without an extension. **Quit
  Voltage Server…** is on the Connection tab.
- The server needs a desktop session: there is no version for a computer without a screen yet.
- Photos can be JPG, PNG, WebP, GIF or BMP. Convert HEIC and AVIF photos to JPG first.

## Build it

`./server-linux/build-linux.sh both` on Linux or Mac, or `.\release.ps1 -Target Linux` on Windows.
The program itself is `server-mac/VoltageServer.Mac`.
