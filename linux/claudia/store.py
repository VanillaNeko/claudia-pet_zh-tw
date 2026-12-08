"""目錄、設定、記錄檔、內建素材同步、角色清單（對應 Windows 版 app/src/Store.cs）。

資料目錄和 Windows 版一樣是 ~/.claudia：Claude Code 外掛往 ~/.claudia/state 寫狀態，兩邊的外掛程式碼共用。
"""
import hashlib
import json
import os
import shutil
import sys
import time
import urllib.parse
import uuid
from pathlib import Path

APP_NAME = "claudia-pet"
# 網頁從兩個「主機」讀檔案：claudia://app/（安裝目錄/web）和 claudia://data/characters/…（安裝目錄或資料目錄的立繪），見 web.py
SCHEME = "claudia"
APP_HOST, DATA_HOST = "app", "data"
ANIM_DIR = "anim"


def _env(name):
    v = os.environ.get(name, "").strip()
    return v or None


# 安裝目錄：linux/claudia/store.py 往上兩級（開發時就是倉庫根目錄，裝好後是 ~/.local/share/claudia-pet）
INSTALL = Path(__file__).resolve().parent.parent.parent
DATA = Path(_env("CLAUDIA_DATA_DIR") or Path.home() / ".claudia")
STATE = Path(_env("CLAUDIA_STATE_DIR") or DATA / "state")
CHARACTERS = DATA / "characters"
RUN = DATA / "run"   # 單執行個體鎖和控制用的 socket


def page_url(page):
    return f"{SCHEME}://{APP_HOST}/{page}"


def version():
    try:
        return (INSTALL / "VERSION").read_text(encoding="utf-8").strip()
    except OSError:
        return "0"


def launcher():
    """自己的啟動指令（多開、--ensure、MCP 配置裡都用它）。裝好後是 ~/.local/bin/claudia-pet，開發時是倉庫裡的 linux/claudia-pet"""
    exe = _env("CLAUDIA_EXE")
    if exe:
        return exe
    return str(INSTALL / "linux" / "claudia-pet")


# ---------------- JSON / 記錄檔 ----------------
def read_text(path):
    try:
        return Path(path).read_text(encoding="utf-8")
    except (OSError, UnicodeDecodeError):
        return None


def read_json(path):
    text = read_text(path)
    if text is None:
        return None
    try:
        v = json.loads(text.lstrip("﻿"))
    except ValueError:
        return None
    return v if isinstance(v, dict) else None


def write_json(path, data):
    """先寫暫存檔再換上去。暫存檔名每次不同：幾隻桌寵同時寫同一個檔案時，固定的 .tmp 會被互相截斷（2026-12-09）"""
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(f"{path.name}.{os.getpid()}.{uuid.uuid4().hex[:8]}.tmp")
    try:
        with open(tmp, "x", encoding="utf-8") as f:
            f.write(json.dumps(data, ensure_ascii=False))
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, path)
    except BaseException:
        try:
            tmp.unlink()
        except OSError:
            pass
        raise


def dumps(v):
    return json.dumps(v, ensure_ascii=False)


def changed_state(path, stamps, *, max_bytes, not_before=None):
    """Read a changed plugin file. A partial write is retried on the next poll."""
    try:
        stat = path.stat()
    except OSError:
        stamps.pop(path, None)
        return None
    if stat.st_size > max_bytes or not_before is not None and stat.st_mtime < not_before:
        stamps.pop(path, None)
        return None
    stamp = stat.st_mtime_ns, stat.st_size
    if stamps.get(path) == stamp:
        return None
    value = read_json(path)
    if value is None:
        return None
    stamps[path] = stamp
    return value, stat.st_mtime


pet_id = "main"
join_token = None   # 負責人加這一隻時給的標記（--join），報到時帶回去，好和取消前叫出來的舊程序分開


def is_main():
    return pet_id == "main"


def log(text):
    try:
        DATA.mkdir(parents=True, exist_ok=True)
        f = DATA / "linux.log"
        if f.exists() and f.stat().st_size > 1_000_000:
            f.unlink()
        with open(f, "a", encoding="utf-8") as out:
            out.write(time.strftime("%Y-%m-%d %H:%M:%S ") + ("" if is_main() else f"[{pet_id}] ") + str(text) + "\n")
    except OSError:
        pass
    if os.environ.get("CLAUDIA_DEBUG"):
        print(text, file=sys.stderr)


