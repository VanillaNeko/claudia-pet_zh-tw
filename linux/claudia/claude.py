"""接入 Claude、找 Claude 桌面端程序、--ensure、--mcp（對應 Windows 版 Pet.Claude.cs、Ensure.cs、Mcp.cs）。

兩項接入，claudia-pet 自己改配置，改之前先備份（<檔案>.bak-claudia-<時間>，只留 3 份）：
  plugin  Claude Code 外掛：把安裝目錄裡的 plugin 資料夾加進 ~/.claude/settings.json 的 env.CLAUDE_CODE_PLUGIN_DIRS
          （Linux 上多個目錄用冒號隔開，和 PATH 一樣；別人的照留）
  mcp     桌面端 MCP：在 ~/.config/Claude/claude_desktop_config.json 的 mcpServers 裡加 claudia-pet → claudia-pet --mcp
"""
import fcntl
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

from . import store

PLUGIN_SEP = ":"


def plugin_dir():
    return store.INSTALL / "plugin"


def claude_settings():
    base = os.environ.get("CLAUDE_CONFIG_DIR") or str(Path.home() / ".claude")
    return Path(base) / "settings.json"


def desktop_config():
    base = os.environ.get("XDG_CONFIG_HOME") or str(Path.home() / ".config")
    return Path(base) / "Claude" / "claude_desktop_config.json"


def _plugin_dirs(settings):
    env = settings.get("env") if isinstance(settings, dict) else None
    v = env.get("CLAUDE_CODE_PLUGIN_DIRS") if isinstance(env, dict) else None
    return [x for x in v.split(PLUGIN_SEP) if x.strip()] if isinstance(v, str) else []


def _same_path(a, b):
    try:
        return os.path.realpath(os.path.expanduser(os.path.expandvars(a.strip()))) == os.path.realpath(str(b))
    except Exception:
        return False


def plugin_installed():
    return any(_same_path(d, plugin_dir()) for d in _plugin_dirs(store.read_json(claude_settings())))


def mcp_installed():
    cfg = store.read_json(desktop_config())
    servers = cfg.get("mcpServers") if cfg else None
    return isinstance(servers, dict) and store.APP_NAME in servers


def connected():
    return plugin_installed() or mcp_installed()


def _backup(path):
    path = Path(path)
    if not path.exists():
        return None
    copy = path.with_name(path.name + ".bak-claudia-" + time.strftime("%Y%m%d-%H%M%S"))
    shutil.copy2(path, copy)
    try:
        for old in sorted(path.parent.glob(path.name + ".bak-claudia-*"), reverse=True)[3:]:
            old.unlink()
    except OSError:
        pass
    return copy


def set_plugin(install):
    pd = plugin_dir()
    if install and not (pd / ".claude-plugin" / "plugin.json").exists():
        raise RuntimeError(f"沒找到外掛資料夾：{pd}\n請用完整的安裝包重新安裝 {store.APP_NAME}。")
    f = claude_settings()
    if not install and not plugin_installed():
        return "沒有接入過 Claude Code 外掛，不用撤銷。"
    settings = store.read_json(f)
    if settings is None and f.exists():
        raise RuntimeError(f"讀不懂 {f}，這次沒有改。")
    settings = settings or {}
    dirs = [d for d in _plugin_dirs(settings) if not _same_path(d, pd)]
    if install:
        dirs.append(str(pd))
    env = settings.get("env")
    if not isinstance(env, dict):
        env = settings["env"] = {}
    if dirs:
        env["CLAUDE_CODE_PLUGIN_DIRS"] = PLUGIN_SEP.join(dirs)
    else:
        env.pop("CLAUDE_CODE_PLUGIN_DIRS", None)
    if not env:
        settings.pop("env", None)
    backup = _backup(f)
    store.write_json(f, settings)
    msg = "已接入 Claude Code 外掛。新開的 Code 工作階段生效。" if install else "已撤銷 Claude Code 外掛。"
    return msg + f"\n\n改了：{f}" + (f"\n備份：{backup}" if backup else "")


