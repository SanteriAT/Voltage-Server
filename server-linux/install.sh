#!/bin/sh
# Installs or updates Voltage Server for the current user. No administrator rights are needed:
#   ./install.sh
# The program goes to ~/.local/opt/voltage-server and gets an entry in the app menu. The data folder,
# settings and paired phones aren't touched.
set -eu

ARCH="__ARCH__"
HERE="$(cd "$(dirname "$0")" && pwd)"
APP="$HOME/.local/opt/voltage-server"
SHARE="${XDG_DATA_HOME:-$HOME/.local/share}"

fail() { echo "$1" >&2; exit 1; }

[ "$(id -u)" -ne 0 ] || fail "Run this as your own user, without sudo."
case "$(uname -m)" in
  x86_64|amd64) MACHINE=x64 ;;
  aarch64|arm64) MACHINE=arm64 ;;
  *) fail "Voltage Server needs a 64-bit Intel/AMD or ARM computer; this one is $(uname -m)." ;;
esac
[ "$MACHINE" = "$ARCH" ] || fail "This package is for $ARCH, but this computer is $MACHINE. Download VoltageServer-linux-$MACHINE instead."
[ -f "$HERE/app/VoltageServer" ] || fail "The program files are missing. Extract the whole package and run install.sh from there."

# Desktop systems have these already; a minimal one may not.
LDCONFIG="$(command -v ldconfig || echo /sbin/ldconfig)"
if [ -x "$LDCONFIG" ]; then
  LIBS="$("$LDCONFIG" -p 2>/dev/null || true)"
  MISSING=""
  for LIB in libicuuc libssl libfontconfig libX11 libXrandr libXi libXcursor libICE libSM; do
    case "$LIBS" in *"$LIB.so"*) ;; *) MISSING="$MISSING $LIB" ;; esac
  done
  if [ -n "$LIBS" ] && [ -n "$MISSING" ]; then
    echo "Note: these system libraries seem to be missing, and Voltage Server may not start without them:"
    echo "  $MISSING"
    echo "  Debian/Ubuntu: sudo apt install libicu-dev libssl3 libfontconfig1 libx11-6 libxrandr2 libxi6 libxcursor1 libice6 libsm6"
    echo "  Fedora:        sudo dnf install libicu openssl-libs fontconfig libX11 libXrandr libXi libXcursor libICE libSM"
    echo
  fi
fi

# Stop the installed copy if it's running, so its files can be replaced.
running() {
  for P in /proc/[0-9]*; do
    case "$(readlink "$P/exe" 2>/dev/null || true)" in "$APP/VoltageServer"*) echo "${P#/proc/}" ;; esac
  done
}
PIDS="$(running)"
if [ -n "$PIDS" ]; then
  echo "Stopping Voltage Server..."
  kill $PIDS 2>/dev/null || true
  N=0
  while [ -n "$(running)" ]; do
    N=$((N + 1))
    [ "$N" -le 20 ] || fail "Voltage Server is still running. Quit it and run this again."
    sleep 1
  done
fi

# Copy first, then swap, so a failed copy leaves the old version in place.
mkdir -p "$(dirname "$APP")"
rm -rf "$APP.new" "$APP.old"
cp -R "$HERE/app" "$APP.new"
cp "$HERE/uninstall.sh" "$HERE/README.md" "$HERE/LICENSE" "$HERE"/THIRD-PARTY-NOTICES*.txt "$APP.new/"
chmod 755 "$APP.new/VoltageServer" "$APP.new/uninstall.sh"
if [ -e "$APP" ]; then mv "$APP" "$APP.old"; fi
mv "$APP.new" "$APP"
rm -rf "$APP.old"

mkdir -p "$SHARE/applications" "$SHARE/icons/hicolor/256x256/apps"
cp "$HERE/voltage-server.png" "$SHARE/icons/hicolor/256x256/apps/voltage-server.png"
cat > "$SHARE/applications/voltage-server.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Voltage Server
Comment=Your own server for the Voltage energy drink app
Exec="$APP/VoltageServer"
Icon=voltage-server
Terminal=false
Categories=Network;
StartupWMClass=VoltageServer
EOF
update-desktop-database "$SHARE/applications" >/dev/null 2>&1 || true
gtk-update-icon-cache -q "$SHARE/icons/hicolor" >/dev/null 2>&1 || true

echo "Voltage Server __VERSION__ is installed. Open it from the app menu, or run:"
echo "  \"$APP/VoltageServer\""
command -v secret-tool >/dev/null 2>&1 ||
  echo "To let it start without asking the master password, install secret-tool (package libsecret-tools or libsecret)."