# ---------------- 多開（2026-11-27 起每隻平級）----------------
# 每隻是一個獨立程序，編號只用來找它自己的設定和網頁資料（main 的在資料目錄最上層——原來第一隻的，不用搬；別的在 pets/<編號>/）。
# 介面上的「第幾只」是它在名單裡的位置；誰是負責人見 pethub.py
MAX_PETS = 5


def pet_dir():
    return DATA if is_main() else DATA / "pets" / pet_id


def webview_dir():
    return pet_dir() / "webkit"


def valid_pet_id(i):
    return i == "main" or (isinstance(i, str) and 1 <= len(i) <= 8 and i.isdigit())


PETS_FILE = DATA / "pets.json"


def roster():
    """名單：現在有哪幾只、按什麼順序（第幾只）。舊格式 {ids: [多開的幾隻]} 前面補上原來的第一隻"""
    ids = try_roster()
    return ids if ids is not None else []


def try_roster():
    """讀名單，分清「確實是空的」（沒有這個檔案，返回 []）和「讀不到」（正被寫、壞了，返回 None）。
    負責人只在接手時讀一次，讀不到不能當成空名單，不然連上來的幾隻都會被當成已經送走（2026-11-27 Codex 複審）"""
    if not PETS_FILE.exists():
        return []
    d = read_json(PETS_FILE)
    if d is None:
        return None
    ids = d.get("pets") if isinstance(d.get("pets"), list) else (["main"] + d["ids"]) if isinstance(d.get("ids"), list) else []
    out = []
    for i in ids:
        if valid_pet_id(i) and i not in out:
            out.append(i)
    return out[:MAX_PETS]


def save_roster(ids):
    """只有負責人寫"""
    write_json(PETS_FILE, {"pets": list(ids)})


_physics_ranges = None


def physics_ranges():
    """物理引數的範圍、預設值、步長：三端共用 web/physics.json（2026-11-27 Codex 複審：原來 Windows、Linux、設定頁各寫一份）。
    編號 → {min, max, default, step}；讀不到的項跳過"""
    global _physics_ranges
    if _physics_ranges is None:
        raw = read_json(INSTALL / "web" / "physics.json")
        table = {}
        for k, r in (raw.items() if isinstance(raw, dict) else ()):
            try:
                table[k] = {f: float(r[f]) for f in ("min", "max", "default", "step")}
            except (TypeError, KeyError, ValueError):
                log(f"web/physics.json 裡 {k} 這一項不對，跳過")
        if not all(k in table for k in ("throwPower", "gravity", "restitution", "groundFriction")):
            log("web/physics.json 讀不到或不全：拖曳直接跟手、不扔不彈（安裝不完整？）")
        _physics_ranges = table
    return _physics_ranges


# 所有可用的編號，按先用誰排：main（它的設定在最上層），再 2、3……比名額多一個：剛送走的那隻揮手時佔著編號也能再加
PET_IDS = ["main"] + [str(n) for n in range(2, MAX_PETS + 2)]


def free_pet_id(usable):
    """新來的一隻用哪個編號：按 PET_IDS 的順序第一個 usable 的；都不行返回 None。啟動時和「再來一隻」都走這裡"""
    return next((i for i in PET_IDS if usable(i)), None)


# ---------------- 所有桌寵共用的設定（2026-11-27）----------------
# 隱藏快速鍵、三項任務通知、滑鼠穿透、待在桌面上時的層級不跟著某一隻走：放在 app.json。第一次從原來第一隻的設定裡搬過來
APP_FILE = DATA / "app.json"
APP_KEYS = ("hideHotkey", "notifyResults", "notifyWaiting", "notifyBackgroundOnly", "clickThrough", "deskLayer", "checkUpdates")
app = {}


def load_app():
    global app
    d = read_json(APP_FILE)
    # 檔案在、只是讀不到（寫到一半、壞了）：重試幾次，還不行就沿用記憶體裡的，不寫回。
    # 只有負責人寫 app.json；這裡要是當成「沒有檔案」重建一份寫回去，會把負責人剛存的共用設定蓋掉（2026-12-09）
    for _ in range(3):
        if d is not None or not APP_FILE.exists():
            break
        time.sleep(0.05)
        d = read_json(APP_FILE)
    if d is None and APP_FILE.exists():
        log("讀不到共用設定，先沿用目前的")
        return
    if d is None:
        old = read_json(DATA / "settings.json") or {}
        d = {k: old[k] for k in APP_KEYS if k in old}
        try:
            write_json(APP_FILE, d)
        except OSError as e:
            log("儲存共用設定失敗: " + str(e))
    app = d


