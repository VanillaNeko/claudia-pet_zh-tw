"""claudia-pet Linux 版入口（對應 Windows 版 app/src/Program.cs）。

  claudia-pet                       開啟（已經開著就讓她回到預設位置）
  claudia-pet --toggle              藏起來 / 再按一次出來（GNOME 自訂快速鍵調的就是這個）
  claudia-pet --show | --quit       叫出來 / 退出
  claudia-pet --ensure              給 Claude 用：沒開就開啟（Claude Code 外掛、桌面端 MCP 調）
  claudia-pet --mcp                 給 Claude 桌面端用的 MCP 服務（stdio）
  claudia-pet --connect [plugin|mcp|gnome|all] / --disconnect [...]   接入 / 撤銷（gnome = 跟著 Claude 視窗的 GNOME 擴充功能）
  claudia-pet --pet 2 [--mode desktop|claude]                   多開的那幾只，由第一隻帶起來
"""
import faulthandler
import os
import sys
import time

# 程序被 C 層面的錯誤弄死時（段錯誤、glibc 報 corrupted double-linked list 後中止）把當時每個執行緒正在跑的
# Python 呼叫棧打到 stderr（~/.claudia/stderr.log）。2026-11-22 拖曳後崩過好幾次，沒留下別的線索
faulthandler.enable()

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from claudia import claude, store  # noqa: E402

MENU_QSS = """
QMenu { background: #fffaf6; border: 1px solid #ead8ca; border-radius: 10px; padding: 4px 0; }
QMenu::item { padding: 6px 22px 6px 14px; border-radius: 6px; margin: 0 4px; color: #3b2a20; }
QMenu::item:selected { background-color: #fde3cf; color: #3b2a20; }
QMenu::separator { height: 1px; background: #ead8ca; margin: 4px 10px; }
QMenu::indicator { width: 14px; height: 14px; left: 4px; }
"""


def arg_after(args, flag):
    i = args.index(flag)
    return args[i + 1] if i + 1 < len(args) else None


def choose_run_mode(fresh, by_claude):
    """還沒選過執行方式時選一次：第一次用的一律「獨立執行」並待在桌面上（2026-11-27 使用者定：有人沒裝 Claude 桌面端、
    只用 Claude Code，「跟著 Claude」找不到桌面端視窗 30 秒就退出）；以前用過的（已有設定）照舊「跟著 Claude」"""
    try:
        connected = claude.connected()
    except Exception:
        connected = False
    standalone = fresh
    store.set_standalone(standalone)
    if standalone and "mode" not in store.settings:
        store.settings["mode"] = "desktop"
        store.save_settings()
    store.log(f"執行方式：{'獨立執行' if standalone else '跟著 Claude'}（第一次用 = {fresh}，Claude 叫出來的 = {by_claude}，已接入 Claude = {connected}）")


SESSION_VARS = ("DISPLAY", "XAUTHORITY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR", "DBUS_SESSION_BUS_ADDRESS",
                "XDG_SESSION_TYPE", "XDG_CURRENT_DESKTOP")


def env_from_ancestors():
    """沿父程序一級級往上找，第一個有 DISPLAY / WAYLAND_DISPLAY 的程序，把它的工作階段變數補進自己的環境（只補沒有的）。
    有的桌面（2026-11-23 那台 Debian 13 + Openbox，Claude 桌面端外面套著 cage）給 MCP 的環境只剩幾個變數，
    claude-desktop 自己的環境裡也沒有 DISPLAY，再往上的啟動指令碼才有；systemd 使用者工作階段裡也沒有，X 也不是 :0。
    讀的是自己這個使用者的程序的 /proc/<pid>/environ。返回找到的那個程序號，沒找到返回 0"""
    pid = os.getppid()
    for _ in range(16):
        if pid <= 1:
            return 0
        try:
            with open(f"/proc/{pid}/environ", "rb") as f:
                env = dict(kv.split("=", 1) for kv in f.read().decode("utf-8", "replace").split("\0") if "=" in kv)
        except OSError:
            env = {}
        if env.get("DISPLAY") or env.get("WAYLAND_DISPLAY"):
            for k in SESSION_VARS:
                if env.get(k) and not os.environ.get(k):
                    os.environ[k] = env[k]
            return pid
        try:
            with open(f"/proc/{pid}/stat") as f:
                pid = int(f.read().rsplit(")", 1)[1].split()[1])   # 「pid (名字) 狀態 父程序號 …」
        except (OSError, ValueError, IndexError):
            return 0
    return 0


