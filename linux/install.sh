#!/bin/sh
# 給當前使用者安裝 claudia-pet Linux 版（不需要 root）。
#
#   sh linux/install.sh [--connect] [--no-extension] [--no-start]
#
# 程式裝到 ~/.local/share/claudia-pet，指令 ~/.local/bin/claudia-pet，應用選單裡有「claudia-pet」。
# 設定、記錄檔和立繪在 ~/.claudia，重灌不會丟。
# --connect 同時接入 Claude Code 外掛和 Claude 桌面端（MCP）；不加的話之後在右鍵「設定…」→「接入 Claude」裡接入。
# GNOME 桌面上還會裝一個 GNOME Shell 擴充功能（讓她能待在 Claude 視窗裡），登出電腦、重新登入一次後生效；
# --no-extension 不裝它（她就只待在桌面上）。
# 不加開機自啟：接入後由 Claude 把她叫出來。
set -eu

SRC=$(cd "$(dirname "$0")/.." && pwd)
DST="${XDG_DATA_HOME:-$HOME/.local/share}/claudia-pet"
BIN="$HOME/.local/bin"
APPS="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
CONNECT=0
START=1
EXTENSION=1
for a in "$@"; do
  case "$a" in
    --connect) CONNECT=1 ;;
    --no-start) START=0 ;;
    --no-extension) EXTENSION=0 ;;
    *) echo "不認識的引數：$a" >&2; exit 2 ;;
  esac
done

# ---- 依賴 ----
# 介面用 Qt（PySide6 + Qt WebEngine，和 Windows 版一樣是 Chromium 核心；2026-11-27 從 WebKitGTK 換過來）。
# PySide6 用 pip 裝進單獨的執行環境（約 670 MB，只第一次裝時下載，重灌程式不再下載）；GLib、D-Bus、通知仍用系統的 python3-gi。
RUNTIME="${XDG_DATA_HOME:-$HOME/.local/share}/claudia-pet-runtime"
missing=""
LDCONFIG=$(command -v ldconfig || echo /sbin/ldconfig)   # 普通使用者的 PATH 裡常常沒有 /sbin
python3 -I -c 'import gi; from gi.repository import GLib, Gio' 2>/dev/null || missing="$missing python3-gi"
python3 -c 'import venv, ensurepip' 2>/dev/null || missing="$missing python3-venv"
for lib in libxcb-cursor.so.0:libxcb-cursor0 libxcb-icccm.so.4:libxcb-icccm4 libxcb-keysyms.so.1:libxcb-keysyms1 \
           libxkbcommon-x11.so.0:libxkbcommon-x11-0 libnss3.so:libnss3; do
  "$LDCONFIG" -p 2>/dev/null | grep -q "${lib%%:*}" || missing="$missing ${lib#*:}"
done
if [ -n "$missing" ]; then
  echo "缺少執行庫，請先裝：" >&2
  echo "  sudo apt install$missing libnotify-bin gir1.2-notify-0.7" >&2
  exit 1
fi
if ! "$RUNTIME/bin/python3" -I -c 'import PySide6.QtWebEngineWidgets, gi' 2>/dev/null; then
  echo "第一次安裝：下載介面庫 PySide6（約 670 MB 解壓後），裝到 $RUNTIME ……"
  rm -rf "$RUNTIME"
  python3 -m venv --system-site-packages "$RUNTIME"
  "$RUNTIME/bin/pip" install --disable-pip-version-check -q "PySide6>=6.6,<7" || { echo "PySide6 沒裝上（網路？）。" >&2; rm -rf "$RUNTIME"; exit 1; }
  "$RUNTIME/bin/python3" -I -c 'import PySide6.QtWebEngineWidgets, gi' || { echo "PySide6 裝好了卻用不了。" >&2; exit 1; }
fi

# ---- 複製 ----
mkdir -p "$(dirname "$DST")" "$BIN" "$APPS"
exec 9>"$DST.install.lock"
if ! flock -n 9; then
  echo "已有一個 claudia-pet 安裝任務在執行。" >&2
  exit 1
fi
OLD="$DST.old"
for dir in "$DST" "$OLD"; do
  if [ -L "$dir" ] || { [ -e "$dir" ] && [ ! -x "$dir/linux/claudia-pet" ]; }; then
    echo "安裝路徑不是 claudia-pet 安裝目錄：$dir" >&2
    exit 1
  fi