def save_app(d=None):
    try:
        write_json(APP_FILE, app if d is None else d)
        return True
    except OSError as e:
        log("儲存共用設定失敗: " + str(e))
        return False


def set_app(key, text):
    """負責人改一項共用設定（別的幾隻把「哪一項、改成什麼」交給它，只有它寫 app.json，免得互相蓋掉）。
    值按文字傳：開關是 true / false。返回 (成沒成, 沒成的原因)；檔案先寫成功才換記憶體裡的，寫不進去就保留舊設定"""
    if key in ("notifyResults", "notifyWaiting", "notifyBackgroundOnly", "clickThrough", "checkUpdates"):
        if text not in ("true", "false"):
            return False, "這一項設定沒認出來"
        value = text == "true"
    elif key == "hideHotkey" and text in ("p", "h", "off"):
        value = text
    elif key == "deskLayer" and text in ("top", "yield", "normal"):
        value = text
    else:
        return False, "這一項設定沒認出來"
    if not save_app(dict(app, **{key: value})):
        return False, "設定沒能儲存，還是原來的樣子"
    app[key] = value
    return True, ""


def app_on(key):
    """沒寫過的開關：通知、檢查更新預設開，滑鼠穿透預設關"""
    v = app.get(key)
    return v if isinstance(v, bool) else key != "clickThrough"


# ---------------- 設定 ----------------
settings = {}


def settings_file():
    return pet_dir() / "settings.json"


def load_settings():
    global settings
    own = read_json(settings_file())
    if own is None and not is_main():
        # 新來的一隻：先照第一隻的設定（大小、手感這些），位置、待在哪、名字用自己的
        own = read_json(DATA / "settings.json") or {}
        for k in ("follow", "desk", "mode", "names"):
            own.pop(k, None)
    settings = own or {}
    if not isinstance(settings.get("names"), dict):
        settings["names"] = {}


def save_settings():
    global _save_timer
    if _save_timer:
        from gi.repository import GLib
        GLib.source_remove(_save_timer)
        _save_timer = None
    try:
        write_json(settings_file(), settings)
    except OSError as e:
        log("儲存設定失敗: " + str(e))


# 拖大小滑塊、縮放動畫每一幀都會改設定（大小、相對位置）：記憶體裡馬上改，檔案等停下 0.4 秒再寫一次（2026-11-27）。
# 計時器在主迴圈裡跑，和改設定的程式碼同一個執行緒；退出前 flush_settings 補寫
_save_timer = None


def save_settings_soon():
    global _save_timer
    from gi.repository import GLib
    if _save_timer:
        GLib.source_remove(_save_timer)

    def due():
        global _save_timer
        _save_timer = None
        save_settings()
        return False

    _save_timer = GLib.timeout_add(400, due)


def flush_settings():
    if _save_timer:
        save_settings()


def flag(key):
    return settings.get(key) is True


def setting_on(key):
    """沒存過算開"""
    v = settings.get(key)
    return not isinstance(v, bool) or v


def names():
    return settings["names"]


# ---------------- 執行方式：跟著 Claude / 獨立執行（所有幾隻共用 run.json） ----------------
RUN_FILE = DATA / "run.json"
_standalone = False
_run_stamp = None
_run_checked = 0.0


def has_run_mode():
    return RUN_FILE.exists()


def standalone():
    """按 run.json 的修改時間快取，最多一秒看一次：別的那隻改了，這一隻一秒內跟上"""
    global _standalone, _run_stamp, _run_checked
    now = time.monotonic()
    if now - _run_checked < 1:
        return _standalone
    _run_checked = now
    try:
        stamp = RUN_FILE.stat().st_mtime_ns if RUN_FILE.exists() else None
        if stamp != _run_stamp:
            _run_stamp = stamp
            d = read_json(RUN_FILE)
            _standalone = bool(d) and d.get("mode") == "standalone"
    except OSError:
        pass
    return _standalone


def set_standalone(on):
    global _standalone, _run_checked
    try:
        write_json(RUN_FILE, {"mode": "standalone" if on else "claude"})
    except OSError as e:
        log("儲存執行方式失敗: " + str(e))
    _standalone = on
    _run_checked = 0.0


# ---------------- 內建素材 ----------------
_character_dirs = {}


def character_dir(cid):
    return _character_dirs.get(cid, CHARACTERS / cid)