def fill_session_env(override=False):
    """Claude 桌面端隨登入自啟時，交給 MCP 的環境裡可能還沒有 DISPLAY、XAUTHORITY：先從父程序鏈裡找（env_from_ancestors），
    再從 systemd 使用者工作階段裡補"""
    import glob
    import subprocess
    if not (os.environ.get("DISPLAY") or os.environ.get("WAYLAND_DISPLAY")):
        found = env_from_ancestors()
        if found:
            store.log(f"圖形介面的環境從父程序 {found} 那裡補上：DISPLAY={os.environ.get('DISPLAY')!r}")
    run = f"/run/user/{os.getuid()}"
    if not os.environ.get("XDG_RUNTIME_DIR") and os.path.isdir(run):
        os.environ["XDG_RUNTIME_DIR"] = run
    if not os.environ.get("DBUS_SESSION_BUS_ADDRESS") and os.path.exists(run + "/bus"):
        os.environ["DBUS_SESSION_BUS_ADDRESS"] = f"unix:path={run}/bus"
    try:
        out = subprocess.run(["systemctl", "--user", "show-environment"], capture_output=True, text=True, timeout=5).stdout
    except (OSError, subprocess.SubprocessError):
        out = ""
    for line in out.splitlines():
        k, _, v = line.partition("=")
        if k in SESSION_VARS and v and (override or not os.environ.get(k)):
            os.environ[k] = v
    if not os.environ.get("DISPLAY") and os.path.exists("/tmp/.X11-unix/X0"):
        os.environ["DISPLAY"] = ":0"
    if not os.environ.get("XAUTHORITY"):
        auth = sorted(glob.glob(run + "/.mutter-Xwaylandauth.*"), key=os.path.getmtime)
        if auth:
            os.environ["XAUTHORITY"] = auth[-1]


def ensure_compositor():
    """X11 下沒有合成器（_NET_WM_CM_S0 沒人佔）時，透明視窗透明的地方是黑的。裝了 picom 就用最樸素的引數把它拉起來：
    不讀預設配置（那份會給所有視窗加陰影、淡入淡出）、純軟體合成（虛擬機器沒有 3D 加速也穩）。
    2026-11-23 那台 Debian 13 + Openbox（外面套著 cage，工作階段指令碼是系統的、沒有給使用者留自啟動入口）就是這樣：
    跟著桌寵一起起來，重啟電腦後也不用另外設自啟。已經有合成器（GNOME 等）或 Wayland 時什麼也不做"""
    import ctypes
    import ctypes.util
    import shutil
    import subprocess
    import time
    if os.environ.get("WAYLAND_DISPLAY") or not os.environ.get("DISPLAY"):
        return

    def cm_owner():
        try:
            x = ctypes.CDLL(ctypes.util.find_library("X11") or "libX11.so.6")
            x.XOpenDisplay.restype = ctypes.c_void_p
            x.XOpenDisplay.argtypes = [ctypes.c_char_p]
            x.XInternAtom.restype = ctypes.c_ulong
            x.XInternAtom.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int]
            x.XGetSelectionOwner.restype = ctypes.c_ulong
            x.XGetSelectionOwner.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
            x.XCloseDisplay.argtypes = [ctypes.c_void_p]
            d = x.XOpenDisplay(None)
            if not d:
                return None
            owner = x.XGetSelectionOwner(d, x.XInternAtom(d, b"_NET_WM_CM_S0", 0))
            x.XCloseDisplay(d)
            return owner
        except OSError:
            return None

    if cm_owner() != 0:   # 有合成器，或者查不了（查不了就別亂動）
        return
    exe = shutil.which("picom")
    if not exe:
        store.log("沒有合成器：透明的地方會是黑的（裝 picom 後桌寵會自己把它拉起來：sudo apt install picom）")
        return
    try:
        # --no-use-damage：每次整個螢幕重畫。只畫「變了的區域」在 Xvnc（TigerVNC）上會漏畫，出現黑方塊、偶爾整個螢幕發黑
        store.reap(subprocess.Popen([exe, "--config", "/dev/null", "--backend", "xrender", "--no-use-damage", "--no-vsync",
                                     "--log-level", "warn", "--log-file", str(store.DATA / "picom.log"), "-b"],
                                    stdin=subprocess.DEVNULL,
                                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True, close_fds=True))
    except OSError as e:
        store.log("啟動 picom 失敗: " + str(e))
        return
    for _ in range(30):   # 最多等 3 秒，等它占上合成器的位置再開視窗
        time.sleep(0.1)
        if cm_owner():
            store.log("沒有合成器，已啟動 picom（不加陰影、不加淡入淡出、整個螢幕重畫）")
            return
    store.log("啟動了 picom，但 3 秒內沒接管合成（透明的地方可能還是黑的）")