def set_mcp(install):
    f = desktop_config()
    if not install and not mcp_installed():
        return "沒有接入過 Claude 桌面端，不用撤銷。"
    cfg = store.read_json(f)
    if cfg is None and f.exists():
        raise RuntimeError(f"讀不懂 {f}，這次沒有改。")
    cfg = cfg or {}
    servers = cfg.get("mcpServers")
    if not isinstance(servers, dict):
        servers = cfg["mcpServers"] = {}
    if install:
        servers[store.APP_NAME] = {"command": store.launcher(), "args": ["--mcp"]}
    else:
        servers.pop(store.APP_NAME, None)
    if not servers:
        cfg.pop("mcpServers", None)
    backup = _backup(f)
    store.write_json(f, cfg)
    msg = "已接入 Claude 桌面端。完全退出 Claude 再開啟後生效。" if install else "已撤銷 Claude 桌面端的接入。重開 Claude 後生效。"
    return msg + f"\n\n改了：{f}" + (f"\n備份：{backup}" if backup else "")


def seen_text():
    try:
        ts = float((store.STATE / "seen-plugin").read_text().strip())
    except (OSError, ValueError):
        return "還沒收到過訊息：新開一個 Code 工作階段、讓她乾點活試試"
    ago = time.time() - ts
    if ago < 60:
        when = "剛剛"
    elif ago < 3600:
        when = f"{int(ago // 60)} 分鐘前"
    elif ago < 86400:
        when = f"{int(ago // 3600)} 小時前"
    else:
        when = f"{int(ago // 86400)} 天前"
    return "上次收到訊息：" + when


# ---------------- GNOME Shell 擴充功能（跟著 Claude 視窗） ----------------
# 裝到 ~/.local/share/gnome-shell/extensions/<uuid>，再把 uuid 加進 org.gnome.shell 的 enabled-extensions。
# Wayland 下 GNOME Shell 只在登入時載入擴充功能：裝好、更新、撤銷都要登出重新登入一次（是電腦的登入，不是 Claude 賬號）
EXTENSION_UUID = "claudia-pet@kirito1207.github.io"


def gnome_session():
    return "GNOME" in (os.environ.get("XDG_CURRENT_DESKTOP") or "").upper() and shutil.which("gnome-shell") is not None


def extension_src():
    return store.INSTALL / "linux" / "gnome-extension" / EXTENSION_UUID


def extension_dst():
    base = os.environ.get("XDG_DATA_HOME") or str(Path.home() / ".local" / "share")
    return Path(base) / "gnome-shell" / "extensions" / EXTENSION_UUID


def _shell_settings():
    from gi.repository import Gio
    src = Gio.SettingsSchemaSource.get_default()
    if src is None or src.lookup("org.gnome.shell", True) is None:
        return None
    return Gio.Settings.new("org.gnome.shell")


def extension_enabled():
    st = _shell_settings()
    return bool(st) and EXTENSION_UUID in st.get_strv("enabled-extensions")


def extension_installed():
    return (extension_dst() / "metadata.json").exists() and extension_enabled()