def _same_file(src, dst):
    try:
        a, b = src.stat(), dst.stat()
    except OSError:
        return False
    return a.st_size == b.st_size and int(a.st_mtime) == int(b.st_mtime)


def _digest(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(256 * 1024), b""):
            digest.update(block)
    return digest.digest()


def _same_resources(src, dst):
    if src.is_symlink() or dst.is_symlink() or os.path.ismount(dst) or not dst.is_dir():
        return False
    originals = {p.name: p for p in src.iterdir() if not (p.is_dir() and p.name.lower() == "raw")}
    copies = {p.name: p for p in dst.iterdir()}
    if originals.keys() != copies.keys():
        return False
    for name, copy in copies.items():
        original = originals[name]
        if original.is_symlink() or copy.is_symlink() or original.is_dir() != copy.is_dir():
            return False
        if not copy.is_dir() and (
            not original.is_file() or not copy.is_file() or original.stat().st_size != copy.stat().st_size
        ):
            return False
    for name, copy in copies.items():
        original = originals[name]
        if copy.is_dir():
            if not _same_resources(original, copy):
                return False
        elif _digest(original) != _digest(copy):
            return False
    return True


def _match_mirror_layout(directory, expected, files):
    if directory.is_symlink() or os.path.ismount(directory) or not directory.is_dir():
        return False
    entries = {path.name: path for path in directory.iterdir()}
    if entries.keys() != expected.keys():
        return False
    for name, path in entries.items():
        item = expected[name]
        if path.is_symlink():
            return False
        if isinstance(item, dict):
            if not _match_mirror_layout(path, item, files):
                return False
        elif (not isinstance(item, list) or len(item) != 2 or type(item[0]) is not int
              or not isinstance(item[1], str) or not path.is_file() or path.stat().st_size != item[0]):
            return False
        else:
            files.append((path, item[1]))
    return True


def _match_legacy_mirror(directory, releases):
    if not isinstance(releases, dict):
        return None
    for version, expected in releases.items():
        files = []
        # A leaf is [byte length, uppercase SHA-256]. Check the entire layout before reading asset contents.
        if isinstance(expected, dict) and _match_mirror_layout(directory, expected, files) and files:
            if all(_digest(path).hex().upper() == checksum for path, checksum in files):
                return version
    return None


def sync_resources():
    CHARACTERS.mkdir(parents=True, exist_ok=True)
    STATE.mkdir(parents=True, exist_ok=True)
    src = INSTALL / "characters"
    if not src.is_dir() or src.resolve() == CHARACTERS.resolve() or CHARACTERS.is_symlink():
        return
    legacy = None
    history_root = DATA / "builtin-resource-sync"
    for d in sorted(src.iterdir()):
        if not d.is_dir():
            continue
        dst = CHARACTERS / d.name
        try:
            history = history_root / d.name
            if history_root.is_symlink() or history.is_symlink():
                continue
            previous = history / "previous"
            # Once the mirror has been retired, keep any old interrupted-sync backup out of character selection.
            if (not dst.exists() and not dst.is_symlink() and previous.is_dir() and not previous.is_symlink()
                    and not any(path.is_dir() for path in history.glob("retired-*"))):
                os.replace(previous, dst)
            if not dst.is_dir() or dst.is_symlink():
                continue
            if not _same_resources(d, dst):
                if legacy is None:
                    legacy = read_json(src / "legacy-mirrors.json") or {}
                version = _match_legacy_mirror(dst, legacy.get(d.name))
                if version is None or _read_character(d) is None:
                    continue
                history.mkdir(parents=True, exist_ok=True)
                backup = history / ("retired-" + uuid.uuid4().hex)
                os.rename(dst, backup)
                log(f"已備份 {version} 內建角色映象 {d.name}：{backup}")
                continue
            # Leave the active directory intact if moving it fails. A failed cleanup
            # after moving cannot make a partially deleted character visible.
            duplicate = DATA / ("builtin-duplicate-" + uuid.uuid4().hex)
            os.rename(dst, duplicate)
            try:
                shutil.rmtree(duplicate)
            except OSError as e:
                log(f"清理已驗證映象失敗 {duplicate}: {e}")
        except OSError as e:
            log(f"清理角色映象失敗 {dst}: {e}")
    for md in src.glob("*.md"):
        try:
            if not _same_file(md, CHARACTERS / md.name):
                shutil.copy2(md, CHARACTERS / md.name)
        except OSError as e:
            log(f"同步說明檔案失敗 {md}: {e}")

