#!/bin/bash
# Builds the Linux package of Voltage Server. Needs the .NET 11 SDK; works on Linux and Mac:
#   ./server-linux/build-linux.sh [x64|arm64|both]
# Output: server-linux/dist/VoltageServer-linux-<arch>-<version>.tar.gz
# (release.ps1 -Target Linux makes the same package on Windows.)
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(dirname "$HERE")"
PROJ="$ROOT/server-mac/VoltageServer.Mac/VoltageServer.Mac.csproj"
DIST="$HERE/dist"
ARCHS="${1:-x64}"
[ "$ARCHS" = "both" ] && ARCHS="x64 arm64"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJ" | head -1)"

for ARCH in $ARCHS; do
  NAME="VoltageServer-linux-$ARCH-$VERSION"
  echo "== $NAME"
  rm -rf "${DIST:?}/$NAME"
  mkdir -p "$DIST/$NAME"
  dotnet publish "$PROJ" -c Release -r "linux-$ARCH" --self-contained true -p:DebugType=None -o "$DIST/$NAME/app"
  for F in install.sh uninstall.sh; do
    sed -e "s/__ARCH__/$ARCH/g" -e "s/__VERSION__/$VERSION/g" "$HERE/$F" > "$DIST/$NAME/$F"
  done
  cp "$HERE/README.md" "$HERE/voltage-server.png" "$ROOT/LICENSE" "$ROOT/THIRD-PARTY-NOTICES.txt" "$DIST/$NAME/"
  cp "$ROOT/server-mac/THIRD-PARTY-NOTICES.txt" "$DIST/$NAME/THIRD-PARTY-NOTICES-window.txt"
  chmod 755 "$DIST/$NAME/install.sh" "$DIST/$NAME/uninstall.sh" "$DIST/$NAME/app/VoltageServer"
  tar -C "$DIST" -czf "$DIST/$NAME.tar.gz" "$NAME"
  rm -rf "${DIST:?}/$NAME"
  echo "-> $DIST/$NAME.tar.gz"
done