def set_gnome_extension(install):
    from gi.repository import Gio
    st = _shell_settings()
    if st is None:
        raise RuntimeError("這臺電腦不是 GNOME 桌面，用不了這個擴充功能；她會一直待在桌面上。")
    dst = extension_dst()
    if not install and not dst.exists() and EXTENSION_UUID not in st.get_strv("enabled-extensions"):
        return "沒有裝過 GNOME 擴充功能，不用撤銷。"
    enabled = [u for u in st.get_strv("enabled-extensions") if u != EXTENSION_UUID]
    disabled = [u for u in st.get_strv("disabled-extensions") if u != EXTENSION_UUID]
    if install:
        src = extension_src()
        if not (src / "metadata.json").exists():
            raise RuntimeError(f"沒找到擴充功能資料夾：{src}\n請用完整的安裝包重新安裝 {store.APP_NAME}。")
        tmp = dst.with_name(dst.name + ".new")
        if tmp.exists():
            shutil.rmtree(tmp)
        shutil.copytree(src, tmp)
        if dst.exists():
            shutil.rmtree(dst)
        os.replace(tmp, dst)
        enabled.append(EXTENSION_UUID)
    else:
        if dst.exists():
            shutil.rmtree(dst)
    st.set_strv("enabled-extensions", enabled)
    st.set_strv("disabled-extensions", disabled)
    Gio.Settings.sync()
    if install:
        return ("已裝好 GNOME 擴充功能。\n\n登出電腦、重新登入後生效（是 Ubuntu 的登入，Claude 賬號不受影響）。"
                "生效後，在「位置與多開」裡把她改成待在「Claude 視窗裡」。" + f"\n\n裝在：{dst}")
    return "已撤銷 GNOME 擴充功能。登出重新登入後完全卸掉；在那之前她已經待在桌面上了。"


def integrations(extension_running=False):
    plugin, mcp = plugin_installed(), mcp_installed()
    rows = [
        {"id": "plugin", "label": "Claude Code 外掛", "installed": plugin,
         "note": "Code 工作階段的工作狀態和額度；工作階段開始時叫她出來。新開的工作階段生效",
         "detail": seen_text() if plugin else None},
        {"id": "mcp", "label": "Claude 桌面端（MCP）", "installed": mcp,
         "note": "Claude 一開啟就叫她出來，只用對話時也在（對話裡沒有工作狀態）。重開 Claude 生效"},
    ]
    if gnome_session():
        installed = extension_installed()
        rows.append({
            "id": "gnome", "label": "GNOME 擴充功能（跟著 Claude 視窗）", "installed": installed,
            "note": "Wayland 下她自己看不到 Claude 的視窗，要這個擴充功能告訴她。接入後登出電腦、重新登入一次生效（不是 Claude 賬號）",
            "detail": "正在執行：可以在「位置與多開」裡讓她待在 Claude 視窗裡" if extension_running
            else "已裝好，登出電腦、重新登入後生效" if installed else None,
        })
    return rows


# ---------------- Claude 桌面端程序 ----------------
_CLK = os.sysconf("SC_CLK_TCK") if hasattr(os, "sysconf") else 100


def _boot_time():
    try:
        for line in open("/proc/stat"):
            if line.startswith("btime "):
                return float(line.split()[1])
    except OSError:
        pass
    return 0.0


def claude_app_pids():
    """Claude 桌面端的主程序（…/claude-desktop，不帶 --type= 的那個）；Claude Code 指令列（claude）不算"""
    found = {}
    for entry in os.scandir("/proc"):
        if not entry.name.isdigit():
            continue
        try:
            exe = os.readlink(f"/proc/{entry.name}/exe")
        except OSError:
            continue
        if os.path.basename(exe).replace(" (deleted)", "") not in ("claude-desktop", "Claude"):
            continue
        try:
            cmd = open(f"/proc/{entry.name}/cmdline", "rb").read().split(b"\0")
        except OSError:
            continue
        if any(a.startswith(b"--type=") for a in cmd):
            continue
        found[int(entry.name)] = exe
    return set(found)


def claude_started_at():
    """Claude 桌面端最早的那個主程序是什麼時候開的（unix 秒）；沒開返回 None"""
    first, boot = None, _boot_time()
    for pid in claude_app_pids():
        try:
            stat = open(f"/proc/{pid}/stat").read()
            start = boot + int(stat.rsplit(")", 1)[1].split()[19]) / _CLK
        except (OSError, ValueError, IndexError):
            continue
        first = start if first is None else min(first, start)
    return first


# ---------------- 單執行個體 ----------------
def lock_path(pid_id):
    return store.RUN / f"{pid_id}.lock"


def socket_path(pid_id="main"):
    return store.RUN / f"{pid_id}.sock"