done
if [ -d "$OLD" ] && [ ! -d "$DST" ]; then mv "$OLD" "$DST"; fi
TMP=$(mktemp -d "$DST.new.XXXXXXXX")
promoted=0
cleanup() {
  if [ "$promoted" = 1 ] && [ -d "$OLD" ]; then mv "$DST" "$TMP"; fi
  if [ ! -e "$DST" ] && [ -d "$OLD" ]; then mv "$OLD" "$DST"; fi
  if [ -d "$TMP" ]; then rm -rf -- "$TMP"; fi
}
trap cleanup EXIT
trap 'exit 1' HUP INT TERM
# 物理參數列三端共用（web/physics.json）：缺項、範圍不對就不裝，免得裝出去拖曳不扔、Q 彈不壓
python3 -I - "$SRC/web/physics.json" <<'PY' || { echo "web/physics.json 缺項或範圍不對，沒有安裝" >&2; exit 1; }
import json, sys
t = json.load(open(sys.argv[1], encoding="utf-8"))
for k in ("throwPower", "gravity", "restitution", "groundFriction", "elasticity"):
    r = t[k]
    assert r["min"] <= r["default"] <= r["max"] and r["step"] > 0, k
PY
mkdir -p "$TMP/linux" "$TMP/icon"
cp -rp "$SRC/web" "$SRC/characters" "$SRC/plugin" "$TMP/"
cp -p "$SRC/VERSION" "$SRC/LICENSE" "$SRC/NOTICE.md" "$TMP/"
cp -p "$SRC/icon/AppIcon.png" "$TMP/icon/"
cp -rp "$SRC/linux/claudia" "$TMP/linux/"
cp -rp "$SRC/linux/gnome-extension" "$TMP/linux/"
cp "$SRC/linux/claudia-pet" "$SRC/linux/uninstall.sh" "$TMP/linux/"
find "$TMP" -name __pycache__ -type d -prune -exec rm -rf {} +
chmod +x "$TMP/linux/claudia-pet" "$TMP/linux/uninstall.sh"

# 只請桌寵退出。MCP 使用同一程式入口，但不持有桌寵的執行個體鎖。
if [ -x "$DST/linux/claudia-pet" ]; then "$DST/linux/claudia-pet" --quit >/dev/null 2>&1 || true; fi
python3 -I - "${CLAUDIA_DATA_DIR:-$HOME/.claudia}/run" <<'PY'
import fcntl
import sys
import time
from pathlib import Path

run = Path(sys.argv[1])

def busy(lock):
    try:
        with lock.open("rb") as file:
            fcntl.flock(file, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except FileNotFoundError:
        return False
    except BlockingIOError:
        return True
    return False

deadline = time.monotonic() + 12
while any(busy(lock) for lock in run.glob("*.lock")):
    if time.monotonic() >= deadline:
        sys.exit("桌寵還在執行，安裝目錄未替換。")
    time.sleep(.15)
PY
if [ -d "$OLD" ]; then rm -rf -- "$OLD"; fi
if [ -d "$DST" ]; then mv "$DST" "$OLD"; fi
mv "$TMP" "$DST"
promoted=1
ln -sf "$DST/linux/claudia-pet" "$BIN/claudia-pet"

cat > "$APPS/claudia-pet.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=claudia-pet
Comment=Claude 娘桌寵（非官方同人專案）
Exec=$BIN/claudia-pet
Icon=$DST/icon/AppIcon.png
Terminal=false
Categories=Utility;
StartupWMClass=claudia-pet
EOF
if [ ! -x "$DST/linux/claudia-pet" ] || [ ! -f "$DST/web/index.html" ]; then
  echo "安裝檔案不完整。" >&2
  exit 1
fi
promoted=0
if [ -d "$OLD" ]; then rm -rf -- "$OLD"; fi
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$APPS" 2>/dev/null || true
echo "已安裝到 $DST"

case ":$PATH:" in
  *":$BIN:"*) ;;
  *) echo "提示：$BIN 不在 PATH 裡，指令列裡用完整路徑 $BIN/claudia-pet" ;;
esac

if [ "$CONNECT" = 1 ]; then
  "$BIN/claudia-pet" --connect plugin
  "$BIN/claudia-pet" --connect mcp
fi
case "${XDG_CURRENT_DESKTOP:-}" in
  *GNOME*|*gnome*)
    if [ "$EXTENSION" = 1 ]; then
      "$BIN/claudia-pet" --connect gnome
      echo "提示：跟著 Claude 視窗要用的 GNOME 擴充功能已經裝好，登出電腦、重新登入一次後生效（不是 Claude 賬號）。"
    fi ;;
esac
if [ "$START" = 1 ]; then
  setsid "$BIN/claudia-pet" 9>&- >/dev/null 2>&1 < /dev/null &
  echo "claudia-pet 已經開啟。"
fi