def x_display_ok():
    import ctypes
    import ctypes.util
    try:
        x = ctypes.CDLL(ctypes.util.find_library("X11") or "libX11.so.6")
        x.XOpenDisplay.restype = ctypes.c_void_p
        x.XOpenDisplay.argtypes = [ctypes.c_char_p]
        x.XCloseDisplay.argtypes = [ctypes.c_void_p]
        d = x.XOpenDisplay(None)
        if d:
            x.XCloseDisplay(d)
            return True
    except OSError:
        pass
    return False


def wait_for_display(seconds=30):
    """連得上 XWayland 才開視窗；剛登入時可能還沒好，等一會兒再試"""
    import time
    deadline = time.monotonic() + seconds
    attempt = 0
    while True:
        fill_session_env(override=attempt > 0)
        if x_display_ok():
            if attempt:
                store.log(f"等了 {attempt} 次才連上圖形介面（DISPLAY={os.environ.get('DISPLAY')}）")
            return True
        attempt += 1
        if time.monotonic() > deadline:
            return False
        time.sleep(2)


def choose_identity():
    """直接開啟（按兩下、Claude 叫出來）的這一隻用哪個編號：已經有負責人在跑（或馬上要有）就請它叫大家出來，返回 None；
    不然搶負責人鎖，用名單上第一個沒在跑的編號（名單是空的就從 main 開始），返回 (編號, 負責人鎖)"""
    from claudia import pethub
    for _ in range(25):   # 最多等約 5 秒：正在換負責人時鎖會空一下
        if pethub.send_cli("show"):
            return None
        fd = claude.take_lock("leader")
        if fd is not None:
            pethub.clear_stopping()   # 開啟了：「全部退出」的記號作廢
            ids = store.roster()
            free = [i for i in ids if not claude.pet_running(i)]
            if free or not ids:
                pid = free[0] if free else store.free_pet_id(lambda i: i not in ids)
                if pid not in ids:
                    store.save_roster(ids + [pid])
                return pid, fd
            os.close(fd)   # 名單上的幾隻都在跑、只是在換負責人：等新負責人
        time.sleep(0.2)
    store.log("等不到負責人，這次不開啟")
    return None


