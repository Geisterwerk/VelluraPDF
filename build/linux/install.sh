#!/bin/sh
# Installiert VelluraPDF für den aktuellen Benutzer (ohne root) nach ~/.local.
# Aufruf aus dem entpackten Ordner: ./install.sh   – Deinstallation: ./install.sh --uninstall
set -e
APP="$HOME/.local/share/vellurapdf"
BIN="$HOME/.local/bin"
DESK="$HOME/.local/share/applications"
ICON="$HOME/.local/share/icons/hicolor/256x256/apps"
if [ "$1" = "--uninstall" ]; then
  rm -rf "$APP" "$BIN/VelluraPDF" "$DESK/vellurapdf.desktop" "$ICON/vellurapdf.png"
  echo "VelluraPDF entfernt."
  exit 0
fi
HERE="$(cd "$(dirname "$0")" && pwd)"
mkdir -p "$APP" "$BIN" "$DESK" "$ICON"
cp -R "$HERE/app/." "$APP/"
chmod +x "$APP/VelluraPDF"
ln -sf "$APP/VelluraPDF" "$BIN/VelluraPDF"
# Exec nach der Desktop-Entry-Spezifikation: Pfad in Anführungszeichen, darin " ` $ \ mit \ maskieren, danach
# jeden \ verdoppeln (Zeichenketten-Escape) und % als %% schreiben – so funktionieren auch Leerzeichen, # oder &.
EXEC_PATH=$(printf '%s' "$APP/VelluraPDF" | sed -e 's/[\\"`$]/\\&/g' -e 's/\\/\\\\/g' -e 's/%/%%/g')
while IFS= read -r line || [ -n "$line" ]; do
  case "$line" in
    Exec=*) printf 'Exec="%s" %%f\n' "$EXEC_PATH" ;;
    *) printf '%s\n' "$line" ;;
  esac
done < "$HERE/vellurapdf.desktop" > "$DESK/vellurapdf.desktop"
cp "$HERE/vellurapdf.png" "$ICON/vellurapdf.png"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$DESK" || true
echo "VelluraPDF installiert. Start über das Anwendungsmenü oder mit: $BIN/VelluraPDF"
