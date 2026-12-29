# Releases

Every version of Voltage Server is kept; nothing is ever overwritten. What changed in each version
is in `..\CHANGELOG.md`, and `SHA256SUMS.txt` has a checksum for every file. The installers and
zips aren't committed to git (they're big): attach them to a GitHub release.

```
releases\
  windows\VoltageServer-Setup-<version>.exe
  mac\VoltageServer-mac-arm64-<version>.zip     (Apple silicon)
  mac\VoltageServer-mac-x64-<version>.zip       (Intel)
  linux\VoltageServer-linux-x64-<version>.tar.gz    (Intel, AMD)
  linux\VoltageServer-linux-arm64-<version>.tar.gz  (64-bit ARM)
```

Make one with `& .\release.ps1 -Version x.y.z -Target All|Windows|Mac|Linux -Notes "..."`. The version
you're running is shown in Voltage Server next to its name in the window.

## Publishing a release on GitHub

*Check for updates* (from 1.15.0) finds new versions through GitHub, so publish each one like this:

1. On GitHub: Releases → **Draft a new release**. Tag: `v<version>` (e.g. `v1.15.0`), on `main`.
2. Attach the files with the names `release.ps1` gave them; the servers look for exactly these:
   `VoltageServer-Setup-<version>.exe`, `VoltageServer-mac-arm64-<version>.zip`,
   `VoltageServer-mac-x64-<version>.zip`, `VoltageServer-linux-x64-<version>.tar.gz` and
   `VoltageServer-linux-arm64-<version>.tar.gz`. Take the Mac zips from `build-mac.sh`, run on a Mac:
   Windows can't sign them. Attach `SHA256SUMS.txt` too.
3. Paste that version's `CHANGELOG.md` entry as the description (the update dialog shows it).
4. **Publish release**. Leave "pre-release" unticked; pre-releases and drafts aren't offered as updates.

Older builds (before 1.14.5) contained the build computer's folder path and are kept outside this
project.

## Going back to an earlier version

### Windows
1. Exit Voltage Server (right-click the tray icon → Exit), or let Setup stop it.
2. Run the older `windows\VoltageServer-Setup-<version>.exe`. It installs over the newer one; your
   data in `Documents\Voltage Server` is kept, and phones stay paired.
3. Every time a different version starts, it first saves a copy of the data to
   `Documents\Voltage Server Backups\data-<old>-before-<new>-<date>.vltbak` (encrypted; the 15
   newest are kept). Restore one from Voltage Server: Connection → Restore a backup….

### Mac
1. Quit Voltage Server (menu bar bolt → Quit Voltage Server).
2. Unzip the older `mac\VoltageServer-mac-<arch>-<version>.zip` and replace the app in
   Applications. Zips up to 1.15.0 were built on Windows and aren't signed, so sign those once in
   Terminal before opening:

   ```bash
   xattr -cr "Voltage Server.app" && codesign --force --deep --sign - "Voltage Server.app"
   ```
3. The data in `~/Documents/Voltage Server` is kept, and the same automatic backups are made in
   `~/Documents/Voltage Server Backups`.

### Linux
Extract the older `linux\VoltageServer-linux-<arch>-<version>.tar.gz` and run its `install.sh`. The data is
kept, and the same automatic backups are made. The first Linux version is 1.20.0.

### Moving between Windows, Mac and Linux
Back up now on the old server, copy the `.vltbak` to the other computer, install Voltage Server
there and choose "Restore a backup from another computer…" with the master password. Phones stay
paired; forward the router port to the new computer.

Phone apps and servers work across versions as long as they speak the same protocol (currently
version 3). A release that changes it will say so in the changelog.
