#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
RID="${1:-}"
if [[ -z "$RID" ]]; then
  case "$(uname -m)" in
    aarch64|arm64) RID="linux-arm64" ;;
    *) RID="linux-x64" ;;
  esac
fi

PROJECT_PATH="$REPO_ROOT/src/AiManager/AiManager.csproj"
HOST_PROJECT_PATH="$REPO_ROOT/src/AiManager.Host/AiManager.Host.csproj"
PUBLISH_DIR="$REPO_ROOT/publish/$RID"
HOST_PUBLISH_DIR="$REPO_ROOT/publish/$RID-host"
BIN_DIR="${XDG_BIN_HOME:-$HOME/.local/bin}"
DATA_DIR="${XDG_DATA_HOME:-$HOME/.local/share}"
APPS_DIR="$DATA_DIR/applications"
AUTOSTART_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/autostart"

dotnet publish "$PROJECT_PATH" -c Release -r "$RID" --self-contained true -p:PublishSingleFile=true -o "$PUBLISH_DIR"
dotnet publish "$HOST_PROJECT_PATH" -c Release -r "$RID" --self-contained true -p:PublishSingleFile=true -o "$HOST_PUBLISH_DIR"

mkdir -p "$BIN_DIR" "$APPS_DIR"
TMP_BIN="$(mktemp "$BIN_DIR/.ai-manager.XXXXXX")"
cp "$PUBLISH_DIR/ai-manager" "$TMP_BIN"
chmod 755 "$TMP_BIN"
mv -f "$TMP_BIN" "$BIN_DIR/ai-manager"

TMP_HOST_BIN="$(mktemp "$BIN_DIR/.ai-manager-host.XXXXXX")"
cp "$HOST_PUBLISH_DIR/ai-manager-host" "$TMP_HOST_BIN"
chmod 755 "$TMP_HOST_BIN"
mv -f "$TMP_HOST_BIN" "$BIN_DIR/ai-manager-host"

DESKTOP_SRC="$REPO_ROOT/packaging/ai-manager.desktop"
DESKTOP_DST="$APPS_DIR/ai-manager.desktop"
if [[ -f "$DESKTOP_SRC" ]]; then
  sed "s|^Exec=.*$|Exec=$BIN_DIR/ai-manager|" "$DESKTOP_SRC" > "$DESKTOP_DST"
fi

mkdir -p "$AUTOSTART_DIR"
sed "s|^Exec=.*$|Exec=$BIN_DIR/ai-manager-host|" "$REPO_ROOT/packaging/ai-manager-host.desktop" > "$AUTOSTART_DIR/ai-manager-host.desktop"

if [[ -f "$REPO_ROOT/packaging/ai-manager.png" ]]; then
  ICON_PNG_DIR="$DATA_DIR/icons/hicolor/256x256/apps"
  mkdir -p "$ICON_PNG_DIR"
  cp "$REPO_ROOT/packaging/ai-manager.png" "$ICON_PNG_DIR/ai-manager.png"
fi

if [[ -f "$REPO_ROOT/packaging/ai-manager.svg" ]]; then
  ICON_SVG_DIR="$DATA_DIR/icons/hicolor/scalable/apps"
  mkdir -p "$ICON_SVG_DIR"
  cp "$REPO_ROOT/packaging/ai-manager.svg" "$ICON_SVG_DIR/ai-manager.svg"
fi

if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database "$APPS_DIR" >/dev/null 2>&1 || true
fi

if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -f -t "$DATA_DIR/icons/hicolor" >/dev/null 2>&1 || true
fi

echo "Installed ai-manager to $BIN_DIR/ai-manager"
