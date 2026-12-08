"""桌寵本體（對應 Windows 版 app/src/Pet*.cs）：透明、不搶焦點的 Qt 視窗承載 web/index.html。

和 Windows 版的分工一樣：網頁負責畫、動作、物理公式（pet-motion.js / dsh-physics.js）；外殼只管
視窗擺在哪、滑鼠、讀 Claude Code 外掛寫的狀態檔案、選單、設定、通知、多開。

視窗座標一律按 X 伺服器的螢幕畫素（XWayland 下也是；Qt 的高解析度螢幕縮放在 main.py 裡關掉了，Qt 的座標和它一致），網頁裡的物理也按這一套算。
2026-11-27 介面層從 GTK + WebKitGTK 換成 Qt（PySide6）+ Qt WebEngine：Qt 在 Linux 上跑在 GLib 的事件迴圈上，
定時器（GLib.timeout_add）、D-Bus（GNOME 擴充功能、鎖定螢幕）照舊。
「待在 Claude 視窗裡」：Wayland 下桌寵看不到 Claude 的視窗，靠 GNOME Shell 擴充功能報來位置（claude_window.py）。
擴充功能沒裝 / 沒啟用時一律待在桌面上。
"""
import math
import os
import time
from pathlib import Path

from gi.repository import GLib  # noqa: E402
from PySide6.QtCore import QPoint, Qt  # noqa: E402
from PySide6.QtGui import QAction, QCursor, QGuiApplication  # noqa: E402
from PySide6.QtWidgets import QApplication, QMenu, QMessageBox, QWidget  # noqa: E402

from . import actions, claude, pethub, store, system, update, web, xshape, xwin  # noqa: E402
from .claude_window import ClaudeWindowWatch  # noqa: E402
from .notices import TaskNoticePolicy, legacy_notice, pending_notices  # noqa: E402

BASE_W, BASE_H = 380, 362   # 380：派任務裡左邊的小人跑到最遠時 330 還會被切掉（2026-11-26）；之前 260 → 330 是為了派任務的小布偶（2026-11-24）
STAGGER_X = 190
HOME_OFF_RIGHT = 40
DEFAULT_OFF_BOTTOM = 100   # 待在 Claude 視窗裡：預設離 Claude 視窗右下角多遠（同 Windows 版）
WALK_MIN_ROOM = 24

PHYSICS_RANGES = store.physics_ranges()   # 編號 → {min, max, default, step}，三端共用 web/physics.json


def num(v):
    return repr(float(v)) if isinstance(v, float) else str(v)


def _clamp(v, lo, hi):
    return max(lo, min(v, hi))


def _ms():
    return GLib.get_monotonic_time() / 1000.0


def _screen_at(x, y):
    """(x, y) 所在的顯示器；不在任何顯示器上就用主顯示器"""
    return QGuiApplication.screenAt(QPoint(int(x), int(y))) or QGuiApplication.primaryScreen()


def _workarea(screen):
    g = screen.availableGeometry()
    return g.x(), g.y(), g.width(), g.height()


class _HitLayer(QWidget):
    """蓋在網頁上的透明接滑鼠層：拖曳 / 按一下 / 右鍵由外殼處理，網頁只負責畫。
    視窗只在桌寵本體、氣泡、名牌、額度上收滑鼠（X11 輸入外形，見 apply_input_shape），別處點選直接落到後面的視窗"""

    def __init__(self, pet, parent):
        super().__init__(parent)
        self.pet = pet
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground)
        self.setMouseTracking(False)

    def mousePressEvent(self, e):
        g = e.globalPosition()
        self.pet.on_press(e.button(), g.x(), g.y())

    def mouseMoveEvent(self, e):
        g = e.globalPosition()
        self.pet.on_motion(g.x(), g.y())

    def mouseReleaseEvent(self, e):
        p = e.position()
        self.pet.on_release(e.button(), p.x(), p.y())

    def contextMenuEvent(self, e):
        e.accept()   # 右鍵選單在鬆開時自己彈（on_release）


