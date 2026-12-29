# Voltage Server

The self-hosted server for **Voltage**, an energy drink rating app for you and your friends. It
runs on your own Windows PC, Mac or Linux PC and keeps everything (the drink list and photos, accounts,
ratings, friends) on that computer. There is no cloud service: the Voltage phone apps for Android
and iPhone work only with a paired Voltage Server.

- **`server/VoltageServer.Core/`**: everything the servers share: data, encryption, master
  password, backups, pairing and the HTTPS API.
- **`server/VoltageServer/`**: the Windows app (WPF, .NET 11).
- **`server-mac/`**: the Mac and Linux app (Avalonia, .NET 11). See `server-mac/README.md`.
- **`server-linux/`**: the Linux package and its install script. See `server-linux/README.md`.
- **`installer/`**: the Windows installer (Inno Setup), the setup guide and the drink photo guide.
- **`privacy/`**: the privacy policy for the apps and the server (publish it, for example with
  GitHub Pages; see `privacy/README.md`).
- **`server/seed/drinks.csv`**: the drink list a new server starts with (no photos, no accounts).

Android phones and iPhones pair with and use any of them in exactly the same way, and the data
folders and backups are interchangeable (move between Windows, Mac and Linux with a backup and the
master password; phones stay paired). The phone apps are a separate project.

## Download

Get the latest release from this repository's Releases page:

| | File |
|---|---|
| Windows 10/11 (64-bit) | `VoltageServer-Setup-<version>.exe` |
| Mac with Apple silicon | `VoltageServer-mac-arm64-<version>.zip` |
| Mac with Intel | `VoltageServer-mac-x64-<version>.zip` |
| Linux, Intel or AMD | `VoltageServer-linux-x64-<version>.tar.gz` |
| Linux, 64-bit ARM | `VoltageServer-linux-arm64-<version>.tar.gz` |

No .NET installation is needed. The Mac app isn't notarised, so macOS blocks it the first time: see
`server-mac/README.md`. On Linux, extract the package and run its `install.sh`: see
`server-linux/README.md`.

## Setting up

1. Install Voltage Server and choose a **master password**. It encrypts all data; without it (and
   with "Remember on this PC" off) the data and backups can't be opened.
2. Forward one port (default **5443**, TCP) on your router to the computer, and allow it through the
   firewall (on Windows, the installer and the Connection tab can add the rule; on Linux, the
   Connection tab shows the command).
3. Enter your public IP address or host name on the Connection tab.
4. In the phone app, tap **Pair with your server** and scan the QR code from **Phones → Pair a phone**.

The Windows installer installs `Guide.html` (Start menu → *Voltage Server guide*), which explains
all of this step by step, and `DrinkPhotos.html`, the guide to adding drink photos.

## What the server does

- **Drinks tab:** every drink with its photo and rating. **Add drink** takes a photo in any format
  (JPG, PNG, WebP, AVIF, HEIC…), converts it to a JPG on white, crops and resizes it, and picks the
  accent colour from it.
- **Users tab:** everyone who signed up. Rename, set a temporary password, clear security
  questions, add a user, or delete an account (with all its ratings and friendships).
- **Reports tab:** reviews that people reported from the app, with Dismiss, Remove the comment and
  Remove the review.
- **Phones tab:** paired phones. **Pair a phone** shows the address, a one-time code and a QR code;
  **Remove phone…** locks a phone out immediately.
- **Connection tab:** public address, port, firewall status, start at sign-in and start minimized,
  the server certificate's fingerprint, backups, **Check for updates** and a request log.

**Updates:** *Check for updates* asks this repository's latest GitHub release whether there's a newer
version. It only checks when you click, and sends nothing but the request itself (user agent
`VoltageServer/<version>`). The download is used only if its SHA-256 matches the checksum GitHub
lists for the file. On Windows, Setup then installs it silently: it stops the server, installs, and
starts it again (Windows asks for admin permission). On a Mac and on Linux, the file goes to
Downloads and the app shows the steps to replace the old version.

Usernames are 3–20 letters, numbers or _, unique ignoring case. Accounts can set security questions
for password recovery. People can block each other and report reviews from the app, and delete
their own account.

## Data and security