# ---------------- 角色清單 ----------------
def is_sprite(stem):
    return stem not in ("portrait", "portrait-card", "avatar")


def _url(cid, *parts):
    return f"{SCHEME}://{DATA_HOST}/characters/" + "/".join(urllib.parse.quote(p, safe="") for p in (cid, *parts))


def _sprites(d):
    cid = d.name
    poses, blink, blink_base = {}, None, None
    files = sorted((f for f in d.iterdir() if f.is_file() and f.suffix.lower() in (".webp", ".png")), key=lambda f: f.name)
    for f in files:
        stem = f.stem
        if not is_sprite(stem):
            continue
        url = _url(cid, f.name)
        if stem == "idle-blink":
            blink = url
            continue
        if stem == "idle":
            blink_base = url
        poses.setdefault(stem.split("-")[0], []).append(url)
    return poses, blink, blink_base


def _sheets(d):
    anim = d / ANIM_DIR
    if not anim.is_dir():
        return {}
    return {f.stem: _url(d.name, ANIM_DIR, f.name) for f in sorted(anim.glob("*.webp"), key=lambda f: f.name)}


def _videos(d):
    """anim/ 裡的 .webm（VP9 + 透明通道）：character.json 的 animations 按檔名引用，有就播影片；
    同名精靈圖可以沒有（2026-11-27 起 Claude 角色只留影片），沒有影片才播精靈圖"""
    anim = d / ANIM_DIR
    if not anim.is_dir():
        return {}
    return {f.stem: _url(d.name, ANIM_DIR, f.name) for f in sorted(anim.glob("*.webm"), key=lambda f: f.name)}


def _read_character(directory):
    info = read_json(directory / "character.json")
    if info is None:
        return None
    poses, blink, blink_base = _sprites(directory)
    sheets, videos = _sheets(directory), _videos(directory)
    if "idle" not in poses and "default" not in poses:
        animations = info.get("animations")
        idle = animations.get("idle") if isinstance(animations, dict) else None
        idle_sheets = idle.get("sheets") if isinstance(idle, dict) else None
        if not isinstance(idle_sheets, list) or not any(
            isinstance(name, str) and (name in sheets or name in videos) for name in idle_sheets
        ):
            return None
    info.update(poses=poses, blink=blink, blinkBase=blink_base, sheets=sheets, videos=videos)
    return info


def manifest():
    global _character_dirs
    chars, selected = {}, {}
    dirs = [d for root in (CHARACTERS, INSTALL / "characters") if root.is_dir()
            for d in root.iterdir() if d.is_dir()]
    for d in sorted(dirs, key=lambda x: x.name):
        if d.name in selected:
            continue
        info = _read_character(d)
        if info is None:
            continue
        info["defaultName"] = info.get("name") if isinstance(info.get("name"), str) else d.name   # 改名留空時恢復成它
        custom = names().get(d.name)
        if isinstance(custom, str) and custom.strip():
            info["name"] = custom.strip()
        chars[d.name] = info
        selected[d.name] = d
    _character_dirs = selected
    return {"characters": chars}


def resolve_sprite(path):
    """claudia://data/characters/<角色>/<圖> 或 …/<角色>/anim/<圖> → 檔案。只給 .webp / .png，別的一律不給"""
    parts = path.split("/")
    anim = len(parts) == 5 and parts[3] == ANIM_DIR
    if (len(parts) != 4 and not anim) or parts[0] != "" or parts[1] != "characters":
        return None
    character, name = urllib.parse.unquote(parts[2]), urllib.parse.unquote(parts[-1])
    for seg in (character, name):
        if not seg or seg in (".", "..") or "/" in seg or "\\" in seg or "\0" in seg:
            return None
    ext = os.path.splitext(name)[1].lower()
    if ext not in (".webp", ".png") and not (anim and ext == ".webm"):   # .webm 只在 anim/ 裡（2026-11-25 試驗影片播放）
        return None
    root = character_dir(character).parent.resolve()
    full = (root / character / ANIM_DIR / name) if anim else (root / character / name)
    full = full.resolve()
    if root not in full.parents:
        return None
    return full, {".webp": "image/webp", ".webm": "video/webm"}.get(ext, "image/png")


def reap(proc):
    """子程序退出後把它收掉（背景執行緒等它），不然一直掛著一個 <defunct> 殭屍程序（2026-11-26：notify-send、picom -b 都留過）"""
    import threading
    threading.Thread(target=proc.wait, daemon=True, name="reap").start()
    return proc