class Pet:
    def __init__(self):
        self.window = None
        self.view = None
        self.ready = False
        self.current = "claude"
        self.characters = []
        self.manifest_json = "{}"
        self.stamps = {}
        self.session_book = pethub.SessionBook()   # 各個工作階段最近的狀態（負責人自己掃的、別的幾隻收到的都記在這），網頁重新載入時重放
        self.leader_stamps = {}   # 負責人掃工作階段 / 通知檔案用的，和網頁那份分開：網頁重新載入不用整份重掃、重發給大家
        self.page_w, self.page_h, self.page_foot = BASE_W, BASE_H, 62.0
        self.shown_foot = 0.0
        self.shown_scale = 0.0
        self.x = self.y = 0
        self.w, self.h = BASE_W, BASE_H
        self.hit_rects = None
        self.applied_hit = None
        self.concealed = self.session_locked = self.user_hidden = False
        self.shown = False
        self.desktop_mode = True
        self.was_standalone = False
        self.claude_pids = set()
        self.claude_watch = None
        self.last_claude = None      # 上次按哪個 Claude 視窗範圍擺的：變了就按離右下角多遠重新擺
        self.off_right, self.off_bottom = 0, DEFAULT_OFF_BOTTOM
        self.vis_applied = False
        self.claude_seen_at = None
        self.claude_window_seen = False   # 這次執行裡 GNOME 擴充功能找到過 Claude 視窗沒有（找到過又沒了 = 收進系統匣）
        self.follow_since = time.monotonic()
        self.top_at = 0.0
        self.state_cleaned_at = 0.0
        self.yielding = False   # 桌面模式「全螢幕時讓開」：她這個螢幕上前景視窗全螢幕，先藏起來（見 update_yield）
        # 拖曳 / 飛行
        self.pressed = self.dragging = self.flying = False
        self.down = (0, 0)
        self.motion_id = 0
        self.drag_t0 = 0.0
        self.last_held = (0, 0, 0.0)   # 拖曳中最後一次看到左鍵還按著時：滑鼠在哪、什麼時候（_ms），鬆手按它算
        self.drag_timer = None
        self.last_bounds = None
        self.last_pos = None
        # 走路
        self.walking = False
        self.walk = None
        self.walk_timer = None
        # 其他
        self.menu = None
        self.settings_window = None
        self.tray = None
        self.notices = TaskNoticePolicy(time.time())
        self.hotkey_failed = False
        self.leaving = False
        self.hub = None
        self.is_leader = False   # 拿著負責人鎖（系統匣、快速鍵、通知、名單都歸它管，見 pethub.py）
        self.leader_since = 0.0
        self.update_checked_at = 0.0   # 檢查更新：上次問的時間（秒），當上負責人時從 update.json 讀
        self.update_checking = False
        self.update_to_say = None      # 有新版本、還沒說：等她露著臉、網頁好了再說
        self.leader_lock = None  # main.py 啟動時搶到了就交進來；接手時自己搶
        self.crashes = []
        self.scale_timer = None
        self.js_errors = self.image_errors = 0

    # ================= 啟動 =================
    def start(self):
        if self.leader_lock is not None:   # 啟動時就是負責人：素材由它同步
            store.sync_resources()
        self.was_standalone = store.standalone()
        self.load_follow_offsets()
        self.claude_watch = ClaudeWindowWatch(self.on_claude_window)
        self.desktop_mode = self.want_desktop()
        c = store.settings.get("character")
        self.current = c if isinstance(c, str) else "claude"
        store.log(f"執行方式：{'獨立執行' if self.was_standalone else '跟著 Claude'}，"
                  f"{'待在桌面上' if self.desktop_mode else '待在 Claude 視窗裡'}"
                  f"（GNOME 擴充功能{'在' if self.claude_watch.available else '不在'}）")

        # 不歸視窗管理器管的視窗（X11 override-redirect，Qt 的 X11BypassWindowManagerHint）：GNOME 會把普通視窗推回螢幕裡
        # （頭頂的透明區伸不出螢幕頂，碰邊判定就不對），挪視窗也要先經過它、拖起來慢半拍。這種視窗自己定位置、挪了馬上生效，
        # 天然在最上層、不進工作列
        w = self.window = QWidget()
        w.setWindowTitle(store.APP_NAME)
        w.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.X11BypassWindowManagerHint
                         | Qt.WindowType.WindowStaysOnTopHint | Qt.WindowType.Tool | Qt.WindowType.WindowDoesNotAcceptFocus)
        w.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground)
        w.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating)
        w.setAttribute(Qt.WidgetAttribute.WA_X11DoNotAcceptFocus)
        self.w, self.h = round(BASE_W * self.scale()), round(BASE_H * self.scale())
        w.setFixedSize(self.w, self.h)

        self.view = web.create(self.on_web_message, transparent=True)
        self.view.setParent(w)
        self.view.set_zoom_level(self.scale())
        self.hit = _HitLayer(self, w)
        self.layout_children()
        self.view.on_started = self.on_load_started
        self.view.on_loaded = self.on_load
        self.view.on_crash = self.on_web_crash

        # 先「隱形」開啟：視窗就在該在的位置，但外形（SHAPE）是空的，螢幕上看不見；人物畫好了再恢復外形。
        # 網頁畫出人物之前，視窗裡是空的，直接顯示會看到名牌先出來、圖片的佔位框（2026-11-17 使用者說開啟時看到方框閃）。
        # 不挪到螢幕外再挪回來：挪回來的頭幾幀網頁還沒重畫，同樣會閃。藏起來也是把外形設成空（不靠不透明度：
        # 不歸視窗管理器管的視窗，GNOME 不一定認它的不透明度）
        self.revealed = False
        self.place_home(initial=True)
        w.winId()   # 先建好 X 視窗，對映到螢幕之前就設好外形：一齣現就是隱形的
        self.on_realize()
        w.move(self.x, self.y)
        w.show()
        self.apply_input_shape(force_empty=True)
        store.log(f"視窗 0x{self.xid():x}")
        self.view.load_uri(store.page_url("index.html"))

        if self.leader_lock is not None:
            self.become_leader()
        else:
            self.hub = pethub.HubClient(self)
            self.hub.start()   # 回呼都在主迴圈開始後才來
        system.watch_lock(self.on_lock)
        GLib.timeout_add(300, self._guard(self.poll))
        GLib.timeout_add(1000, self._guard(self.tick))

    @staticmethod
    def _guard(fn):
        def run():
            try:
                fn()
            except Exception as e:
                import traceback
                store.log("定時任務出錯: " + "".join(traceback.format_exception(e))[-1500:])
            return True
        return run

    # ================= 網頁 =================
    def js(self, code):
        web.run_js(self.view, code)

    def layout_children(self):
        """網頁和接滑鼠層都鋪滿視窗（視窗改大小後再調一次）"""
        self.view.setGeometry(0, 0, self.w, self.h)
        self.hit.setGeometry(0, 0, self.w, self.h)
        self.hit.raise_()

    def on_load_started(self):
        if os.environ.get("CLAUDIA_DEBUG"):
            store.log("load started")
        self.stop_motion()
        self.ready = False
        self.hit_rects = None

    def on_load(self, ok=True):
        if os.environ.get("CLAUDIA_DEBUG"):
            store.log(f"load finished ok={ok}")
        if not ok:
            store.log("網頁沒載入成功")
        self.load_characters()
        self.js(f"init({self.manifest_json}); setCharacter({store.dumps(self.current)}, true); "
                f"setAuraMode({store.dumps(self.aura_mode())}); setShowName({'true' if self.show_name() else 'false'}); "
                f"setFootPanel({'true' if self.foot_panel() else 'false'}); "
                f"setQuotaStyle({store.dumps(self.quota_style())}); "
                f"setBehavior({store.dumps(self.behavior_state())})")
        last = store.settings.get("lastVersion")
        if not isinstance(store.settings.get("whatsNewSeen"), str):
            store.settings["whatsNewSeen"] = last or store.version()
            store.save_settings()
        if last != store.version():
            store.settings["lastVersion"] = store.version()
            store.save_settings()
        self.ready = True
        self.update_hit_rects()
        self.update_page_hidden()
        self.apply_sizes(anchor="corner")
        self.stamps.clear()
        self.poll()
        if len(self.session_book):   # 網頁重新載入了：工作階段狀態重放一遍
            self.js(f"setSessionStates('claude', {store.dumps(self.session_book.values())})")
        GLib.timeout_add(3000, self.reveal)

    def on_web_crash(self, reason):
        store.log(f"網頁程序退出：{reason}")
        now = time.monotonic()
        self.crashes = [t for t in self.crashes if now - t < 600]
        if len(self.crashes) >= 3:
            store.log("10 分鐘內崩潰太多次，不再自動恢復")
            return
        self.crashes.append(now)
        self.ready = False
        self.view.reload()

    # 人物畫出來了沒有：當前立繪（或動畫畫布）有內容，換裝的淡入也結束了。名牌、額度先畫好，人物晚零點幾秒才淡入，
    # 先露出來會看到一個沒有人的名牌（2026-11-17）
    DRAWN_JS = ("(() => { const s = document.getElementById('stage'); if (!s || s.classList.contains('swap')) return false;"
                " const i = document.querySelector('#body img.on'); const c = document.querySelector('html.sheet-on canvas.sheet');"
                " return !!(c || i && i.complete && i.naturalWidth > 0); })()")

    def reveal_when_drawn(self):
        if self.revealed:
            return False

        def got(v):
            if v is True:
                GLib.timeout_add(80, self.reveal)   # 再等幾幀，讓淡入開個頭
            else:
                GLib.timeout_add(100, self.reveal_when_drawn)
        web.eval_js(self.view, self.DRAWN_JS, got)
        return False

    def xid(self):
        return int(self.window.winId()) if self.window is not None else 0

    def on_realize(self, *_):
        xshape.set_visible(self.xid(), False)   # 對映到螢幕之前就設好：一齣現就是隱形的
        self.apply_input_shape(force_empty=True)

    def reveal(self):
        if self.revealed or self.window is None:
            return False
        self.revealed = True
        self.apply_visibility()
        return False

    def on_screen(self):
        """現在該不該看得見：畫好了、沒被藏起來（快速鍵 / 選單），在 Claude 視窗裡時 Claude 也看得見、她沒被別的視窗蓋住，
        桌面模式下沒在給全螢幕視窗讓路"""
        return self.revealed and not self.concealed and self.shown and not self.yielding

    def apply_visibility(self):
        vis = self.on_screen()
        if vis == self.vis_applied or self.window is None:
            return
        self.vis_applied = vis
        if not vis:
            self.close_menu()
        xshape.set_visible(self.xid(), vis)
        self.applied_hit = None
        self.apply_input_shape(force_empty=not vis)
        if vis:
            self.top_at = 0
            self.keep_on_top()
            self.update_hit_rects()
        self.update_page_hidden()

    def set_shown(self, v):
        if self.shown == v:
            return
        self.shown = v
        self.apply_visibility()

    def on_web_message(self, m):
        if "hitRects" in m:
            if isinstance(m["hitRects"], list):
                self.hit_rects = m["hitRects"]
                self.update_hit_rects()
                if not self.revealed and not getattr(self, "reveal_polling", False):
                    self.reveal_polling = True
                    GLib.timeout_add(100, self.reveal_when_drawn)
            return
        if isinstance(m.get("motion"), dict):
            self.accept_motion(m["motion"])
            return
        if "walk" in m:
            self.handle_walk(m["walk"] if isinstance(m["walk"], dict) else None)
            return
        if "jsError" in m:
            if self.js_errors < 20:
                self.js_errors += 1
                store.log("網頁指令碼出錯: " + str(m["jsError"]))
            return
        if "videoError" in m:   # 網頁重讀 / 改播待機，見 sheet-player.js 的 videoTrouble
            self.video_errors = getattr(self, "video_errors", 0) + 1
            if self.video_errors <= 30:
                store.log("影片出錯: " + str(m["videoError"]))
            return
        if "imageError" in m and self.image_errors < 5:
            self.image_errors += 1
            store.log("立繪載入失敗: " + str(m["imageError"]))

    def load_characters(self):
        """掃一遍角色目錄（素材、character.json），整份交給網頁的清單也跟著換"""
        self.manifest = store.manifest()
        self.apply_manifest()

    def apply_manifest(self):
        m = self.manifest
        self.manifest_json = store.dumps(m)
        self.characters = [(k, (v or {}).get("name") or k) for k, v in m["characters"].items()]
        if not any(c[0] == self.current for c in self.characters):
            self.current = self.characters[0][0] if self.characters else "claude"

    def refresh_character_name(self, cid):
        """改了名字：只換清單裡這一個名字，不重掃素材（2026-11-27）"""
        info = (getattr(self, "manifest", None) or {}).get("characters", {}).get(cid)
        if not isinstance(info, dict):
            self.load_characters()
            return
        custom = store.names().get(cid)
        info["name"] = custom.strip() if isinstance(custom, str) and custom.strip() else info.get("defaultName") or cid
        self.apply_manifest()

    # ================= 讀 Claude Code 外掛寫的狀態 =================
    def poll(self):
        self.leader_tick()   # 負責人的活不看自己的網頁好沒好：別的幾隻的卡片不能跟著停更（2026-11-27 Codex 複審）
        if not self.ready:
            return
        cid = "claude"
        cutoff = time.time() - 600
        for kind in ("state", "quota", "sessions"):
            f = store.STATE / f"{cid}-{kind}.json"
            result = store.changed_state(
                f, self.stamps, max_bytes=1_000_000, not_before=cutoff if kind == "state" else None,
            )
            if result is None:
                continue
            value, modified = result
            data = store.dumps(value)
            if kind == "sessions":
                self.js(f"setSessions({store.dumps(cid)}, {data})")
            elif kind == "state":
                notice = legacy_notice(value)
                if notice:
                    self.task_notice(*notice)
                self.js(f"applyCharState({store.dumps(cid)}, {data})")
            else:
                self.js(f"setQuota({store.dumps(cid)}, {data}, {int(modified)})")

    # ================= 負責人的活 =================
    # 系統裡只能有一份的事都在這一段（2026-11-27 收攏：原來散在 poll / tick / 好幾個函式裡各自判斷 is_leader）：
    # become_leader 一次開齊（協調中心、系統匣、快速鍵），give_up_leading 一次關掉；每 0.3 秒的活都從 leader_tick 進
    # （掃工作階段發給大家、彈任務通知、每小時清舊狀態檔案），不看自己的網頁好沒好。別的地方只剩幾處看 is_leader：
    # 快速鍵註冊、通知和系統匣重新整理（系統匣在負責人這兒）、設定頁顯示快速鍵佔用
    def become_leader(self):
        """當負責人：開協調中心、系統匣、隱藏快速鍵（每 0.3 秒的活見 leader_tick）"""
        self.is_leader = True
        store.log("當負責人")
        self.leader_since = time.time()
        checked = update.load().get("checkedAt")
        self.update_checked_at = checked if isinstance(checked, (int, float)) else 0
        try:
            store.STATE.mkdir(parents=True, exist_ok=True)
            (store.STATE / "pet.pid").write_text(str(os.getpid()))
        except OSError:
            pass
        if self.hub:
            self.hub.close()
        self.hub = pethub.HubServer(self, sessions=self.session_book)
        self.hub.start()
        self.tray = system.make_tray(self.build_tray_menu, self.show_again)
        self.register_hotkey(startup=True)
        self.push_settings()

    def give_up_leading(self):
        """不當負責人了（要走了）：馬上放開鎖、關掉系統匣，下一任才能立刻接手"""
        if not self.is_leader:
            return
        self.is_leader = False
        if self.tray:
            self.tray.remove()
            self.tray = None
        if self.hub:
            self.hub.close()
        if self.leader_lock is not None:
            try:
                os.close(self.leader_lock)
            except OSError:
                pass
            self.leader_lock = None

    def hub_try_lead(self):
        fd = claude.take_lock("leader")
        if fd is None:
            return False
        self.leader_lock = fd
        self.become_leader()
        self.hub.adopt()   # 崩潰的上一任、沒在跑的幾隻叫回來
        return True

    def leader_tick(self):
        if not self.is_leader:
            return
        self.scan_sessions()
        for notice in pending_notices(self.leader_stamps):
            self.task_notice(*notice)
        self.clean_stale_state()
        self.update_tick()

    # ---- 檢查更新（規則見 update.py）：負責人一天最多問一次 GitHub，有新版本讓她說一次 ----
    def update_tick(self):
        if not update.ENABLED:   # 先關掉（見 update.ENABLED）
            return
        if self.update_to_say and self.ready and not self.concealed and not self.user_hidden:
            v, self.update_to_say = self.update_to_say, None
            self.js(f"say({store.dumps(f'有新版本 {v} 啦，去設定「關於」裡看看～')})")
            d = update.load()
            d["notified"] = v   # 同一個版本只說一次
            update.save(d)
        if self.update_checking or not store.app_on("checkUpdates"):
            return
        if time.time() - self.leader_since < update.FIRST_DELAY_S:   # 剛啟動先不搶網路
            return
        if time.time() - self.update_checked_at < update.INTERVAL_S:
            return
        self.check_update_now()

    def check_update_now(self):
        """現在問一次（到點了、或者設定裡點了「現在檢查」）。在背景執行緒問，問完回主執行緒記下結果"""
        if self.update_checking or not update.ENABLED:
            return
        self.update_checking = True
        self.update_checked_at = time.time()   # 沒問成也算問過：一天後再試，不每 0.3 秒重試
        self.push_settings()
        update.fetch(lambda release, error: GLib.idle_add(lambda: (self.update_done(release, error), False)[1]))

    def update_done(self, release, error):
        self.update_checking = False
        d = update.load()
        d["checkedAt"] = self.update_checked_at
        if release:
            v, url = release
            d.update(latest=v, url=url)
            d.pop("error", None)
            is_new = update.newer(v, store.version())
            store.log(f"有新版本 {v}（現在 {store.version()}）" if is_new else f"檢查更新：已是最新（{v}）")
            if is_new and d.get("notified") != v:
                self.update_to_say = v
        else:
            d["error"] = error
            store.log("檢查更新沒成：" + str(error))
        update.save(d)
        if isinstance(self.hub, pethub.HubServer):
            self.hub.tell_app_changed()   # 別的幾隻的設定頁也跟著顯示
        self.push_settings()

    def hub_check_update(self):
        if self.is_leader:
            self.check_update_now()

    def scan_sessions(self):
        """各個 Claude Code 工作階段的狀態：只有負責人掃目錄，掃到的變化自己用、經 pethub 發給大家"""
        cutoff = time.time() - pethub.SessionBook.KEEP_S
        changed = []
        for f in store.STATE.glob("claude-session-*.json"):
            result = store.changed_state(f, self.leader_stamps, max_bytes=65536, not_before=cutoff)
            if result:
                changed.append(result[0])
        # 記進 session_book（協調中心拿的是同一份）、發給大家，再交給自己的網頁
        self.show_sessions(self.hub.share_sessions(changed))

    def receive_sessions(self, states):
        """負責人發來的工作階段狀態：記下來，網頁好了就交給它。壞記錄只跳過那一條"""
        self.show_sessions(self.session_book.merge(states))

    def show_sessions(self, good):
        if good and self.ready:
            self.js(f"setSessionStates('claude', {store.dumps(good)})")

    def clean_stale_state(self):
        """外掛每個工作階段寫一個 claude-session-<sid>.json、一個 claude-notify-<sid>.json，自己從不刪。這兩種只認最近 10 分鐘 / 2 分鐘的，
        超過一天的由負責人刪掉（當上負責人時一次、之後每小時一次；幾隻一起刪會搶）。Windows 版見 Pet.Leader.cs 的 CleanStaleState"""
        now = time.time()
        if now - self.state_cleaned_at < 3600:
            return
        self.state_cleaned_at = now
        n = 0
        for pattern in ("claude-session-*.json", "claude-notify-*.json"):
            for f in store.STATE.glob(pattern):
                try:
                    if now - f.stat().st_mtime > 86400:
                        f.unlink()
                        n += 1
                except OSError:
                    pass
        if n:
            store.log(f"清掉 {n} 個一天前的工作階段狀態檔案")

    # ---- 任務通知（只從第一隻彈） ----
    def task_notice(self, nid, kind, ts):
        if not self.is_leader:
            return
        enabled = store.app_on("notifyWaiting" if kind == "waiting" else "notifyResults")
        window_state = self.claude_watch.state if self.claude_watch and self.claude_watch.available else None
        foreground = bool(window_state and window_state.get("focused") is True)
        if not self.notices.accept(nid, kind, ts, time.time(), enabled, foreground, store.app_on("notifyBackgroundOnly")):
            return
        title = {"waiting": "Claude 需要你確認", "error": "Claude 任務出錯"}.get(kind, "Claude 任務已完成")
        text = {"waiting": "有授權申請或問題等待你處理，回到 Claude 看一下吧。",
                "error": "這一輪未能正常完成，請回到 Claude 檢視。"}.get(kind, "這一輪工作已結束，可以回到 Claude 檢視結果。")
        system.notify(title, text, warn=kind == "error")

    # ================= 每秒一次 =================
    def tick(self):
        if self.leaving:
            return
        self.check_run_mode()
        self.claude_pids = claude.claude_app_pids()
        now = time.monotonic()
        if self.claude_pids:
            self.claude_seen_at = now
        elif not store.standalone():
            # 開著時看不到 Claude 了：等 2 秒確認是真的關了，再退出；從一開始就沒看到 Claude，等 30 秒
            never = self.claude_seen_at is None
            if now - (self.follow_since if never else self.claude_seen_at) > (30 if never else 2):
                store.log(("沒找到 Claude 桌面端，" if never else "Claude 關了，") + store.APP_NAME + (" 退出" if never else " 跟著退出"))
                self.quit()
                return
        self.follow_place()
        self.update_yield()

    def claude_found(self):
        st = self.claude_watch.state if self.claude_watch else None
        return bool(st and st.get("found"))

    def want_desktop(self):
        """該待在哪：選了桌面就桌面；沒有 GNOME 擴充功能只能待在桌面。最小化不算沒找到：最小化時她跟著藏起來。
        擴充功能找不到 Claude 視窗時分兩種（不改存著的設定）：
        - 這次執行裡找到過、後來沒了：Claude 點 × 收進了系統匣。照 Windows 版（Pet.Follow.cs 的 WantDesktop）：
          獨立執行才去桌面；跟著 Claude 時跟著藏起來，Claude 視窗出來再露面（2026-11-22 使用者說點 × 後桌面上多出一隻）。
        - 從啟動起一次都沒找到：可能是擴充功能認不出這個 Claude，先待在桌面上，免得整隻看不見。"""
        if not (self.claude_watch and self.claude_watch.available):
            return True
        if self.on_desktop():
            return True
        if self.claude_found():
            self.claude_window_seen = True
            return False
        return store.standalone() or not self.claude_window_seen

    def check_area(self):
        desk = self.want_desktop()
        if desk != self.desktop_mode:
            self.switch_area(desk)

    def check_run_mode(self):
        s = store.standalone()
        if s != self.was_standalone:
            self.was_standalone = s
            if not s:
                self.follow_since = time.monotonic()
                self.claude_seen_at = None
            store.log("執行方式：" + ("獨立執行" if s else "跟著 Claude"))
            self.push_settings()
        self.check_area()

    def on_claude_window(self, watch):
        """擴充功能報來新狀態（Claude 視窗挪了、改大小、最小化、換工作區、被蓋住，或者擴展出現 / 消失了）"""
        was = getattr(self, "ext_seen", None)
        if was != watch.available:
            self.ext_seen = watch.available
            self.push_settings()
        self.check_area()
        self.follow_place()
        self.update_yield()

    def switch_area(self, desktop):
        """真正換地方（不改設定）：改了「待在哪」、擴展出現 / 消失、獨立執行時 Claude 開了 / 關了"""
        if self.window is None:
            self.desktop_mode = desktop
            return
        self.stop_walk(None)
        self.stop_motion(False)
        self.desktop_mode = desktop
        self.last_claude = None
        store.log("換到" + ("桌面上" if desktop else " Claude 視窗裡"))
        if desktop:
            self.place_on_desktop()
            self.set_shown(True)
        else:
            self.shown = False   # 下面按 Claude 視窗重新擺，擺好了才露出來
            self.apply_visibility()
            self.follow_place()

    def place_home(self, initial=False):
        if self.desktop_mode:
            self.place_on_desktop(initial=initial)
        else:
            self.shown = False
            self.follow_place(initial=initial)

    # ================= 跟著 Claude 視窗 =================
    # 照 Windows 版（Pet.Follow.cs）：位置按「離 Claude 視窗右下角多遠」記；Claude 視窗挪動、改大小，她跟著走；
    # 拖到視窗外鬆手會被推回來。Claude 最小化、不在當前工作區、或者她站的地方被別的視窗蓋住時藏起來
    def load_follow_offsets(self):
        self.off_right, self.off_bottom = self.home_off_right(), DEFAULT_OFF_BOTTOM
        f = store.settings.get("follow")
        if isinstance(f, dict):
            try:
                self.off_right = int(f.get("right", self.off_right))
                self.off_bottom = int(f.get("bottom", self.off_bottom))
            except (TypeError, ValueError):
                pass

    def claude_rect(self):
        """Claude 主視窗看得見時它的範圍 (left, top, right, bottom)，看不見（沒開、最小化、在別的工作區）返回 None"""
        st = self.claude_watch.state if self.claude_watch else None
        if not st or not st.get("found") or not st.get("visible"):
            return None
        try:
            x, y, w, h = (int(v) for v in st["rect"])
        except (KeyError, TypeError, ValueError):
            return None
        return (x, y, x + w, y + h) if w > 0 and h > 0 else None

    def body_rect(self):
        """人物本體在螢幕上的範圍（能點到的區域裡最大的那塊）"""
        best = None
        for r in self.hit_rects or []:
            if isinstance(r, list) and len(r) == 4 and all(isinstance(v, (int, float)) for v in r):
                if best is None or r[2] * r[3] > best[2] * best[3]:
                    best = r
        if best is None:
            return self.x, self.y, self.x + self.w, self.y + self.h
        z = self.zoom()
        return (self.x + best[0] * z, self.y + best[1] * z, self.x + (best[0] + best[2]) * z, self.y + (best[1] + best[3]) * z)

    def covered(self):
        """她站的地方有沒有被疊在 Claude 上面的視窗蓋住（蓋住一點也算：Wayland 下沒法只擋一部分，整隻藏起來）"""
        st = self.claude_watch.state if self.claude_watch else None
        covers = st.get("covers") if st else None
        if not covers:
            return False
        l, t, r, b = self.body_rect()
        for c in covers:
            try:
                x, y, w, h = (float(v) for v in c)
            except (TypeError, ValueError):
                continue
            if x < r and x + w > l and y < b and y + h > t:
                return True
        return False

    def follow_place(self, initial=False):
        """按 Claude 視窗現在的樣子把她擺好：擴充功能報來新狀態、每秒一次都走這裡"""
        if self.window is None:
            return
        if self.desktop_mode:
            if not initial:
                self.desktop_place()
            return
        c = self.claude_rect()
        if c is None:
            self.stop_motion(False)
            self.stop_walk(None)
            self.set_shown(False)
            return
        if self.dragging or self.flying:   # 你在拖：隨你（Claude 視窗挪了，邊界跟著挪）
            self.last_claude = c
            self.update_motion_geometry()
            return
        changed = self.last_claude != c
        if initial or not self.shown or changed:
            x, y = c[2] - self.w - self.off_right, c[3] - self.h - self.off_bottom
        else:
            x, y = self.x, self.y
        self.last_claude = c
        x0, y0, x1, y1 = self.bounds()
        x, y = _clamp(x, x0, x1), _clamp(y, y0, y1)
        if initial:
            self.x, self.y = x, y
        elif not self.walking:
            self.move_to(x, y)
        self.set_shown(not self.covered())

    def save_follow_offsets(self):
        """拖完鬆手、走完路、改完大小：推回 Claude 視窗裡，記下離右下角多遠"""
        c = self.claude_rect()
        if c is None:
            return
        x0, y0, x1, y1 = self.bounds()
        x, y = _clamp(self.x, x0, x1), _clamp(self.y, y0, y1)
        self.move_to(x, y)
        self.off_right, self.off_bottom = c[2] - (x + self.w), c[3] - (y + self.h)
        self.last_claude = c
        store.settings["follow"] = {"right": self.off_right, "bottom": self.off_bottom}
        store.save_settings_soon()   # 縮放動畫每一幀都會來，停下再寫

    # ================= 視窗位置 =================
    def move_to(self, x, y):
        x, y = int(round(x)), int(round(y))
        if (x, y) != (self.x, self.y):
            self.x, self.y = x, y
            self.window.move(x, y)
        return True

    def work_area(self, at_pointer=False):
        """桌寵能活動的範圍：所在顯示器的工作區（不含頂欄、工作列）；拖著她的時候按滑鼠所在的顯示器算"""
        if at_pointer:
            px, py = self.pointer()
            x, y, w, h = _workarea(_screen_at(px, py))
        else:
            x, y, w, h = _workarea(_screen_at(self.x + self.w // 2, self.y + self.h // 2))
        return x, y, x + w, y + h

    def area_rect(self):
        """她能活動的範圍：桌面上是顯示器工作區，Claude 視窗裡是 Claude 視窗"""
        if not self.desktop_mode:
            c = self.claude_rect()
            if c is not None:
                return c
        return self.work_area(at_pointer=self.dragging)

    def body_margins(self):
        """視窗比人物大（頭頂留著氣泡的地方，左右也有空）：人物本體離視窗左、上、右邊各多遠（視窗畫素）。
        本體 = 網頁報來的能點到的區域裡最大的那塊。碰邊、走到邊都按本體算，不然頭離螢幕頂還有一截就被彈回來
        （2026-11-17 使用者說「上邊的判定有問題」）。拖曳、飛行時用開始那一刻的，免得邊界跟著氣泡變來變去"""
        if (self.dragging or self.flying) and getattr(self, "motion_margins", None):
            return self.motion_margins
        best = None
        for r in self.hit_rects or []:
            if isinstance(r, list) and len(r) == 4 and all(isinstance(v, (int, float)) for v in r):
                if best is None or r[2] * r[3] > best[2] * best[3]:
                    best = r
        if best is None:
            return 0, 0, 0
        z = self.zoom()
        return max(0, round(best[0] * z)), max(0, round(best[1] * z)), max(0, round(self.w - (best[0] + best[2]) * z))

    def bounds(self):
        """視窗左上角能去的範圍 (minX, minY, maxX, maxY)：人物本體不出工作區；腳底站在工作區底邊上（名牌、額度要看得見）"""
        l, t, r, b = self.area_rect()
        ml, mt, mr = self.body_margins()
        min_x, max_x = l - ml, max(l - ml, r - self.w + mr)
        min_y, max_y = t - mt, max(t - mt, b - self.h)
        return min_x, min_y, max_x, max_y

    def place_on_desktop(self, initial=False):
        """啟動時 / 回到預設位置：擺到上次的位置；沒記過就放主螢幕右下角，站在工作列上面"""
        d = store.settings.get("desk")
        if isinstance(d, dict) and "x" in d and "y" in d:
            x, y = int(d["x"]), int(d["y"])
            ax, ay, aw, ah = _workarea(_screen_at(x + self.w // 2, y + self.h // 2))
        else:
            ax, ay, aw, ah = _workarea(QGuiApplication.primaryScreen())
            x, y = ax + aw - self.w - self.home_off_right(), ay + ah - self.h
        ml, mt, mr = self.body_margins()
        x = _clamp(x, ax - ml, ax + aw - self.w + mr)
        y = _clamp(y, ay - mt, ay + ah - self.h)
        if initial:
            self.x, self.y = x, y
            self.shown = True
        else:
            self.move_to(x, y)
            self.set_shown(True)
        self.top_at = 0
        self.keep_on_top()

    def desktop_place(self):
        if self.dragging or self.flying:
            self.update_motion_geometry()
            return
        if not self.walking:
            # 解析度、工作列變了，或者那塊螢幕拔掉了：夾回看得見的地方
            x0, y0, x1, y1 = self.bounds()
            x, y = _clamp(self.x, x0, x1), _clamp(self.y, y0, y1)
            if (x, y) != (self.x, self.y):
                self.move_to(x, y)
        self.keep_on_top()

    def keep_on_top(self):
        if not self.on_screen() or self.window is None:
            return
        if self.menu is not None and self.menu.isVisible():
            return   # 右鍵選單開著：別把她抬到選單上面
        # 不定時抬：前景視窗換了才抬一次（別的視窗被啟用時可能壓到她上面），剛露出來、剛擺到桌面上時抬一次（top_at 清零）。
        # 原來每 5 秒抬一次（2026-11-27 改，同 Windows 版 11-26 去掉每 5 秒的 KeepOnTop）；desktop_place 每秒調這裡，只量一下前景視窗
        active = xwin.active_window()
        if self.top_at and active == getattr(self, "last_active", None):
            return
        self.last_active = active
        self.top_at = 1
        self.window.raise_()

    # ---- 桌面上的層級、全螢幕時讓開、滑鼠穿透（2026-11-26，Windows 版見 Pet.Fullscreen.cs） ----
    # Linux 只有兩檔：她是不歸視窗管理器管的視窗（override-redirect），沒法像普通視窗那樣被別人蓋住，所以沒有「不置頂」。
    #   top    始終在最上面（前景視窗換了就抬一次，keep_on_top）
    #   yield  預設：她這個螢幕上的前景視窗全螢幕（瀏覽器 F11 / 影片全螢幕、放映、遊戲）就藏起來，退出全螢幕再出來
    # 全螢幕看前景視窗的 _NET_WM_STATE_FULLSCREEN（xwin）；GNOME 擴充功能在時用擴充功能報的 focusFullscreen（Wayland 原生視窗 X11 看不到）。
    # 每秒查一次（tick），擴充功能報新狀態時也查
    DESK_LAYERS = ("top", "yield")

    def desk_layer(self):
        v = store.app.get("deskLayer")   # 所有桌寵共用（2026-11-27）
        return v if v in self.DESK_LAYERS else "yield"   # Windows 的「不置頂」這裡沒有，按預設

    def click_through(self):
        return store.app_on("clickThrough")   # 所有桌寵一起開關（共用設定，2026-11-27）

    def fullscreen_rect(self):
        st = self.claude_watch.state if self.claude_watch and self.claude_watch.available else None
        if st is not None and "focusFullscreen" in st:
            r = st.get("focusFullscreen")
            try:
                x, y, w, h = (float(v) for v in r)
                return x, y, x + w, y + h
            except (TypeError, ValueError):
                return None
        return xwin.fullscreen_front()

    def should_yield(self):
        if not self.desktop_mode or self.desk_layer() != "yield" or self.dragging or self.flying:
            return False
        r = self.fullscreen_rect()
        if r is None:
            return False
        mine = _screen_at(self.x + self.w // 2, self.y + self.h // 2)
        theirs = _screen_at((r[0] + r[2]) / 2, (r[1] + r[3]) / 2)
        return mine is theirs

    def update_yield(self):
        y = self.should_yield()
        if y == self.yielding:
            return
        self.yielding = y
        store.log("有全螢幕視窗：讓開" if y else "全螢幕結束：回到最上面")
        if y:
            self.stop_walk(None)
        self.apply_visibility()

    def set_desk_layer(self, value):
        if value not in self.DESK_LAYERS:
            return
        store.log("桌面上的層級：" + ("始終在最上面" if value == "top" else "全螢幕時讓開"))
        self.set_app("deskLayer", value)   # 大家一起換

    def set_click_through(self, on):
        store.log("滑鼠穿透：" + ("開" if on else "關"))
        self.set_app("clickThrough", bool(on))

    def set_app(self, key, value):
        """改一項共用設定：交給負責人（只有它寫 app.json，寫完叫大家重讀，自己也在裡面）"""
        text = ("true" if value else "false") if isinstance(value, bool) else str(value)
        if self.hub:
            self.hub.request("appSet", None, key, text)
            return
        ok, error = store.set_app(key, text)
        if ok:
            self.hub_app_changed()
        else:
            self.hub_notice(error)

    def save_position(self):
        if not self.desktop_mode:
            self.save_follow_offsets()
            return
        x0, y0, x1, y1 = self.bounds()
        x, y = _clamp(self.x, x0, x1), _clamp(self.y, y0, y1)
        self.move_to(x, y)
        store.settings["desk"] = {"x": x, "y": y}
        store.save_settings_soon()   # 縮放動畫每一幀都會來，停下再寫

    def home_off_right(self):
        return HOME_OFF_RIGHT + self.pet_index() * STAGGER_X

    def recenter(self):
        self.stop_motion(False)
        if self.desktop_mode:
            store.settings.pop("desk", None)
            store.save_settings()
            self.place_on_desktop()
        else:
            store.settings.pop("follow", None)
            store.save_settings()
            self.load_follow_offsets()
            self.last_claude = None
            self.follow_place()
        if self.user_hidden:
            self.set_user_hidden(False)
        self.set_concealed(False)

    # ================= 能點到的區域 =================
    def zoom(self):
        return max(self.w / self.page_w, 0.01)

    def update_hit_rects(self):
        if not self.ready or self.hit_rects is None or self.dragging or self.pressed:
            return
        key = (id(self.hit_rects), self.w, self.page_w)
        if key == self.applied_hit:
            return
        self.applied_hit = key
        self.apply_input_shape()

    def apply_input_shape(self, force_empty=False):
        if self.window is None:
            return
        rects = []
        if not force_empty and not self.click_through() and self.on_screen() and self.hit_rects:
            z = self.zoom()
            for r in self.hit_rects:
                if isinstance(r, list) and len(r) == 4:
                    try:
                        rects.append((math.floor(r[0] * z), math.floor(r[1] * z), math.ceil(r[2] * z) + 1, math.ceil(r[3] * z) + 1))
                    except (TypeError, ValueError):
                        pass
        xshape.set_input(self.xid(), rects)

    # ================= 滑鼠：按一下摸頭、拖曳、右鍵選單 =================
    @staticmethod
    def pointer_state():
        """滑鼠在螢幕上的位置（X 伺服器的螢幕畫素，和視窗座標一致）和左鍵按著沒有：一次問完 X 伺服器"""
        p = xwin.pointer()
        if p is not None:
            return p
        c = QCursor.pos()
        return c.x(), c.y(), bool(QGuiApplication.mouseButtons() & Qt.MouseButton.LeftButton)

    @classmethod
    def pointer(cls):
        px, py, _ = cls.pointer_state()
        return px, py

    def on_press(self, button, gx, gy):
        if button == Qt.MouseButton.LeftButton:
            self.stop_motion()
            self.down = (gx, gy)
            self.pressed = True

    def on_motion(self, gx, gy):
        if not self.pressed or self.dragging:
            return
        if abs(gx - self.down[0]) + abs(gy - self.down[1]) <= 4:
            return
        self.begin_drag(*self.down)

    def on_release(self, button, lx, ly):
        if button == Qt.MouseButton.RightButton:
            self.popup_menu()
            return
        if button != Qt.MouseButton.LeftButton:
            return
        was_dragging = self.dragging
        if self.dragging:
            self.end_drag()
        click = self.pressed and not was_dragging
        self.pressed = False
        self.update_hit_rects()
        if click:
            z = self.zoom()
            self.js(f"handleClick('pat', {round(lx / z, 1)}, {round(ly / z, 1)})")

    # ---- 拖曳和飛行：網頁的幀迴圈算位置（pet-motion.js），這裡只交滑鼠軌跡、按回來的位置挪視窗 ----
    def physics_value(self, key):
        r = PHYSICS_RANGES.get(key)
        if not r:   # 只有參數列讀不到時
            return 0.0
        v = store.settings.get(key)
        if isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v):
            return _clamp(float(v), r["min"], r["max"])
        return r["default"]

    def physics_enabled(self):
        # 拋擲要的幾項不全時（只會是安裝不完整）拖曳直接跟手、不扔，免得按 0 的重力、力度亂飛
        return store.setting_on("physicsEnabled") and all(k in PHYSICS_RANGES for k in ("throwPower", "gravity", "restitution", "groundFriction"))

    def physics_config(self):
        cfg = {k: self.physics_value(k) for k in ("gravity", "restitution", "groundFriction", "throwPower")}
        cfg.update(ceilingBounce=store.setting_on("ceilingBounce"), petCollision=False)
        return cfg

    def motion_packet(self):
        x0, y0, x1, y1 = self.bounds()
        # follow：桌面上換了顯示器只換範圍，不跟著平移（見 web/pet-motion.js 的 update）
        return {"id": self.motion_id, "physics": self.physics_config(), "enabled": self.physics_enabled(),
                "follow": not self.desktop_mode,
                "bounds": {"minX": x0, "minY": y0, "maxX": x1, "maxY": y1}}

    def begin_drag(self, down_x, down_y):
        self.stop_walk(None)
        self.stop_motion(False)
        if not self.ready:
            return
        self.motion_margins = self.body_margins()
        px, py = self.pointer()
        self.dragging = True
        p = self.motion_packet()
        self.drag_t0 = _ms()
        self.last_held = (px, py, self.drag_t0)
        p.update(x=self.x, y=self.y, downX=down_x, downY=down_y, px=px, py=py, time=0)
        self.last_bounds = store.dumps(p["bounds"])
        self.js(f"setMotionActive(true); petMotion.begin({store.dumps(p)})")
        self.last_ptr = (px, py)
        # 一幀交一次滑鼠位置就夠了（網頁按幀算）：交得更勤只會和畫面搶 CPU，虛擬機器裡尤其明顯
        self.drag_timer = GLib.timeout_add(16, self.pump_pointer)

    def pump_pointer(self):
        if not self.dragging:
            self.drag_timer = None
            return False
        # 鬆開的訊息可能丟了（滑鼠甩出視窗、視窗在滑鼠底下挪動時）：每一幀都直接看左鍵還按沒按著，
        # 不然拖曳一直不結束，看著像「斷觸」（2026-11-17 使用者說拖曳不跟手還會斷觸）。
        # 位置和按鍵一次問完（原來分開問兩次 X 伺服器，2026-11-27）
        px, py, held = self.pointer_state()
        if not held:
            self.drag_timer = None   # 返回 False 後 GLib 自己刪掉這個計時器；不清空的話 stop_motion 會拿舊編號再刪一次
            self.end_drag()
            self.pressed = False
            self.update_hit_rects()
            return False
        now = _ms()
        self.last_held = (px, py, now)
        if (px, py) != self.last_ptr:
            self.last_ptr = (px, py)
            self.js(f"petMotion.pointer({{id:{self.motion_id},px:{px},py:{py},time:{round(now - self.drag_t0, 1)}}})")
        return True

    def end_drag(self):
        """鬆手：按最後一次看到左鍵還按著時的位置和時刻收尾（2026-11-27）。原來用「發現鬆開那一刻」的滑鼠位置和時間，
        鬆手後滑鼠往回帶的那一小段也被算成鬆手前的移動，會往反方向飛、或者算出來太慢就停住（Windows 上使用者實測出來的，
        見 Pet.Physics.cs / DragHook.cs；這裡每 16 毫秒看一次，最多少算鬆手前 16 毫秒的移動）"""
        if not self.dragging:
            return
        px, py, at = self.last_held
        t = round(at - self.drag_t0, 1)
        self.dragging = False
        self.flying = True
        self.js(f"petMotion.pointer({{id:{self.motion_id},px:{px},py:{py},time:{t}}}); "
                f"petMotion.end({{id:{self.motion_id},x:{self.x},y:{self.y},time:{t}}})")

    def stop_motion(self, save=True):
        moved = self.dragging or self.flying
        self.motion_id += 1
        self.dragging = self.flying = False
        self.last_pos = None
        if self.drag_timer:
            GLib.source_remove(self.drag_timer)
            self.drag_timer = None
        if moved:
            self.js("petMotion.stop(); setMotionActive(false)")
            if save:
                self.save_position()

    def update_motion_geometry(self):
        if not self.dragging and not self.flying:
            return
        if self.concealed or self.session_locked:
            self.stop_motion()
            return
        p = self.motion_packet()
        j = store.dumps(p["bounds"])
        if j == self.last_bounds:
            return
        self.last_bounds = j
        self.js(f"petMotion.update({store.dumps(p)})")

    def accept_motion(self, m):
        try:
            if int(m.get("id", -1)) != self.motion_id or not (self.dragging or self.flying):
                return
            phase = m.get("phase")
            if phase not in ("drag", "flight", "end") or phase == "drag" and not self.dragging \
                    or phase == "flight" and not self.flying or phase == "end" and self.dragging:
                return
            x, y = float(m["x"]), float(m["y"])
        except (TypeError, ValueError, KeyError):
            return
        if not (math.isfinite(x) and math.isfinite(y)):
            return
        self.move_to(x, y)
        if phase == "end":
            self.stop_motion()
            return
        if m.get("shake") is True:
            self.js("shaken()")
        # 落地 Q 彈網頁自己壓（2026-11-27 起只在落地時、按落下的速度），這裡不再轉交撞擊

    def set_physics(self, key, value):
        if key in ("physicsEnabled", "ceilingBounce"):
            if not isinstance(value, bool):
                return
            store.settings[key] = value
            if key == "physicsEnabled" and not value:
                self.stop_motion()
        else:
            if key not in PHYSICS_RANGES or isinstance(value, bool) or not isinstance(value, (int, float)):
                return
            r = PHYSICS_RANGES[key]
            if not math.isfinite(value) or not r["min"] <= value <= r["max"]:
                return
            store.settings[key] = float(value)
        store.save_settings()
        if self.dragging or self.flying:
            self.js(f"petMotion.update({store.dumps(self.motion_packet())})")
        if key == "elasticity":   # Q 彈幅度點選也要用
            self.js(f"setBehavior({store.dumps(self.behavior_state())})")

    # ================= 自己走路 =================
    # 網頁定方向、速度（畫素 / 秒）、走多久，發來 {walk: {dir, speed, ms}}；這裡逐幀平移視窗，只走水平方向
    def handle_walk(self, w):
        if w is None:
            self.stop_walk(None)
            return
        try:
            d, speed, ms = float(w["dir"]), float(w["speed"]), float(w["ms"])
        except (KeyError, TypeError, ValueError):
            return
        if not (0 < speed <= 2000 and 0 < ms <= 60000 and d in (1, -1)):
            return
        self.stop_walk(None)
        if self.dragging or self.flying or self.concealed or self.session_locked:
            self.js("walkEnded('blocked')")
            return
        x0, _y0, x1, _y1 = self.bounds()
        room = self.x - x0 if d < 0 else x1 - self.x
        if room < WALK_MIN_ROOM:
            self.js("walkEnded('blocked')")
            return
        now = _ms()
        self.walking = True
        self.walk = {"dir": int(d), "speed": speed, "x": float(self.x), "last": now, "until": now + ms}
        self.walk_timer = GLib.timeout_add(16, self.walk_frame)

    def walk_frame(self):
        if not self.walking:
            self.walk_timer = None
            return False
        if self.dragging or self.flying:
            self.stop_walk(None)
            return False
        if self.concealed or self.session_locked:
            self.stop_walk("done")
            return False
        w = self.walk
        now = _ms()
        dt = min(0.1, (now - w["last"]) / 1000)
        w["last"] = now
        x0, _y0, x1, _y1 = self.bounds()
        w["x"] += w["dir"] * w["speed"] * dt
        edge = False
        if w["x"] <= x0:
            w["x"], edge = x0, True
        if w["x"] >= x1:
            w["x"], edge = x1, True
        self.move_to(w["x"], self.y)
        c = None if self.desktop_mode else self.claude_rect()
        if c is not None:
            self.off_right, self.off_bottom = c[2] - (self.x + self.w), c[3] - (self.y + self.h)
        if edge:
            self.stop_walk("edge")
            return False
        if now >= w["until"]:
            self.stop_walk("done")
            return False
        return True

    def stop_walk(self, reason):
        if not self.walking:
            return
        self.walking = False
        if self.walk_timer:
            GLib.source_remove(self.walk_timer)
            self.walk_timer = None
        self.save_position()
        if reason:
            self.js(f"walkEnded('{reason}')")

    # ================= 大小 =================
    def scale(self):
        v = store.settings.get("size")
        return float(v) if isinstance(v, (int, float)) and not isinstance(v, bool) and 0.6 <= v <= 1.6 else 1.0

    def text_scale(self):
        v = store.settings.get("textSize")
        return float(v) if isinstance(v, (int, float)) and not isinstance(v, bool) and 0.6 <= v <= 1.6 else 1.0

    def text_linked(self):
        return store.settings.get("textLinked") is not False

    def apply_sizes(self, target=None, anchor="feet"):
        """人物 / 文字大小變了：交給網頁算畫布（規則在 web/text-size.js），按回來的尺寸設視窗"""
        self.stop_motion()
        self.size_request = request = getattr(self, "size_request", 0) + 1   # 拖滑塊時好幾次在路上：只按最後一次的結果設視窗
        # 被後來的請求作廢時，它要去的人物大小不能跟著丟：「還原」先發大小 100%、緊接著發鎖上文字，
        # 後一條作廢前一條，原來就停在舊大小上（2026-11-27 Codex 複審）。目標留到真正設視窗的那一次
        if target is not None:
            self.pending_target = target
        pending = getattr(self, "pending_target", None)

        def got(o):
            if request != self.size_request:
                return
            if isinstance(o, dict):
                try:
                    self.page_w, self.page_h, self.page_foot = float(o["w"]), float(o["h"]), float(o["foot"])
                except (KeyError, TypeError, ValueError):
                    pass
            goal, self.pending_target = getattr(self, "pending_target", None), None
            if goal is not None:
                self.animate_scale(goal)
            else:
                self.apply_scale(self.shown_scale or self.scale(), anchor)

        if self.ready:
            web.eval_js(self.view, f"setSizes({num(float(pending if pending is not None else self.scale()))}, "
                                   f"{num(self.text_scale())}, {'true' if self.text_linked() else 'false'})", got)
        else:
            got(None)

    def apply_scale(self, scale, anchor="bottom"):
        old = (self.x, self.y, self.x + self.w, self.y + self.h)
        w, h = max(1, round(self.page_w * scale)), max(1, round(self.page_h * scale))
        self.w, self.h = w, h
        self.window.setFixedSize(w, h)
        self.layout_children()
        self.view.set_zoom_level(scale)
        self.shown_scale = scale
        foot = self.page_foot * w / self.page_w
        if anchor == "corner":
            x, y = old[0], old[1]
        else:
            x = (old[0] + old[2]) // 2 - w // 2
            y = old[3] + round(foot - (self.shown_foot or foot)) - h if anchor == "feet" else old[3] - h
        self.shown_foot = foot
        self.applied_hit = None
        self.update_hit_rects()
        self.move_to(x, y)
        self.save_position()

    def animate_scale(self, target):
        if self.scale_timer:
            GLib.source_remove(self.scale_timer)
            self.scale_timer = None
        start_scale = self.shown_scale or self.scale()
        if abs(target - start_scale) <= 0.06:
            self.apply_scale(target)
            return
        t0 = _ms()

        def step():
            k = min(1.0, (_ms() - t0) / 200)
            self.apply_scale(start_scale + (target - start_scale) * (1 - (1 - k) ** 3))
            if k >= 1:
                self.scale_timer = None
                return False
            return True

        self.scale_timer = GLib.timeout_add(16, step)

    # ================= 藏起來 / 露出來 =================
    def set_concealed(self, c):
        if self.window is None or self.concealed == c:
            return
        self.concealed = c
        if c:
            self.stop_motion()
        self.apply_visibility()

    def update_page_hidden(self):
        hidden = self.concealed or self.session_locked or not self.shown
        self.js(f"setPageHidden({'true' if hidden else 'false'})")

    def on_lock(self, locked):
        self.session_locked = locked
        if locked:
            self.stop_motion()
            self.stop_walk(None)
        self.update_page_hidden()

    def set_user_hidden(self, hidden):
        """藏起來 / 叫出來是大家一起的：請負責人發給每一隻（負責人自己也收到）"""
        if self.hub:
            self.hub.request("hide" if hidden else "show")
        else:
            self.apply_hidden(hidden)

    def apply_hidden(self, hidden):
        self.user_hidden = hidden
        self.set_concealed(hidden)
        if not hidden:
            self.set_concealed(False)

    def show_again(self):
        self.set_user_hidden(False)

    def on_command(self, cmd):
        """控制 socket 收到的話（claudia-pet --toggle / --show / 再次開啟）"""
        if cmd.startswith("eval ") and os.environ.get("CLAUDIA_DEBUG"):   # 除錯用：在網頁裡求值，結果寫進記錄檔
            web.eval_js(self.view, cmd[5:], lambda v: store.log("eval = " + store.dumps(v)))
            return
        if cmd.startswith("py ") and os.environ.get("CLAUDIA_DEBUG"):     # 除錯用：看外殼的狀態
            try:
                ns = {"pet": self, "store": store, "GLib": GLib}
                exec(cmd[3:], ns)
                store.log("py = " + repr(ns.get("_")))
            except Exception as e:
                store.log("py 出錯 " + repr(e))
            return
        cmd = cmd.split()[0] if cmd.split() else ""
        store.log("收到指令：" + cmd)
        if cmd == "toggle":
            self.set_user_hidden(not self.user_hidden)
        elif cmd == "show":
            self.recenter()
        elif cmd == "quit":
            self.quit_self()

    # ================= 快速鍵 =================
    def hide_hotkey(self):
        v = store.app.get("hideHotkey")
        return v if v in ("p", "h", "off") else "off"   # Linux 上預設不加：要往 GNOME 設定裡寫一條自訂快速鍵，由你自己選

    def hotkey_label(self):
        return next((label for i, label, _ in system.CHOICES if i == self.hide_hotkey()), None)

    def register_hotkey(self, startup=False):
        if not self.is_leader:
            return
        choice = self.hide_hotkey()
        if startup and choice == "off":
            return
        self.hotkey_failed = system.hotkey_taken(choice) or not system.set_hotkey(choice)

    # ================= 選單 =================
    def close_menu(self):
        if self.menu is not None:
            self.menu.close()

    def build_menu(self, menu=None):
        """右鍵選單；系統匣那份傳進自己的 menu（系統匣的選單物件一直是同一個，開啟前清空重填）"""
        menu = menu or QMenu()

        def item(text, fn, parent=menu):
            a = QAction(text, parent)
            a.triggered.connect(lambda *_: self._safe(fn))
            parent.addAction(a)
            return a

        item("摸摸頭", lambda: self.js("handleClick('pat')"))
        item("戳一下", lambda: self.js("handleClick('poke')"))
        sub = self.build_action_menu()
        if sub is not None:
            sub.setTitle("動作")
            menu.addMenu(sub)
        menu.addSeparator()
        item("多開和位置…", lambda: self.open_settings("pets"))
        item("設定…", lambda: self.open_settings())
        item("回到預設位置", self.recenter)
        label = self.hotkey_label()
        item(f"暫時隱藏（{label}）" if label else "暫時隱藏", lambda: self.set_user_hidden(True))
        if True:   # 滑鼠穿透：所有桌寵一起開關；開了以後點不到她們，要從系統匣關
            ct = QAction("滑鼠穿透（點選落到後面的視窗）", menu)
            ct.setCheckable(True)
            ct.setChecked(self.click_through())
            ct.toggled.connect(lambda on: self._safe(lambda: self.set_click_through(on)))
            menu.addAction(ct)
        menu.addSeparator()
        item("退出", self.quit_self)   # 只走這一隻（2026-11-27 使用者定：每隻平級，選單一樣）
        return menu

    def build_tray_menu(self, menu):
        """系統匣（負責人才有）是整個程式的入口：管的是所有桌寵"""
        def item(text, fn):
            a = QAction(text, menu)
            a.triggered.connect(lambda *_: self._safe(fn))
            menu.addAction(a)
        label = self.hotkey_label()
        item(f"暫時隱藏（{label}）" if label else "暫時隱藏", lambda: self.set_user_hidden(True))
        ct = QAction("滑鼠穿透（點選落到後面的視窗）", menu)
        ct.setCheckable(True)
        ct.setChecked(self.click_through())
        ct.toggled.connect(lambda on: self._safe(lambda: self.set_click_through(on)))
        menu.addAction(ct)
        item("設定…", lambda: self.open_settings())
        menu.addSeparator()
        item("全部退出", lambda: self.hub.request("quitAll"))

    @staticmethod
    def _safe(fn):
        try:
            fn()
        except Exception as e:
            store.log("選單出錯: " + repr(e))

    def build_action_menu(self):
        d = store.character_dir(self.current)
        if not d.is_dir():
            return None
        have = set()
        for f in d.iterdir():
            if f.is_file() and f.suffix.lower() in (".webp", ".png") and store.is_sprite(f.stem) and f.stem != "idle-blink":
                have.add(f.stem.split("-")[0])
        info = store.read_json(d / "character.json") or {}
        anims = info.get("animations")
        if isinstance(anims, dict):
            for k, cfg in anims.items():
                if not isinstance(cfg, dict) or cfg.get("hidden") is True:
                    continue
                sheets = cfg.get("sheets")
                if isinstance(sheets, list) and any(isinstance(n, str) and any((d / store.ANIM_DIR / (n + ext)).exists() for ext in (".webm", ".webp")) for n in sheets):
                    have.add(k)
        if not have:
            return None
        root = QMenu()
        used = set()

        def add(parent, pose, label):
            a = QAction(label, parent)
            a.triggered.connect(lambda *_, p=pose: self.play_action(p))
            parent.addAction(a)

        for group, poses in actions.GROUPS:
            sub = QMenu(group, root)
            n = 0
            for p in poses:
                if p in have:
                    used.add(p)
                    add(sub, p, actions.NAMES.get(p, p))
                    n += 1
            if n:
                root.addMenu(sub)
        others = sorted(p for p in have if p not in used and p not in actions.HIDDEN)
        if others:
            sub = QMenu("其他", root)
            for p in others:
                add(sub, p, p)
            root.addMenu(sub)
        return root

    def play_action(self, pose):
        if any(c in pose for c in "'\"\\\n\r"):
            return
        self.js("(function(p){ if (typeof show !== 'function') return; if (typeof showNow === 'function') showNow(p); else show(p, true);"
                " clearTimeout(window.__claudiaMenuTimer);"
                " if (typeof playThrough === 'function' && playThrough(p)) return;"   # 派任務這類迴圈動作：整段播一遍再回待機（menu: full）
                " if (typeof anim === 'function' && anim(p) && anim(p).walk && typeof startWalk === 'function' && startWalk(p)) return;"
                " if (typeof anim === 'function' && anim(p) && transientMs(p)) return;"
                " window.__claudiaMenuTimer = setTimeout(function(){ if (pose === p) show('idle', true); }, 6000); })('" + pose + "')")

    def popup_menu(self):
        self.close_menu()
        self.menu = self.build_menu()
        self.menu.popup(QCursor.pos())
        self.menu.raise_()   # 桌寵自己是置頂的 override-redirect 視窗：選單要壓在她上面，不然頂上幾項被她擋住

    # ================= 退出 =================
    def quit_self(self):
        """選單裡的「退出」：只走這一隻（請負責人把我從名單去掉，它再叫我揮手走）"""
        if self.hub:
            self.hub.request("leave")
        else:
            self.leave()

    def quit(self):
        if getattr(self, "_quit_done", False):
            return
        self._quit_done = True
        self.leaving = True
        self.stop_motion()
        self.give_up_leading()
        if self.hub:
            self.hub.close()
        QApplication.quit()

    # ================= 設定 =================
    def show_name(self):
        return store.settings.get("showName") is not False

    def foot_panel(self):
        return store.settings.get("footPanel") is True

    def aura_mode(self):
        v = store.settings.get("auraMode")
        return v if v in ("on", "off") else "auto"

    def quota_style(self):
        return "bars" if store.settings.get("quotaStyle") == "bars" else "text"

    def idle_frequency(self):
        v = store.settings.get("idleFrequency")
        return v if v in ("quiet", "normal", "lively") else "normal"

    def behavior_state(self):
        return {"idleEnabled": store.setting_on("idleEnabled"), "idleFrequency": self.idle_frequency(),
                "clickBounce": store.setting_on("clickBounce"), "tumbleActions": store.setting_on("tumbleActions"),
                "squashAmount": self.physics_value("elasticity"),   # Q 彈幅度：點選和落地共用（2026-11-27），網頁自己壓
                # 幅度的參考值（預設值 = dsh-pet 的深度）和上限也從 web/physics.json 來：只改表，滑塊和實際效果一起變；表讀不到時 0 = 不壓
                "squashBase": PHYSICS_RANGES.get("elasticity", {}).get("default", 0),
                "squashMax": PHYSICS_RANGES.get("elasticity", {}).get("max", 0)}

    def set_behavior(self, key, value):
        if key in ("idleEnabled", "clickBounce", "tumbleActions"):
            if not isinstance(value, bool):
                return
            store.settings[key] = value
        elif key == "idleFrequency":
            if value not in ("quiet", "normal", "lively"):
                return
            store.settings[key] = value
        else:
            return
        store.save_settings()
        self.js(f"setBehavior({store.dumps(self.behavior_state())})")

    def settings_state(self):
        chars = []
        known = (getattr(self, "manifest", None) or {}).get("characters", {})
        for cid, name in self.characters:   # 預設名、配色用記憶體裡的角色清單（load_characters 掃過一遍了），不再每次讀 character.json
            info = known.get(cid) if isinstance(known.get(cid), dict) else {}
            chars.append({"id": cid, "name": name, "defaultName": info.get("defaultName") or cid, "accent": info.get("accent"),
                          "custom": store.names().get(cid) or ""})
        hotkeys = [{"id": "off", "label": "不用快速鍵"}] + [{"id": i, "label": label} for i, label, _ in system.CHOICES]
        return {
            "version": store.version() + " Linux", "platform": "linux", "appVersion": store.version(),
            "claudeWindow": bool(self.claude_watch and self.claude_watch.available),
            "size": self.scale(), "textSize": self.text_scale(), "textLinked": self.text_linked(), "showName": self.show_name(), "footPanel": self.foot_panel(),
            "aura": self.aura_mode(), "quotaStyle": self.quota_style(),
            "clickBounce": store.setting_on("clickBounce"), "tumbleActions": store.setting_on("tumbleActions"),
            "idleEnabled": store.setting_on("idleEnabled"), "idleFrequency": self.idle_frequency(),
            "notifyResults": store.app_on("notifyResults"), "notifyWaiting": store.app_on("notifyWaiting"),
            "notifyBackgroundOnly": store.app_on("notifyBackgroundOnly"),
            "physicsEnabled": self.physics_enabled(), "ceilingBounce": store.setting_on("ceilingBounce"),
            "physics": {k: self.physics_value(k) for k in PHYSICS_RANGES}, "physicsRanges": PHYSICS_RANGES,
            "hideHotkey": self.hide_hotkey(), "hotkeyFailed": self.hotkey_failed and self.is_leader, "hotkeys": hotkeys,
            "hotkeyHint": "按一下藏起來，再按一下出來（加在 GNOME 設定的「自訂快速鍵」裡）；也可以從系統匣選單叫她出來",
            "character": self.current, "characters": chars,
            "integrations": claude.integrations(bool(self.claude_watch and self.claude_watch.available)),
            "runMode": "standalone" if store.standalone() else "claude",
            "pets": self.pet_list(), "maxPets": store.MAX_PETS,
            "deskLayer": self.desk_layer(), "deskLayers": list(self.DESK_LAYERS),
            "clickThrough": self.click_through(),   # 所有桌寵共用
            "checkUpdates": store.app_on("checkUpdates"),   # 檢查更新（update.py）
            "update": update.for_page(self.is_leader and self.update_checking),
        }

    def handle_settings(self, msg):
        cmd = msg.get("cmd")
        if cmd == "set":
            key, value = msg.get("key"), msg.get("value")
            on = value is True
            if key in ("clickBounce", "tumbleActions", "idleEnabled", "idleFrequency"):
                self.set_behavior(key, value)
            elif key in ("notifyResults", "notifyWaiting", "notifyBackgroundOnly", "checkUpdates"):   # 共用設定
                if isinstance(value, bool):
                    self.set_app(key, value)
            elif key in ("physicsEnabled", "ceilingBounce") or key in PHYSICS_RANGES:
                self.set_physics(key, value)
            elif key == "size":
                # 拖滑塊時每一下都會來：只改記憶體、跟著縮放，檔案停下來再寫；這一頁自己已經顯示了新值，不用整頁重推
                v = _clamp(round(float(value) * 100) / 100, 0.6, 1.6)
                store.settings["size"] = v
                store.save_settings_soon()
                self.apply_sizes(v)
                return
            elif key == "textSize":
                store.settings["textSize"] = _clamp(round(float(value) * 100) / 100, 0.6, 1.6)
                store.settings["textLinked"] = False
                store.save_settings_soon()
                self.apply_sizes()
                return   # 同上；解鎖狀態這一頁自己已經改了
            elif key == "textLinked":
                store.settings["textLinked"] = value is not False
                store.save_settings()
                self.apply_sizes()
            elif key == "showName":
                store.settings["showName"] = on
                store.save_settings()
                self.js(f"setShowName({'true' if on else 'false'})")
            elif key == "footPanel":
                store.settings["footPanel"] = on
                store.save_settings()
                self.js(f"setFootPanel({'true' if on else 'false'})")
            elif key == "hideHotkey":
                if value in ("p", "h", "off"):   # 共用設定：負責人重新註冊
                    self.set_app("hideHotkey", value)
            elif key == "quotaStyle":
                if value in ("text", "bars"):
                    store.settings["quotaStyle"] = value
                    store.save_settings()
                    self.js(f"setQuotaStyle({store.dumps(value)})")
            elif key == "deskLayer":
                self.set_desk_layer(value)
            elif key == "clickThrough":
                if isinstance(value, bool):
                    self.set_click_through(value)
            elif key == "runMode":
                if value in ("claude", "standalone"):
                    store.set_standalone(value == "standalone")
                    self.check_run_mode()
            elif key == "aura":
                if value in ("auto", "on", "off"):
                    store.settings["auraMode"] = value
                    store.save_settings()
                    self.js(f"setAuraMode({store.dumps(value)})")
        elif cmd == "resetPhysics":
            self.stop_motion()
            # Q 彈幅度（elasticity）2026-11-27 挪到「Q 彈」那組，不歸「恢復預設手感」管
            for k in [k for k in PHYSICS_RANGES if k != "elasticity"] + ["physicsEnabled", "ceilingBounce"]:
                store.settings.pop(k, None)
            store.save_settings()
        elif cmd == "rename":
            cid = msg.get("id")
            if any(c[0] == cid for c in self.characters):
                name = str(msg.get("name") or "").strip()
                if name:
                    store.names()[cid] = name
                else:
                    store.names().pop(cid, None)
                store.save_settings()
                self.refresh_character_name(cid)
                self.js(f"setName({store.dumps(cid)}, {store.dumps(dict(self.characters)[cid])})")
                if self.hub:
                    self.hub.report()   # 這個名字也是「位置與多開」裡這一隻的名字
        elif cmd == "pet":
            self.handle_pet_command(msg)
        elif cmd == "integrate":
            target, action = msg.get("target"), msg.get("action")
            if target in ("plugin", "mcp", "gnome") and action in ("install", "uninstall"):
                self.integrate(target, action == "install")
        elif cmd == "action":
            name = msg.get("name")
            target = {"openCharacters": str(store.CHARACTERS), "openData": str(store.DATA),
                      "openUpstream": "https://github.com/lokicorvus/crosspet",
                      "openDshPet": "https://github.com/PC2005-cloud/dsh-pet",
                      "openAboutmePets": "https://github.com/hunmer/aboutme-pets"}.get(name)
            if name == "checkUpdate":   # 現在檢查：負責人去問
                if self.is_leader:
                    self.check_update_now()
                elif self.hub:
                    self.hub.request("checkUpdate")
            elif name == "openRelease":   # 下載頁：只開 GitHub 上的地址
                page = update.load().get("url")
                target = page if isinstance(page, str) and page.startswith("https://github.com/") else update.RELEASES_PAGE
            if target:
                self.open(target)
        self.push_settings()

    @staticmethod
    def open(target):
        try:
            from gi.repository import Gio
            uri = target if "://" in target else Path(target).as_uri()
            Gio.AppInfo.launch_default_for_uri(uri, None)
        except Exception as e:
            store.log("開啟失敗: " + str(e))

    def integrate(self, target, install):
        try:
            message = {"plugin": claude.set_plugin, "mcp": claude.set_mcp, "gnome": claude.set_gnome_extension}[target](install)
        except Exception as e:
            message = "沒有完成：" + str(e)
            store.log(f"接入 {target} 失敗: {e!r}")
        store.log(f"接入 {target} {'install' if install else 'uninstall'}：{message}".replace("\n", " "))
        parent = self.settings_window.window if self.settings_window else None
        QMessageBox.information(parent, store.APP_NAME + " · 接入 Claude", message)

    def open_settings(self, tab=None):
        from .settings_window import SettingsWindow
        if self.settings_window is None:
            self.settings_window = SettingsWindow(self)
        self.settings_window.show()
        if tab:
            self.settings_window.show_tab(tab)

    def push_settings(self):
        if self.settings_window:
            self.settings_window.push()

    # ================= 多開 =================
    def on_desktop(self):
        return store.settings.get("mode") == "desktop"

    @staticmethod
    def pet_index():
        if store.is_main():
            return 0
        try:
            return max(1, int(store.pet_id) - 1)
        except ValueError:
            return 1

    @staticmethod
    def launch_pet(pid, mode=None, join=None):
        r = claude.launch(["--pet", pid] + (["--mode", mode] if mode else []) + (["--join", join] if join else []))
        store.log(f"叫出 {pid} 號：{r}")
        return r.startswith("已開啟")

    # ---- 多開：每隻平級，都經過 pethub（誰是負責人、怎麼交接見 pethub.py 開頭）----
    def leave(self):
        """揮手再走（退出、被送走、大家一起走）"""
        if self.leaving:
            return
        self.leaving = True
        self.js("farewell(null, 2000)")
        GLib.timeout_add(2000, lambda: (self.quit(), False)[1])

    def pet_list(self):
        return self.hub.roster() if self.hub else []

    def rename_self(self, name):
        name = (name or "").strip()[:20]
        if name:
            store.names()["claude"] = name
        else:
            store.names().pop("claude", None)
        store.save_settings()
        self.refresh_character_name("claude")
        shown = dict(self.characters).get("claude")
        if shown:
            self.js(f"setName('claude', {store.dumps(shown)})")
        if self.hub:
            self.hub.report()

    def set_mode(self, desktop):
        if self.on_desktop() == desktop:
            return
        store.settings["mode"] = "desktop" if desktop else "claude"
        store.save_settings()
        store.log("改成待在桌面上" if desktop else "改成待在 Claude 視窗裡")
        self.check_area()
        if self.hub:
            self.hub.report()

    def handle_pet_command(self, msg):
        """設定頁「位置與多開」發來的 {cmd: pet, id, action, value}：改自己的名字 / 待在哪直接改，別的都交給負責人"""
        action, value, pid = msg.get("action"), msg.get("value"), msg.get("id")
        if action == "add":
            self.hub.request("add", value="desktop" if value == "desktop" else "claude")
        elif action in ("mode", "rename") and pid == store.pet_id:
            self.hub_apply(action, value)
        elif action in ("mode", "rename", "dismiss"):
            self.hub.request("pet", pid, action, value)

    # pethub 回呼
    def hub_info(self):
        n = store.names().get("claude")
        return {"name": n if isinstance(n, str) else "", "mode": "desktop" if self.on_desktop() else "claude"}

    def hub_apply(self, action, value):
        if action == "mode":
            self.set_mode(value == "desktop")
        elif action == "rename":
            self.rename_self(value if isinstance(value, str) else "")
        elif action == "dismiss":
            self.leave()

    def hub_roster_changed(self):
        self.push_settings()

    def hub_notice(self, text):
        """請求沒成：設定頁底部說一聲，再整頁重新整理一次（「再來一隻」之類按了以後變灰的按鈕恢復可點）"""
        if self.settings_window:
            web.run_js(self.settings_window.view, f"notice({store.dumps(text)})")
        self.push_settings()

    def hub_launch(self, pid, mode, join=None):
        return self.launch_pet(pid, mode, join)

    def hub_signal(self, what):
        if what == "hide":
            self.apply_hidden(True)
        elif what == "show":
            self.apply_hidden(False)
        elif what == "quit":
            self.leave()

    def hub_sessions(self, states):
        """負責人發來的工作階段狀態（變化，或者剛連上時的完整一份）"""
        self.receive_sessions(states)

    def hub_toggle(self):
        self.set_user_hidden(not self.user_hidden)

    def hub_app_changed(self):
        """共用設定（快速鍵、通知、滑鼠穿透）重讀一遍、照著來"""
        store.load_app()
        self.applied_hit = None
        self.apply_input_shape(force_empty=not self.on_screen())
        self.update_yield()   # 待在桌面上時的層級
        if self.is_leader:
            self.register_hotkey()
            if self.tray:   # 系統匣選單是事先做好的：勾選狀態跟著變
                GLib.idle_add(lambda: (self.tray.refresh(), False)[1] if self.tray else False)
        self.push_settings()

    def hub_user_quit(self):
        """從選單退出過（最後一隻也走了、全部退出）：之後 Claude 先不把她叫出來，見 claude.ensure"""
        try:
            claude.USER_QUIT_FLAG.write_text("")
        except OSError:
            pass

    def hub_leave_self(self):
        """負責人自己要走：先交出去，再揮手"""
        self.give_up_leading()
        self.leave()

    def hub_running(self, pid):
        return claude.pet_running(pid)

    def hub_leaving(self):
        return self.leaving

    def hub_main_lost(self):
        self.leaving = True
        self.quit()