def main(args):
    if "--ensure" in args or "--mcp" in args:
        # 這兩個會把桌寵拉起來（子程序繼承這裡的環境）：先補好圖形介面的變數。等桌寵自己再補時，
        # MCP 程序往往已經退了、父程序鏈斷了，就找不到了
        fill_session_env()
    if "--ensure" in args:
        store.log("--ensure：" + claude.ensure())
        return 0
    if "--mcp" in args:
        claude.mcp_serve()
        return 0
    for flag, install in (("--connect", True), ("--disconnect", False)):
        if flag not in args:
            continue
        what = arg_after(args, flag) or "all"
        store.DATA.mkdir(parents=True, exist_ok=True)
        code = 0
        targets = ["plugin", "mcp"] + (["gnome"] if claude.gnome_session() else []) if what == "all" else [what]
        for t in targets:
            try:
                if t == "plugin":
                    msg = claude.set_plugin(install)
                elif t == "mcp":
                    msg = claude.set_mcp(install)
                elif t == "gnome":
                    msg = claude.set_gnome_extension(install)
                else:
                    raise ValueError("不認識：" + t)
            except Exception as e:
                code = 1
                msg = "沒有完成：" + str(e)
            store.log(f"{flag} {t}：{msg}".replace("\n", " "))
            print(f"[{t}] {msg}")
        return code
    for flag in ("--toggle", "--show", "--quit"):
        if flag in args:
            from claudia import pethub
            if pethub.send_cli(flag[2:]):   # 交給負責人（誰是負責人見 pethub.py）
                return 0
            if flag != "--show":
                print(store.APP_NAME + " 沒在執行", file=sys.stderr)
                return 1
            break   # --show 而她沒開：照常開啟

    # 每隻平級（2026-11-27）：--pet <編號> 是負責人叫出來的那幾只；直接開啟的那一隻當負責人（見 choose_identity）
    first_mode, leader = None, None
    if "--pet" in args:
        pid = arg_after(args, "--pet")
        if not store.valid_pet_id(pid):
            return 2
        store.pet_id = pid
        if "--mode" in args and arg_after(args, "--mode") in ("desktop", "claude"):
            first_mode = arg_after(args, "--mode")
        if "--join" in args:
            store.join_token = arg_after(args, "--join")
    else:
        picked = choose_identity()
        if picked is None:
            return 0
        store.pet_id, leader = picked

    lock = claude.take_lock(store.pet_id)
    if lock is None:   # 這一隻已經在跑
        if leader is not None:
            os.close(leader)
        return 0

    os.environ.setdefault("GDK_BACKEND", "x11")   # Wayland 下普通視窗擺不了位置、置不了頂：走 XWayland
    os.environ.setdefault("QT_QPA_PLATFORM", "xcb")   # Qt 也一樣走 XWayland（X11 外形、override-redirect 都靠它）
    # 視窗座標、X11 外形、物理都按 X 伺服器的螢幕畫素算：關掉 Qt 自己的高解析度螢幕縮放，人物大小由「人物大小」設定和網頁縮放管
    os.environ["QT_ENABLE_HIGHDPI_SCALING"] = "0"
    os.environ.setdefault("QT_SCALE_FACTOR", "1")
    if not wait_for_display():
        store.log(f"打不開圖形介面：DISPLAY={os.environ.get('DISPLAY')!r}，XAUTHORITY={os.environ.get('XAUTHORITY')!r}")
        print(store.APP_NAME + "：打不開圖形介面", file=sys.stderr)
        return 1
    ensure_compositor()   # 沒有合成器時透明處是黑的：開視窗前先拉起 picom（裝了的話）
    if not os.environ.get("CLAUDIA_DEBUG"):
        # WebKit、EGL、系統匣庫的警告（虛擬機器裡沒有 3D 加速時一大串）不往終端刷：寫進 ~/.claudia/stderr.log
        try:
            store.DATA.mkdir(parents=True, exist_ok=True)
            err = store.DATA / "stderr.log"
            if err.exists() and err.stat().st_size > 1_000_000:
                err.unlink()
            fd = os.open(err, os.O_WRONLY | os.O_CREAT | os.O_APPEND, 0o600)
            os.dup2(fd, 2)
            os.close(fd)
        except OSError:
            pass
    import gi
    from gi.repository import GLib
    from PySide6.QtWidgets import QApplication

    from claudia import system, web
    from claudia.pet import Pet

    store.pet_dir().mkdir(parents=True, exist_ok=True)
    if leader is not None:
        try:
            claude.USER_QUIT_FLAG.unlink()   # 開啟了：恢復跟著 Claude 出現
        except OSError:
            pass
    store.log(f"啟動 {store.version()}，{os.uname().sysname} {os.uname().release}，"
              f"工作階段 {os.environ.get('XDG_SESSION_TYPE', '?')}，Qt {os.environ.get('QT_QPA_PLATFORM')}")
    fresh = leader is not None and not (store.DATA / "settings.json").exists()
    store.load_settings()
    store.load_app()   # 所有桌寵共用的設定；第一次從原來第一隻的設定裡搬過來
    if first_mode and "mode" not in store.settings:
        store.settings["mode"] = first_mode
        store.save_settings()
    if leader is not None and not store.has_run_mode():
        choose_run_mode(fresh, claude.BY_CLAUDE_ARG in args)

    web.register_scheme()   # claudia:// 要在 QApplication 之前註冊
    app = QApplication(sys.argv[:1])
    app.setApplicationName(store.APP_NAME)
    app.setDesktopFileName(store.APP_NAME)
    app.setQuitOnLastWindowClosed(False)   # 關掉設定視窗不能把桌寵也帶走
    app.setStyleSheet(MENU_QSS)

    pet = Pet()
    pet.leader_lock = leader
    pet.start()
    srv = system.serve(claude.socket_path(store.pet_id), pet.on_command)
    # 註冊退出訊號的函式各版本叫法不一樣：新的 GLib 在 GLibUnix 裡叫 signal_add；Debian 13（GLib 2.84、PyGObject 3.50）
    # 有 GLibUnix 卻只有 signal_add_full，老的 GLib.unix_signal_add 還在（2026-11-23：以前只接 ValueError / ImportError，
    # 這裡拋 AttributeError，一啟動就崩）。按順序找第一個有的
    signal_add = None
    try:
        gi.require_version("GLibUnix", "2.0")
        from gi.repository import GLibUnix
        signal_add = getattr(GLibUnix, "signal_add", None)
    except (ValueError, ImportError):
        GLibUnix = None
    signal_add = signal_add or getattr(GLib, "unix_signal_add", None) or getattr(GLibUnix, "signal_add_full", None)
    for sig in (2, 15):   # SIGINT、SIGTERM：好好退出
        signal_add(GLib.PRIORITY_DEFAULT, sig, lambda *_: (pet.quit(), False)[1])
    if leader is not None:
        for pid in store.roster():   # 把名單上別的幾隻也叫出來
            if pid != store.pet_id and not claude.pet_running(pid):
                GLib.timeout_add(1500, lambda p=pid: (Pet.launch_pet(p), False)[1])
    app.exec()
    store.flush_settings()   # 還沒寫進檔案的大小、位置（save_settings_soon）
    pet.hub.close()
    srv.close()
    pid_file = store.STATE / "pet.pid"
    mine = store.read_text(pid_file) == str(os.getpid())
    for f in (claude.socket_path(store.pet_id), pid_file if mine else None):
        if f:
            try:
                f.unlink()
            except OSError:
                pass
    store.log("退出")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
