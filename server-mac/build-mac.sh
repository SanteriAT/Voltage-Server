#!/bin/bash
# Builds "Voltage Server.app" for macOS (Apple silicon and Intel) and zips it.
# Run on a Mac with the .NET 11 SDK:   ./server-mac/build-mac.sh [arm64|x64|both]
# Output: server-mac/dist/Voltage Server.app (arm64 by default), and dist/VoltageServer-mac-<arch>-<version>.zip
#
# The app is signed "ad hoc" (no Apple developer account needed). The first time, open it with
# right-click → Open (or System Settings → Privacy & Security → Open Anyway), because it isn't notarised.
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
PROJ="$HERE/VoltageServer.Mac/VoltageServer.Mac.csproj"
DIST="$HERE/dist"
ARCHS="${1:-arm64}"
[ "$ARCHS" = "both" ] && ARCHS="arm64 x64"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJ" | head -1)"
mkdir -p "$DIST"

for ARCH in $ARCHS; do
  echo "== Voltage Server $VERSION for osx-$ARCH"
  OUT="$DIST/publish-$ARCH"
  rm -rf "$OUT"
  dotnet publish "$PROJ" -c Release -r "osx-$ARCH" --self-contained true -p:UseAppHost=true -o "$OUT"

  APP="$DIST/$ARCH/Voltage Server.app"
  rm -rf "$DIST/$ARCH"
  mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
  # Program files go in MacOS; the starting drink list goes in Resources (the app looks there).
  cp -R "$OUT/." "$APP/Contents/MacOS/"
  mv "$APP/Contents/MacOS/seed" "$APP/Contents/Resources/seed"
  cp "$HERE/VoltageServer.Mac/Assets/VoltageServer.icns" "$APP/Contents/Resources/"
  sed "s/__VERSION__/$VERSION/g" "$HERE/Info.plist" > "$APP/Contents/Info.plist"
  chmod +x "$APP/Contents/MacOS/VoltageServer"

  # Ad-hoc signature: required for Apple silicon to run it at all.
  codesign --force --deep --sign - "$APP"
  codesign --verify --deep "$APP" && echo "signed (ad hoc)"

  ZIP="$DIST/VoltageServer-mac-$ARCH-$VERSION.zip"
  rm -f "$ZIP"
  (cd "$DIST/$ARCH" && ditto -c -k --keepParent "Voltage Server.app" "$ZIP")
  echo "-> $ZIP"
done

echo
echo "Done. Copy 'Voltage Server.app' to Applications and open it (right-click → Open the first time)."
