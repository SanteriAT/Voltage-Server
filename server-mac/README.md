# Voltage Server for Mac

The same server as the Windows one, with a Mac window. Everything that matters for compatibility
lives in `server/VoltageServer.Core`, which both servers use unchanged:

- the HTTPS API with per-phone certificates and pairing codes (protocol version 3),
- the encrypted data folder (AES-256-GCM `.vlt` files) and the master password (`vault.key`),
- backups (`.vltbak`).

So Android phones and iPhones pair and talk to either server the same way, and a backup made on
Windows restores on a Mac (and the other way round) with the master password. Paired phones keep
working after a move, because the server's TLS key moves with the data.

## What's where on the Mac

| | |
|---|---|
| Data | `~/Documents/Voltage Server` |
| Backups | `~/Documents/Voltage Server Backups` |
| "Remember on this Mac" | the login keychain, item "Voltage Server" (the data key, never the master password) |
| Lock file, pending restore | `~/Library/Application Support/Voltage Server` |

Closing the window keeps the server running; it lives in the menu bar (bolt icon) with Open,
Pair a phone and Quit. ⌘Q also quits.

Connection → Starting has "Start Voltage Server when I log in" (a LaunchAgent,
`~/Library/LaunchAgents/fi.alaturkia.voltageserver.plist`) and "Start hidden in the menu bar". With
"Remember on this Mac" off, the master password is still asked when it starts.

## Build the app (on a Mac)

Needs the .NET 11 SDK (`brew install --cask dotnet-sdk` or from dot.net).

```bash
./server-mac/build-mac.sh          # Apple silicon
./server-mac/build-mac.sh x64      # Intel
./server-mac/build-mac.sh both
```

It writes `server-mac/dist/<arch>/Voltage Server.app` (signed ad hoc) and a zip of it. Copy the
app to Applications. It isn't notarised, so the first time open it with right-click → Open (or
System Settings → Privacy & Security → Open Anyway).

`release.ps1 -Target Mac` on Windows builds the same app for both architectures into
`releases\mac\`, but can't sign it. After unzipping on the Mac, sign it once:

```bash
xattr -cr "Voltage Server.app" && codesign --force --deep --sign - "Voltage Server.app"
```

## Firewall and router

If the macOS firewall is on, macOS asks the first time whether Voltage Server may accept incoming
connections: choose **Allow** (System Settings → Network → Firewall → Options shows it). On the
router, forward the one TCP port (5443 by default) to the Mac's local address, exactly as for the
Windows server.

## Photos

Add drink accepts JPG, PNG, WebP, GIF and BMP directly; HEIC (iPhone photos), AVIF and TIFF are
converted with macOS's own `sips` first. Photos are cleaned up the same way as on Windows (white
background, cropped, at most 600 px JPG).

## Testing on Windows

The Mac server also runs on Windows, which is how it was tested:

```powershell
dotnet run --project server-mac\VoltageServer.Mac
```

Point it at a test folder with `VOLTAGE_DATA_DIR`, `VOLTAGE_LOCAL_DIR`, `VOLTAGE_BACKUP_DIR` and
`VOLTAGE_INSTANCE` (and a different port in the test folder's `settings.json`) so it never touches
real data.
