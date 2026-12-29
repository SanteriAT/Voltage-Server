#!/bin/sh
# Removes the Voltage Server program, its app menu entry and starting at sign-in.
# The data folder and the backups stay.
set -eu

APP="$HOME/.local/opt/voltage-server"
SHARE="${XDG_DATA_HOME:-$HOME/.local/share}"

for P in /proc/[0-9]*; do
  case "$(readlink "$P/exe" 2>/dev/null || true)" in
    "$APP/VoltageServer"*) echo "Quit Voltage Server first, then run this again." >&2; exit 1 ;;
  esac
done

rm -f "$SHARE/applications/voltage-server.desktop" \
      "$SHARE/icons/hicolor/256x256/apps/voltage-server.png" \
      "${XDG_CONFIG_HOME:-$HOME/.config}/autostart/voltage-server.desktop"
rm -rf "$APP"
update-desktop-database "$SHARE/applications" >/dev/null 2>&1 || true

echo "Voltage Server was removed. Your data is still in the \"Voltage Server\" folder in your documents folder."