- **Data folder:** `Documents\Voltage Server` (Mac and Linux: `Voltage Server` in
  your documents folder). Every table that
  names a person is AES-256-GCM encrypted (`.vlt` files); the drink list and photos aren't personal.
- **Master password:** the data key is locked with it in `vault.key` (PBKDF2-SHA256, 600,000
  rounds), which travels with the data folder and every backup. *Remember on this PC* keeps the key
  under Windows DPAPI (Mac: the login keychain, Linux: the desktop's keyring) so the server starts without asking.
- **Backups:** encrypted `.vltbak` files in `Documents\Voltage Server Backups`, made whenever a
  different version starts and with **Back up now**; the 15 newest are kept. They restore on any
  Windows PC, Mac or Linux PC with the master password.
- **TLS** 1.2/1.3 with the server's own self-signed ECDSA P-256 certificate. Phones pin its public
  key, so no domain or certificate authority is needed.
- **Per-phone client certificates:** each phone creates its own key at pairing (it never leaves the
  phone). A connection without a registered certificate is refused during the TLS handshake.
- **Pairing codes** (e.g. `K7QF-2M9X-RT4H-WC8P`): the first half is part of the server's key hash,
  which the phone checks before sending anything; the second half is a random secret. Codes last 10
  minutes and work once.
- **Accounts:** bearer tokens; passwords and security answers are salted PBKDF2 hashes. Repeated
  wrong passwords lock the account and the phone for a while.

**Moving to another computer:** Connection → *Back up now*, copy the `.vltbak` file over, install
Voltage Server there, choose *Restore a backup from another computer…* and enter the master
password. Then forward the router port to the new computer. Phones stay paired.

## Building

Needs the .NET 11 SDK; the installer also needs Inno Setup 6.

```powershell
& .\release.ps1 -Version x.y.z -Notes "What changed"
```

builds all of them into `releases\` (see `releases\README.md`), or build them by hand:

```powershell
dotnet publish server\VoltageServer -c Release -r win-x64 --self-contained true -o server\publish
```

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\VoltageServer.iss
```

The Mac app can also be built on a Mac with `server-mac/build-mac.sh`, which signs it too, and the
Linux package on Linux with `server-linux/build-linux.sh`. What changed in each version
is in `CHANGELOG.md`.

## API

HTTPS with a client certificate; JSON. The same requests also work over a WebRTC data channel on the
same TCP port, with the same pairing code and device certificates; see
`server/VoltageServer.Core/Web/DirectServer.cs`. Protocol version 3 (reported by `/health`). Everything except
`/pair`, `/health`, `/auth/register`, `/auth/login`, `/auth/recovery/*` and `/drink_images/*` also
needs `Authorization: Bearer <token>`, and writes under `/users/{username}` work only with that
user's token.

```
POST   /pair                                {code, deviceName} -> {deviceId, name}   (only while a code is active)
DELETE /pair                                the paired phone removes itself
GET    /health                              -> {name, version (protocol), appVersion, features}
POST   /auth/register                       {username,password} -> {username,token,setupRequired,mustChangePassword}
POST   /auth/login                          {username,password} -> {username,token,setupRequired,mustChangePassword}
GET    /auth/me                             -> {username,setupRequired,mustChangePassword}
POST   /auth/setup                          {newPassword?, questions:[{question,answer}×4]} -> session
POST   /auth/recovery/questions             {username} -> {questions:[4]}
POST   /auth/recovery/reset                 {username, answers:[4], newPassword} -> session
POST   /auth/logout
POST   /auth/delete                         {password}   deletes the signed-in account
GET    /drinks                              image = "drink_images/<id>.jpg?v=<version>"
GET    /ratings
GET    /users/{username}/ratings
PUT    /users/{username}/ratings/{drinkId}  {score,comment}
DELETE /users/{username}/ratings/{drinkId}
GET    /users/{username}/friends
PUT    /users/{username}/friends/{friend}
DELETE /users/{username}/friends/{friend}
GET    /users/{username}/blocks
PUT    /users/{username}/blocks/{other}
DELETE /users/{username}/blocks/{other}
GET    /reports/reasons
POST   /reports                             {author, drinkId, reason}
GET    /users?query=...&excluding=...
GET    /drink_images/{file}
```

Errors come back as `{"error": "message"}` with a 4xx status.
