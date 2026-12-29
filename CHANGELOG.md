# Changelog

Changes to Voltage Server for Windows, Mac and Linux. Every change gets a new version number, and each
release is kept in `releases\` (see `releases\README.md` for going back to an earlier one).
Make a release with `.\release.ps1 -Version x.y.z -Notes "…"`.

Until 1.14.5 the phone apps and the servers were one project, so the entries below also list app
changes. The Android and iPhone apps now live in their own project with their own changelog; any
app works with any server that speaks the same protocol (currently version 3).

Version numbers: **x.y.z**. Bump **z** for fixes, **y** for new features, **x** for big changes
that need everyone to update (for example a new server protocol).

## 1.20.0 — 2026-12-29 (Voltage Server for Windows, Mac and Linux)
- New: Voltage Server for Linux (x64 and arm64), with the same window as on a Mac. It installs for the current user with install.sh and keeps the remembered key in the desktop's keyring. Backups move between Windows, Mac and Linux.
- More kinds of phones can connect, all on the same TCP port and with the same pairing: one QR code, or the address and code. The router and firewall need nothing new.
- The pairing QR code, the copied text and the pairing reply hold only the public address, not the home network's address. Only if no public address is set does the code use the local one.
- Fixed: Pair a phone jumped to the Reports tab behind the pairing window.
- Mac: the app is signed (ad hoc) in the release, so it no longer has to be signed in Terminal.

## 1.17.0 — not released (Voltage Server for Windows)
- Voltage Server is one EXE that needs nothing next to it.
- Installer: updates an installed 1.15.0 in place and removes the program files the old version needed next to the EXE; data, settings and paired phones stay.
- The server listens only on the phone port, and only paired phones can connect.

## 1.15.0 — 2026-12-04 (Voltage Server for Windows and Mac)
- Check for updates (Connection tab): finds a newer version on the project's GitHub releases, checks the download's SHA-256 and, on Windows, installs it silently and restarts the server. On a Mac it saves the zip to Downloads with the steps to replace the app. It only checks when you click.

## 1.14.5 — 2026-12-03 (Voltage Server for Windows + Voltage Server for Mac + iOS app)
- Release builds no longer contain the build computer's folder path (user name) in the server's program files

## 1.14.4 — 2026-12-03 (Voltage Server for Windows)
- Installer: if Voltage Server is running, Setup asks once and stops it for the update (no need to exit it first), and a silent update starts it again. Versions from 1.14.4 quit cleanly when Setup asks; older ones are closed by Setup.
- Installer: updating no longer resets Start minimized in settings.json.

## 1.14.3 — 2026-12-03 (Android app)
- First signed release build: server-only (no test data or drink photos), reviewer demo, account deletion, reporting and blocking, privacy policy, package name fi.alaturkia.voltage

## 1.14.3 — 2026-12-03 (Voltage Server for Windows)
- Windows server identity is now fi.alaturkia.voltageserver (taskbar/Start menu app ID and the single-copy check), matching the Mac server. Starting it while an older version runs brings the older one to the front; the installer also closes either. The installer's own ID is unchanged, so it still updates the existing installation.

## 1.14.2 — 2026-12-03 (Voltage Server for Mac)
- Mac server bundle ID is now fi.alaturkia.voltageserver. A log-in item made by an earlier version is moved to the new name automatically.

## 1.14.1 — 2026-12-03 (iOS app)
- iOS bundle ID is now fi.alaturkia.voltage (same as the Android package name).

## 1.14.0 — 2026-12-03 (iOS app)
- Reviewers' demo on iPhone too: pairing address demo, code DEMO-2026, sign in as reviewer / voltage-demo (made-up data in memory only, same as Android).
- Android (built separately): reviewers' demo, package name fi.alaturkia.voltage. Developer test data uses made-up names.

## 1.13.0 — 2026-12-03 (Voltage Server for Windows + Voltage Server for Mac + iOS app)
- Account deletion: in the apps (Profile > Delete account, confirmed with the password) and on the servers (Users > Delete user). Removes the account, ratings, comments, friends, security questions, sessions, blocks and reports.
- Reporting and blocking: report a review from its menu (sent to the server owner, who sees it on the new Reports tab and can delete the comment or rating, or keep it). Blocking hides two people's reviews from each other, ends their friendship and stops them finding or adding each other.
- Privacy policy: privacy/index.html (to publish; also the account-deletion page) and a short version in the apps (Profile > Privacy). iOS privacy manifest added.
- New server endpoints are additive (protocol 3 unchanged): older phone apps keep working; new apps tell people to update an older server for these features.

## 1.12.0 — 2026-12-03 (Voltage Server for Windows + Voltage Server for Mac + iOS app)
- Release builds are server-only: no test data and no drink photos. A new server starts with the drink list without photos; add your own (new Drink photo guide, linked from Add drink / Edit and the Start menu).
- Phone apps: when not paired, the sign-in screen explains that Voltage needs a self-hosted Voltage Server (Windows or Mac), with Pair and setup guide buttons.
- Android: release.ps1 now builds a signed .aab (Google Play) and .apk; the key location comes from keystore.properties and the passwords are asked for at build time, never saved. Package name is set in gradle.properties (voltage.applicationId).
- Windows installer: drink photo guide in the Start menu. Protocol unchanged; works with all 1.10.x and 1.11.x phones and servers.

## 1.11.0 — 2026-12-03 (Android app + iOS app + Voltage Server for Windows and Mac)
- Servers (Windows and Mac): new Starting options on the Connection tab - 'Start Voltage Server when I sign in' and 'Start minimized to the tray' (menu bar on Mac). The Windows installer can also turn on starting at sign-in, and removes it on uninstall. Phone apps unchanged; works with all 1.10.x phones and servers.

## 1.10.0 — 2026-12-03 (Android app + iOS app + Voltage Server for Windows and Mac)
- New: Voltage for iPhone (ios/, SwiftUI, iOS 17+). Same features as the Android app; pairs by QR code, typed code or pasted link; its key is made in the Secure Enclave. Written on Windows and not yet built: open it in Xcode on a Mac (see ios/README.md).
- New: Voltage Server for Mac (server-mac/, Avalonia): Drinks with photo clean-up (HEIC via sips), Users, Phones with QR pairing, Connection with backups, master password and Remember on this Mac (keychain), menu bar icon.
- Both servers now share server/VoltageServer.Core (data, encryption, master password, backups, pairing, HTTPS API), so their data and backups are interchangeable and every phone app works with either. Tested: a phone paired on the Mac server signs in to the Windows server on the same data.
- Android: the server guide and pairing text mention Mac servers too. No protocol change: Android 1.7.0 and Voltage Server 1.9.0 keep working with everything here.

## 1.9.0 — 2026-12-03 (Voltage Server)
- Master password: the data key is locked with a master password (PBKDF2-SHA256, 600,000 rounds) in vault.key, which travels with the data folder and every backup, instead of only the Windows account.
- At start the server asks for it, unless "Remember on this PC" is on. First start of 1.9.0 asks you to set one (existing data is kept).
- Move to another PC: Back up now, copy the backup, install there and choose "Restore a backup from another PC..." with the master password. Phones stay paired (the server's TLS key moves too).
- Connection tab: Change master password..., and a Remember on this PC switch.
- Existing backups are upgraded so they open on another PC with the master password.
- Note: versions before 1.9.0 can't open the data. No app change needed: works with the Android app 1.7.0.

## 1.8.0 — 2026-12-03 (Voltage Server)
- Usernames are never stored in plain text: accounts, ratings, friends, security questions, sign-ins and paired phones are saved AES-256-GCM encrypted (.vlt files). The key is protected by Windows DPAPI for this Windows account. Passwords and security answers stay salted PBKDF2 hashes, now also encrypted.
- On first start, the plain-text .csv tables and old backup zips are encrypted and the originals overwritten and deleted.
- Backups are encrypted (.vltbak). New on the Connection tab: Back up now, and Restore a backup... (restarts the server; the current data is backed up first).
- Users tab: Add user... creates an account with a temporary password; the person picks their own password and security questions at first sign-in.
- The installer no longer ships test accounts or ratings, only the drink list and photos.
- Note: versions before 1.8.0 can't read the encrypted data, so rolling the server back below 1.8.0 isn't supported. No app change needed: works with the Android app 1.7.0.

## 1.7.0 — 2026-12-02 (Android app)
- Rankings: drinks that every one of your friends has rated get an "All friends rated" badge.
- Rankings: the "Most rated" sort is now "Reviews". Tap it to sort by most reviews (Reviews ↓); tap it again for fewest first (Reviews ↑).
- No server change: works with Voltage Server 1.1.0.

## 1.6.0 — 2026-12-02 (Android app)
- The Playful leaderboard titles switch (Profile > Preferences) now covers all leaderboard wording.
- On: Caffeine Royalty / Taurine Titan / Jittery Rookie, "cans", "Taste: sunniest to grumpiest" with sun and storm icons, Easy to please / Picky.
- Off: Top reviewer / Runner-up / Third place, "rated", "Average rating: highest to lowest" without icons, Most positive / Most negative.
- No server change: works with Voltage Server 1.1.0.

## 1.5.0 — 2026-12-02 (Android app)
- Profile > Preferences: new "Playful leaderboard titles" switch. On (default): Easy to please and Picky. Off: Most positive and Most negative.
- The taste leaderboard shows one title per side: the highest average gets the positive one, the lowest average the negative one. Only the wording changes with the switch.
- Removed the By average / By count switch from the Taste card (added in 1.4.0).
- No server change: works with Voltage Server 1.1.0.

## 1.4.0 — 2026-12-02 (Android app)
- Taste leaderboard: a By average / By count switch. By average shows Easy to please and Picky; By count shows Most positive and Most negative. Only one title per side is shown.
- The choice is remembered per account on the phone (default: By average).
- No server change: works with Voltage Server 1.1.0.

## 1.3.0 — 2026-12-02 (Android app)
- Friends tab: new "This week" leaderboard of who has rated the most drinks since Monday (phone's time zone), with the badge Most active this week for the leader (shared on a tie).
- The badge also shows next to that person in the taste list and the friends list.
- A rating counts when it was saved this week, so updating an old rating counts too.
- No server change: works with Voltage Server 1.1.0.

## 1.2.0 — 2026-12-02 (Android app)
- Friends tab: new Leaderboards for you and your friends.
- Most drinks rated: a gold/silver/bronze podium of the top three reviewers, titled Caffeine Royalty, Taurine Titan and Jittery Rookie.
- Taste: everyone from the sunniest to the grumpiest average, with counts of positive (4.0+) and negative (2.0 or less) ratings, and the titles Easy to please, Most positive, Picky and Most negative (needs 5+ ratings; titles need at least two such people).
- No server change: works with Voltage Server 1.1.0 and with the offline test data.

## 1.1.0 — 2026-12-02 (Android app + Voltage Server)
- QR code pairing: Voltage Server shows a QR code in Phones > Pair a phone; the app has a Scan QR code button (Google Play services scanner, no camera permission).
- The QR code (and the new pairing link from Copy address and code, which can be pasted into the app) holds the public address, the PC's home-network address and the one-time code.
- Phones paired this way remember both addresses and switch automatically when one can't be reached (e.g. home Wi-Fi vs. away); a request that may already have reached the server is never repeated elsewhere.
- Server: the pairing window now shows the PC's real home-network address instead of a VPN adapter's.
- Guides updated for QR pairing.

## 1.0.0 — 2026-12-02 (Android app + Voltage Server)
- First numbered release; everything built up to now.
- Android app: rankings, 0.0-5.0 ratings with stars, friends and friend rankings, five themes, 293 drinks with photos, setup guide on the Profile tab.
- Accounts: usernames keep their capitals and are matched ignoring case; first sign-in security questions; Forgot password.
- Voltage Server (Windows): drinks with photo cleanup, users (rename, temporary passwords), paired phones, connection and firewall settings; runs in the system tray; backs up its data when a different version starts.
- Security: HTTPS only, one-time pairing codes, a per-phone key in the phone's secure hardware, the server's key pinned on the phone, wrong-password limits.
- Installer with firewall setup and a guide.