def pet_running(pid_id="main"):
    store.RUN.mkdir(parents=True, exist_ok=True)
    try:
        fd = os.open(lock_path(pid_id), os.O_RDWR | os.O_CREAT, 0o600)
    except OSError:
        return False
    try:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        fcntl.flock(fd, fcntl.LOCK_UN)
        return False
    except OSError:
        return True
    finally:
        os.close(fd)


def take_lock(pid_id):
    """拿到這一隻的鎖返回檔案描述符（程序退出前一直開著），已經有一個在跑返回 None"""
    store.RUN.mkdir(parents=True, exist_ok=True)
    fd = os.open(lock_path(pid_id), os.O_RDWR | os.O_CREAT, 0o600)
    try:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return fd
    except OSError:
        os.close(fd)
        return None


def send_command(cmd, pid_id="main"):
    """給正在跑的那一隻發一句話（show / toggle / quit），發出去了返回 True"""
    import socket
    s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    try:
        s.settimeout(2)
        s.connect(str(socket_path(pid_id)))
        s.sendall(cmd.encode() + b"\n")
        return True
    except OSError:
        return False
    finally:
        s.close()


# ---------------- --ensure / --mcp ----------------
BY_CLAUDE_ARG = "--by-claude"
USER_QUIT_FLAG = store.DATA / "user-quit"


def launch(args):
    """起一個獨立的程序（新工作階段、不繼承輸入輸出）：外掛和 MCP 都是 Claude 的子程序，Claude 關掉時不能把她一起帶走"""
    try:
        # MCP 服務一直開著：桌寵退出後要收掉，不然留一個殭屍程序
        p = store.reap(subprocess.Popen([store.launcher(), *args], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                        stderr=subprocess.DEVNULL, start_new_session=True, close_fds=True, cwd=str(Path.home())))
        return f"已開啟（獨立程序 {p.pid}）"
    except OSError as e:
        return "開啟失敗：" + str(e)


def ensure():
    """Claude Code 外掛、桌面端 MCP 用它把桌寵叫出來；返回這次的結果（寫進記錄檔）"""
    if pet_running("leader"):   # 有負責人就是在跑（每隻平級，見 pethub.py）
        return "已經在跑"
    if USER_QUIT_FLAG.exists():
        quit_at = USER_QUIT_FLAG.stat().st_mtime
        claude_at = claude_started_at()
        if claude_at is None or claude_at <= quit_at:
            return "不開啟：你從選單退出過，這個 Claude 是在那之前就開著的"
    return launch([BY_CLAUDE_ARG])


def mcp_serve():
    """寫在 Claude 桌面端配置裡的本地 MCP 服務：不提供工具，只借 MCP 的生命週期把她叫出來。一行一個 JSON-RPC 訊息"""
    store.log("MCP 服務啟動：" + ensure())
    out = sys.stdout
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except ValueError:
            continue
        if not isinstance(msg, dict) or msg.get("id") is None:
            continue   # 通知（notifications/*）不用回
        method = msg.get("method")
        reply = {"jsonrpc": "2.0", "id": msg["id"]}
        if method == "initialize":
            p = msg.get("params") or {}
            reply["result"] = {
                "protocolVersion": p.get("protocolVersion") if isinstance(p.get("protocolVersion"), str) else "2024-11-05",
                "capabilities": {"tools": {}},
                "serverInfo": {"name": store.APP_NAME, "version": store.version()},
                "instructions": store.APP_NAME + " 是 Claude 娘桌寵，只借這個連線跟著 Claude 開啟和關閉，不提供工具。",
            }
        elif method == "ping":
            reply["result"] = {}
        elif method == "tools/list":
            reply["result"] = {"tools": []}
        else:
            reply["error"] = {"code": -32601, "message": f"{store.APP_NAME} 不提供這個功能：{method}"}
        try:
            out.write(json.dumps(reply, ensure_ascii=False) + "\n")
            out.flush()
        except OSError:
            break
    store.log("MCP 服務結束（Claude 關掉了連線）")
