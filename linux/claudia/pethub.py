"""多開協調（2026-11-27 重寫：每隻平級，負責人可以交接。Windows 版是 app/src/PetHub.cs，兩邊訊息格式一樣）。

每隻桌寵是一個程序，程式碼完全一樣，介面上也沒有區別（選單一樣、都能被送走、「退出」只走自己）。
系統裡只能有一份的東西——系統匣圖示、全域快速鍵、任務通知、指令列入口（claudia-pet --show / --toggle / --quit）、
多開名單——由「負責人」管：誰拿到負責人鎖（run/leader.lock）誰就是負責人，它開一個本機連線
（run/pets.sock，只有自己能連），別的幾隻連上來、一直連著。

- 名單（pets.json）只有負責人寫，順序就是介面上的「第幾只」。加一隻、送走、退出、改名、換地方、藏起來、
  改共用設定都是發給負責人的請求（帶編號，負責人一定回一句成沒成）；改的是別的那隻，負責人轉給它，
  它照做後回話，再把自己的新名字 / 待在哪報上來。名單變了負責人發給所有連著的，各自的設定頁收到就重新整理。
- 負責人走了（退出、被送走）：先把自己從名單去掉、告訴大家下一任是名單上的第一隻、馬上放開負責人鎖再揮手走；
  下一任搶到鎖就當負責人，別的重新連上它。負責人突然沒了（崩潰）：大家按名單順序輪流試，排第一的馬上試，
  第二的等 2 秒才試，以此類推，所以還是名單上的下一隻接手。
- 「退出」只走這一隻；名單裡最後一隻也走了才記下「從選單退出過」。系統匣的「全部退出」大家一起走，名單留著下次一起回來。
- 「全部退出」時留一個記號（run/stopping），一直留到使用者手動開啟程式（見 main.py 的 choose_identity）：
  有它在，退出前就已經在啟動、來晚了的那隻不接手、不叫回別人，直接跟著走；負責人揮手那兩秒裡才來報到的，直接叫它走。
- 加一隻：新的那隻報到了才寫進名單、才算成功（2026-11-27 Codex 複審：原來先寫名單，負責人換了、全部退出、
  清理失敗都可能留下一條沒加成的，下次開啟又被叫出來）。報到前它只在負責人的記憶體裡（PetAdds，名單上顯示
  「還在出來的路上」、佔一個名額）；每次新增有自己的編號，30 秒沒報到只把這一次去掉。起不來就馬上說沒成。
  新的那隻啟動時拿到這次新增的標記（--join），報到時帶回來；對不上的（取消前叫出來、來晚了的舊程序）叫它走。
  剛取消的編號 30 秒內先不再用（舊程序可能還在啟動、還沒拿到這個編號的鎖）。
  剛送走的那隻還在揮手、編號都被佔著時，先不加，叫使用者等它走了再試。
- 共用設定只有負責人寫：哪一隻改，就把「哪一項、改成什麼」交給負責人（appSet），它先寫 app.json，寫成了才叫大家重讀。
- 各個 Claude Code 工作階段的狀態（state 目錄裡的 claude-session-*.json）只有負責人掃，掃到變化發給大家（sessions）；
  新報到、斷線重連的先收到一份完整的（負責人手上留著最近 10 分鐘的），換了負責人新的那隻第一次掃時整份發一遍。
  原來每隻每 0.3 秒各掃一遍目錄（2026-11-27 Codex 複審）。
- 每隻正常走之前跟負責人說一聲 bye。沒說就斷了的（崩潰、被殺）負責人 3 秒後把它叫回來；新負責人接手時也把名單上
  沒在跑的（比如崩潰的上一任）叫回來。同一只 10 分鐘內最多叫回 3 次，免得反覆崩潰一直重開。

一行一條 JSON：
  別的 → 負責人：hello {id, name, mode, join}；state {name, mode}；done {rid}；bye {}
                 req {rid, op, id, action, value}，op：add | leave | pet | quitAll | hide | show | appSet（action = 哪一項）| checkUpdate
  指令列 → 負責人：cli {cmd: show | toggle | quit}
  負責人 → 別的：roster {leader, pets: [{id, index, name, mode, online}]}；cmd {rid, action: mode | rename | dismiss, value}；
                 signal {what: hide | show | quit}；app {}；handoff {next}；sessions {states}；reply {rid, ok, error}

api 是桌寵（Pet）：hub_info() → {name, mode}；hub_apply(action, value)；hub_roster_changed()；hub_notice(text)；
hub_signal(what)（藏 / 出 / 一起走，負責人自己也走這裡）；hub_app_changed()（共用設定變了，重讀）；
別的幾隻還要 hub_sessions(states)（負責人掃到的工作階段狀態）；
負責人還要 hub_check_update()（別的幾隻點了「現在檢查」）、hub_launch(id, mode, join)、hub_running(id)、hub_leaving()、hub_toggle()、hub_user_quit()（記下從選單退出過）、hub_leave_self()；
別的幾隻還要 hub_try_lead()（搶負責人鎖，搶到就當負責人，返回 True）、hub_main_lost()（沒人負責了，跟著走）。
"""
import itertools
import json
import math
import os
import secrets
import socket
import time

from gi.repository import GLib

from . import store

ACTIONS = ("mode", "rename", "dismiss")


def hub_path():
    return store.RUN / "pets.sock"


def stop_path():
    return store.RUN / "stopping"


def stopping():
    """「全部退出」過、使用者還沒手動開啟（2026-11-27 Codex 複審：原來 30 秒後就放行，來得更晚的又會把大家叫回來）"""
    return stop_path().exists()


def clear_stopping():
    try:
        os.unlink(stop_path())
    except OSError:
        pass


def valid_session(s):
    """一條工作階段狀態能不能用：工作階段編號是非空字串、時間戳是有限的數字（不是 True / False，也不是 NaN、Infinity——
    Python 讀 JSON 會把它們當數字收下，跟誰比都不對，既淘汰不掉也分不出新舊）。壞記錄只跳過那一條，不拖累整批"""
    ts = s.get("ts") if isinstance(s, dict) else None
    return (isinstance(s, dict) and isinstance(s.get("sid"), str) and s["sid"] != ""
            and isinstance(ts, (int, float)) and not isinstance(ts, bool) and math.isfinite(ts))


class SessionBook:
    """工作階段編號 → 最近的狀態，只留 10 分鐘內的。負責人用它給新報到的補一份完整的，每隻桌寵用它在網頁重新載入時重放
    （2026-11-27 收攏：原來負責人、桌寵各寫了一份同樣的合併 / 過期）"""

    KEEP_S = 600

    def __init__(self):
        self.by_sid = {}

    def merge(self, states):
        """收下一批：壞記錄跳過，同一個工作階段留新的，過期的扔掉。返回收下的（原樣順序）"""
        good = [s for s in states if valid_session(s)]
        for st in good:
            old = self.by_sid.get(st["sid"])
            if not old or old["ts"] <= st["ts"]:
                self.by_sid[st["sid"]] = st
        cutoff = time.time() - self.KEEP_S
        self.by_sid = {k: v for k, v in self.by_sid.items() if v["ts"] >= cutoff}
        return good

    def values(self):
        return list(self.by_sid.values())

    def __iter__(self):
        return iter(self.by_sid)

    def __len__(self):
        return len(self.by_sid)


class PetAdds:
    """新加桌寵的幾種情況都在這一處（2026-11-27 收攏：原來散在 adding / cancelled 兩張表和好幾處判斷裡）。
    一個編號要麼空著，要麼是下面兩種之一：
      等報到：叫出來了，手上有這次新增的暗號和回話。報到、暗號對上 → confirm 交出回話，負責人這時才寫名單；
              暗號對不上（取消前叫出來、來晚了的舊程序）→ 叫它走，這一次照舊等著
      暫留：叫出來過但沒加成（等不到、取消），舊程序可能還在啟動、還沒拿到這個編號的鎖，hold 秒內先不再用，過了自然空出來
    等報到 → 沒成（起不來 / 等不到 / 取消）：end 交出回話；起不來的根本沒有程序，不用暫留。
    每次新增的暗號不同：超時只去掉自己那一次，同一個編號後來又加的一次不受影響"""

    def __init__(self):
        self.waiting = {}   # 編號 → (暗號, 回話)
        self.held = {}      # 編號 → 什麼時候沒加成（monotonic 秒）

    def __contains__(self, pid):
        return pid in self.waiting

    def ids(self):
        return list(self.waiting)

    def free(self, pid, now, hold):
        return pid not in self.waiting and now - self.held.get(pid, -1e9) >= hold

    def begin(self, pid, reply):
        token = secrets.token_hex(6)   # 隨機的：換了負責人也不會和舊程序手上的撞上
        self.waiting[pid] = (token, reply)
        return token

    def token(self, pid):
        return self.waiting[pid][0] if pid in self.waiting else None

    def confirm(self, pid):
        return self.waiting.pop(pid)[1]

    def end(self, pid, token, hold, now):
        """這一次沒成：交出回話。token 不是現在這一次的（編號又被加了一次）返回 None，什麼都不動"""
        current = self.waiting.get(pid)
        if not current or current[0] != token:
            return None
        del self.waiting[pid]
        if hold:
            self.held[pid] = now
        return current[1]


def send_cli(cmd, path=None):
    """指令列（--show / --toggle / --quit、再次開啟）交給負責人；沒有負責人返回 False"""
    s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    try:
        s.settimeout(2)
        s.connect(str(path or hub_path()))
        s.sendall((json.dumps({"type": "cli", "cmd": cmd}) + "\n").encode())
        return True
    except OSError:
        return False
    finally:
        s.close()


class Link:
    """一條連線：收到的一行一條 JSON 交給 on_msg(link, msg)，斷了調 on_close(link)。都在主迴圈裡調"""

    def __init__(self, sock, on_msg, on_close):
        self.sock, self.on_msg, self.on_close = sock, on_msg, on_close
        self.buf, self.closed, self.id, self.bye = b"", False, None, False
        sock.settimeout(2)   # 只在讀得到時才讀；寫的時候最多等 2 秒，對面卡死就當斷了
        self.watch = GLib.io_add_watch(sock.fileno(), GLib.PRIORITY_DEFAULT, GLib.IO_IN | GLib.IO_HUP | GLib.IO_ERR, self._ready)

    def _ready(self, _fd, _cond):
        try:
            data = self.sock.recv(65536)
        except (BlockingIOError, socket.timeout):
            return True
        except OSError:
            data = b""
        if not data:
            self.close()
            return False
        self.buf += data
        while not self.closed and b"\n" in self.buf:
            line, self.buf = self.buf.split(b"\n", 1)
            try:
                msg = json.loads(line)
            except ValueError:
                continue
            if isinstance(msg, dict):
                self.on_msg(self, msg)
        return not self.closed

    def send(self, msg):
        if self.closed:
            return
        try:
            self.sock.sendall((json.dumps(msg, ensure_ascii=False) + "\n").encode())
        except OSError:
            self.close()

    def close(self):
        if self.closed:
            return
        self.closed = True
        if GLib.main_context_default().find_source_by_id(self.watch):
            GLib.source_remove(self.watch)
        try:
            self.sock.close()
        except OSError:
            pass
        self.on_close(self)


def _pet_settings(pid):
    f = store.DATA / "settings.json" if pid == "main" else store.DATA / "pets" / pid / "settings.json"
    return store.read_json(f) or {}


def _info(name, mode):
    return {"name": name if isinstance(name, str) else "", "mode": "desktop" if mode == "desktop" else "claude"}


def _info_from_settings(s):
    names = s.get("names") if isinstance(s.get("names"), dict) else {}
    return _info(names.get("claude"), s.get("mode"))


class HubServer:
    """負責人這一頭：名單的唯一主人，轉發指令、廣播名單和訊號"""

    RELAUNCH_MS, RELAUNCH_LIMIT, RELAUNCH_WINDOW_S = 3000, 3, 600
    ADD_WAIT_MS = 30000   # 新加的那隻多久沒報到就算沒成
    ROSTER_RETRY_MS = 1000   # 名單讀不到時多久再讀

    def __init__(self, api, path=None, self_id=None, sessions=None):
        self.api, self.path = api, path or hub_path()
        self.self_id = self_id or store.pet_id
        self.relaunched = {}   # 編號 → 最近幾次叫回來的時間（秒）
        self.clients = {}    # 編號 → Link（已經報過到的）
        self.info = {}       # 編號 → {name, mode}（報上來的）
        self.pending = {}    # 轉發出去的編號 → (回話函式, 超時計時器)
        self.rids = itertools.count(1)
        self.srv = None
        self.closed = False
        self.stopping = False   # 全部退出了：再來報到的叫它走
        self.sessions = sessions if sessions is not None else SessionBook()   # 桌寵自己那一份（一個程序只留一份）：新報到的先拿到一份完整的
        self.adds = PetAdds()           # 新加、還沒報到的；報到了才寫進名單
        self._broadcasting = self._again = False
        # 名單：負責人是它唯一的主人，以記憶體裡這份為準，pets.json 只是存下來下次用的。存成功了才換（2026-11-27 Codex 複審：
        # 原來一次操作裡讀好幾次檔案，前後讀到的不一定是同一份）
        self.pets = []
        self.roster_known = False   # 讀到過名單了。沒讀到之前不判斷誰該走、不改名單
        self.load_roster()

    def load_roster(self):
        """從 pets.json 讀名單：當上負責人時一次（上一任走之前已經存好）；測試裡改了檔案後也用它。
        讀不到（上一任剛好在寫、檔案壞了）不當成空名單：先連著重試幾次，還不行就隔一會兒再讀，讀到之前誰也不叫走、名單也不改"""
        for _ in range(5):
            ids = store.try_roster()
            if ids is not None:
                self.pets, self.roster_known = ids, True
                return
            time.sleep(0.04)
        store.log("讀不到多開名單，先不判斷誰該走，過一會兒再讀")
        GLib.timeout_add(self.ROSTER_RETRY_MS, self._retry_roster)

    def _retry_roster(self):
        if self.closed or self.roster_known:
            return False
        ids = store.try_roster()
        if ids is None:
            return True   # 接著等
        self.pets, self.roster_known = ids, True
        store.log("讀到多開名單了")
        # 讀不到時先收下的幾隻：現在能判斷了，不在名單上的叫它走；名單上沒在跑的叫回來
        for pid, link in list(self.clients.items()):
            if pid not in self.pets:
                link.send({"type": "cmd", "rid": 0, "action": "dismiss", "value": ""})
        self.adopt()
        self.broadcast_roster()
        return False

    def save_roster(self, pets):
        try:
            store.save_roster(pets)
        except OSError as e:
            store.log("儲存多開名單失敗: " + str(e))
            return False
        self.pets = pets
        return True

    def start(self):
        store.RUN.mkdir(parents=True, exist_ok=True)
        try:   # 拿著負責人鎖才會到這裡：留下的舊 socket 檔案是上一任的
            os.unlink(self.path)
        except OSError:
            pass
        srv = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        srv.bind(str(self.path))
        os.chmod(self.path, 0o600)
        srv.listen(8)
        srv.setblocking(False)
        self.srv = srv
        self.watch = GLib.io_add_watch(srv.fileno(), GLib.PRIORITY_DEFAULT, GLib.IO_IN, self._accept)
        for f in (store.DATA / "pets-signal",):   # 原來的訊號檔案用不到了
            try:
                f.unlink()
            except OSError:
                pass

    def close(self):
        if self.closed:
            return
        self.closed = True
        if self.srv:
            if GLib.main_context_default().find_source_by_id(self.watch):
                GLib.source_remove(self.watch)
            self.srv.close()
            try:
                os.unlink(self.path)
            except OSError:
                pass
        for link in list(self.clients.values()):
            link.close()

    def _accept(self, *_):
        if self.closed:
            return False
        try:
            conn, _ = self.srv.accept()
        except OSError:
            return True
        Link(conn, self._on_msg, self._on_close)
        return True

    # ---- 名單 ----
    def members(self):
        """名單上的，加上新加、還沒報到的（排在後面）"""
        return self.pets + [i for i in self.adds.ids() if i not in self.pets]

    def roster(self, self_id=None):
        self_id = self_id or self.self_id
        out = []
        for n, pid in enumerate(self.members(), 1):
            if pid == self.self_id:
                info = self.api.hub_info()
            else:
                info = self.info.get(pid) or _info_from_settings(_pet_settings(pid))
            out.append({"id": pid, "index": n, "self": pid == self_id, "name": info["name"], "mode": info["mode"],
                        "online": pid == self.self_id or pid in self.clients})
        return out

    def broadcast_roster(self):
        # 發的時候某一隻斷了，會在這一輪裡面又要發一份（標它離線）；外面這一輪接著發的還是舊的（標它線上），
        # 大家最後收到的就是舊名單（2026-11-27 Codex 複審）。所以裡面那次只記一筆，這一輪發完再按最新的補發
        if self._broadcasting:
            self._again = True
            return
        self._broadcasting = True
        try:
            while True:
                self._again = False
                pets = [{k: v for k, v in p.items() if k != "self"} for p in self.roster()]
                for link in list(self.clients.values()):
                    link.send({"type": "roster", "leader": self.self_id, "pets": pets})
                if not self._again:
                    break
        finally:
            self._broadcasting = False
        self.api.hub_roster_changed()

    def signal(self, what):
        """藏 / 出 / 一起走：發給連著的幾隻，負責人自己也照做"""
        for link in list(self.clients.values()):
            link.send({"type": "signal", "what": what})
        self.api.hub_signal(what)

    def report(self):
        """負責人自己的名字 / 待在哪變了"""
        self.broadcast_roster()

    def tell_app_changed(self):
        """共用的東西變了（app.json、檢查更新的結果）：叫連著的幾隻重讀"""
        for link in list(self.clients.values()):
            link.send({"type": "app"})

    def share_sessions(self, changed):
        """負責人掃到的工作階段狀態變化：記下來（新報到的先拿到一份完整的），發給連著的幾隻。返回收下的（壞記錄跳過）"""
        changed = self.sessions.merge(changed)
        if changed:
            for link in list(self.clients.values()):
                link.send({"type": "sessions", "states": changed})
        return changed

    # ---- 連著的那幾只、指令列發來的 ----
    def _on_msg(self, link, msg):
        if self.closed:   # 關了以後才排到的訊息：不收
            link.close()
            return
        t = msg.get("type")
        if t == "cli":
            self.cli(msg.get("cmd"))
            link.close()
        elif t == "hello":
            pid = msg.get("id")
            if not store.valid_pet_id(pid) or pid == self.self_id:
                link.close()
                return
            if self.stopping:   # 大家正在一起走：晚到的也跟著走
                link.send({"type": "signal", "what": "quit"})
                return
            if pid in self.adds:
                if msg.get("join") != self.adds.token(pid):   # 取消前叫出來的舊程序來晚了：不是這一次的，叫它走
                    link.send({"type": "cmd", "rid": 0, "action": "dismiss", "value": ""})
                    return
                if not self._confirm_add(pid, link):
                    return
            if self.roster_known and pid not in self.pets:   # 已經被送走（名單還沒讀到：先收下，讀到了再判斷）（還沒出來時就送走了）：叫它走
                link.send({"type": "cmd", "rid": 0, "action": "dismiss", "value": ""})
                return
            old = self.clients.get(pid)
            if old and old is not link:
                old.close()
            link.id = pid
            self.clients[pid] = link
            self.info[pid] = _info(msg.get("name"), msg.get("mode"))
            self.broadcast_roster()
            if self.sessions:   # 新報到、斷線重連：先給一份完整的工作階段狀態
                link.send({"type": "sessions", "states": list(self.sessions.values())})
        elif t == "state" and link.id:
            self.info[link.id] = _info(msg.get("name"), msg.get("mode"))
            self.broadcast_roster()
        elif t == "req" and link.id:
            rid = msg.get("rid")
            self.request(msg.get("op"), msg.get("id"), msg.get("action"), msg.get("value"),
                         lambda ok, error="": link.send({"type": "reply", "rid": rid, "ok": ok, "error": error}),
                         sender=link.id)
        elif t == "bye":
            link.bye = True
        elif t == "done":
            p = self.pending.pop(msg.get("rid"), None)
            if p:
                GLib.source_remove(p[1])
                p[0](True)

    def _on_close(self, link):
        if link.id and self.clients.get(link.id) is link:
            del self.clients[link.id]
            self.info.pop(link.id, None)
            if not self.closed:
                self.broadcast_roster()
                if not link.bye:   # 沒說再見就斷了：崩潰、被殺
                    store.log(f"{link.id} 號沒打招呼就不見了，等一下叫它回來")
                    self.relaunch_later(link.id)

    def adopt(self):
        """剛接手：名單上沒在跑的（比如崩潰的上一任）叫回來。名單還沒讀到：讀到時再叫"""
        if not self.roster_known:
            return
        for pid in self.pets:
            if pid != self.self_id:
                self.relaunch_later(pid)

    def relaunch_later(self, pid):
        def go():
            if (self.closed or self.stopping or stopping() or self.api.hub_leaving()
                    or pid not in self.pets or self.api.hub_running(pid)):
                return False
            now = GLib.get_monotonic_time() / 1e6
            recent = [t for t in self.relaunched.get(pid, []) if now - t < self.RELAUNCH_WINDOW_S]
            if len(recent) >= self.RELAUNCH_LIMIT:
                store.log(f"{pid} 號最近反覆退出，先不叫它回來")
                return False
            self.relaunched[pid] = recent + [now]
            self.api.hub_launch(pid, None)
            return False
        GLib.timeout_add(self.RELAUNCH_MS, go)

    def cli(self, cmd):
        if cmd == "show":   # 再次開啟程式、系統匣：大家都出來
            self.signal("show")
        elif cmd == "toggle":   # 隱藏快速鍵
            self.api.hub_toggle()
        elif cmd == "quit":
            self.quit_all()

    def quit_all(self):
        """大家一起走，名單留著下次一起回來；留下記號，正在啟動的那隻別接手再把大家叫回來"""
        self.stopping = True
        try:
            store.RUN.mkdir(parents=True, exist_ok=True)
            stop_path().write_text("")
        except OSError:
            pass
        self.api.hub_user_quit()
        self.signal("quit")

    # ---- 請求（別的幾隻發來的，和負責人自己介面上的，走同一條路）----
    def request(self, op, pid=None, action=None, value=None, reply=None, sender=None):
        reply = reply or (lambda ok, error="": self.api.hub_notice(error) if not ok and error else None)
        sender = sender or self.self_id
        if not self.roster_known and (op in ("add", "leave") or (op == "pet" and action == "dismiss")):
            return reply(False, "還沒讀到多開名單，等一下再試")   # 這幾樣要改名單：沒讀到就改會把別的幾隻沖掉
        ids = self.members()
        if op == "add":
            if len(ids) >= store.MAX_PETS:
                return reply(False, f"已經有 {len(ids)} 只了，家裡住不下啦")
            # 剛送走的那隻還在揮手、佔著它的編號：跳過還在跑的編號，不然新程序拿不到鎖、起不來；都被佔著就先不加
            now = time.monotonic()
            new = store.free_pet_id(lambda i: i not in ids and not self.api.hub_running(i)
                                    and self.adds.free(i, now, self.ADD_WAIT_MS / 1000))
            if not new:
                return reply(False, "剛送走的那隻還在揮手，等它走了再試")
            if new != "main":   # 這個編號以前用過、又送走了：舊設定不留給新來的（main 的設定在最上層，不刪）
                try:
                    (store.DATA / "pets" / new / "settings.json").unlink()
                except OSError:
                    pass
            mode = "desktop" if value == "desktop" else "claude"
            token = self.adds.begin(new, reply)   # 報到了才寫進名單、才回話
            # 它連上來報到之前名單就先按要它待的地方顯示（不然先顯示成預設的 Claude 視窗裡，報到後才跳成桌面上）
            self.info[new] = _info("", mode)
            if not self.api.hub_launch(new, mode, token):
                self._end_add(new, token, "沒能叫出新的一隻", reserve=False)
                return None
            self.broadcast_roster()

            def timeout():   # 這一次等不到它報到：只去掉這一次（同一個編號後來又加了一次，那是另一次，不碰）
                if not self.closed:
                    self._end_add(new, token, "新的一隻沒能出來，名額騰出來了")
                return False

            GLib.timeout_add(self.ADD_WAIT_MS, timeout)
            return None   # 等它報到再回話
        if op == "leave":   # 選單裡的「退出」：只走發請求的這一隻
            return reply(True) if self.leave([sender]) else reply(False, "沒能記下名單，先沒走")
        if op == "quitAll":
            reply(True)
            return self.quit_all()
        if op in ("hide", "show"):
            self.signal(op)
            return reply(True)
        if op == "appSet":   # 改一項共用設定：只有負責人寫 app.json，寫成了才叫大家重讀
            ok, error = store.set_app(action, value)
            if not ok:
                return reply(False, error)
            self.tell_app_changed()
            self.api.hub_app_changed()
            return reply(True)
        if op == "checkUpdate":   # 設定裡「現在檢查」：負責人去問（見 update.py）
            self.api.hub_check_update()
            return reply(True)
        if op != "pet" or action not in ACTIONS or pid not in ids:
            return reply(False, "這一隻已經不在了")
        if pid in self.adds:   # 還在出來的路上
            if action != "dismiss":
                return reply(False, "那一隻還沒出來，等一下再試")
            self._end_add(pid, self.adds.token(pid), "這次新增取消了")
            return reply(True)
        if action == "dismiss":
            return reply(True) if self.leave([pid]) else reply(False, "沒能記下名單，先沒送走")
        if pid == self.self_id:
            self.api.hub_apply(action, value)
            return reply(True)
        link = self.clients.get(pid)
        if not link:
            return reply(False, "那一隻還沒出來，等一下再試")
        rid = next(self.rids)

        def timeout():
            p = self.pending.pop(rid, None)
            if p:
                p[0](False, "那一隻沒有回應")
            return False

        self.pending[rid] = (lambda ok, error="": reply(ok, error), GLib.timeout_add(5000, timeout))
        link.send({"type": "cmd", "rid": rid, "action": action, "value": value if isinstance(value, str) else ""})

    def _end_add(self, pid, token, error, reserve=True):
        """這一次新增沒成（起不來、等不到、取消）：去掉、回話；不是這一次（編號又被加了一次）就不碰。沒寫過名單，不用改檔案。
        reserve：叫出來過的（取消、等不到）編號先空一陣——那個程序可能還在啟動；根本沒起來的不用留（2026-11-27 Codex 複審）"""
        reply = self.adds.end(pid, token, reserve, time.monotonic())
        if not reply:
            return
        if pid not in self.clients:
            self.info.pop(pid, None)
        store.log(f"{pid} 號沒加成：{error}")
        reply(False, error)
        self.broadcast_roster()

    def _confirm_add(self, pid, link):
        """新加的那隻報到了：這時才寫進名單、才回成功。寫不進去就說沒成，叫它走"""
        reply = self.adds.confirm(pid)
        if not self.save_roster([i for i in self.pets if i != pid] + [pid]):
            link.send({"type": "cmd", "rid": 0, "action": "dismiss", "value": ""})
            self.info.pop(pid, None)
            reply(False, "沒能記下名單，新的一隻先走了")
            self.broadcast_roster()
            return False
        reply(True)
        return True

    def leave(self, pids):
        """這幾隻從名單裡去掉並揮手走（連著的告訴它，沒連著的等它報到時再叫它走）。負責人自己也在裡面：交給名單上的下一隻"""
        keep = [i for i in self.pets if i not in pids]
        if not self.save_roster(keep):   # 沒記下來就先不走：不然下次開啟又會把它叫回來
            return False
        if not keep:   # 最後一隻也走了：之後 Claude 先不把她叫出來
            self.api.hub_user_quit()
        for pid in pids:
            link = self.clients.get(pid)
            if link:
                link.send({"type": "cmd", "rid": 0, "action": "dismiss", "value": ""})
        self.broadcast_roster()
        if self.self_id in pids:
            for link in list(self.clients.values()):
                link.send({"type": "handoff", "next": keep[0] if keep else None})
            self.api.hub_leave_self()   # 放開負責人鎖、關掉連線，再揮手走
        return True


class HubClient:
    """不是負責人的那幾只：連著負責人，名單以它發來的為準；負責人沒了按名單順序接手"""

    RETRY_MS, STEP_MS = 300, 2000
    START_WAIT_MS, LOST_WAIT_MS = 15000, 6000

    def __init__(self, api, path=None, self_id=None, join=None):
        self.api, self.path = api, path or hub_path()
        self.self_id = self_id or store.pet_id
        self.join = join if join is not None else store.join_token
        self.link = None
        self.pets = []           # 負責人最近發來的名單
        self.leader = None       # 現在的負責人是誰
        self.successor = None    # 負責人走之前說的下一任
        self.waiting = {}        # 請求編號 → 回話函式
        self.rids = itertools.count(1)
        self.leaving = False
        self.lost_since = None   # 斷開（或還沒連上）是從什麼時候（毫秒）開始的
        self.ever_connected = False
        self.timer = None

    def start(self):
        self._search()

    def _search(self):
        """連負責人；連不上就按名單順序看輪不輪到自己接手"""
        if self.leaving or self.timer:
            return
        self.lost_since = GLib.get_monotonic_time() // 1000
        self.timer = GLib.timeout_add(1, self._try)

    def _rank(self):
        """我排第幾個接手（0 = 馬上），不在候選裡返回 None"""
        if self.pets:
            order = [p["id"] for p in self.pets if p.get("id") != self.leader and p.get("online", True)]
        else:   # 剛啟動、還沒拿到名單：按名單檔案，負責人多半排在前面
            order = [i for i in store.roster() if i != self.leader]
        if self.successor in order:
            order.remove(self.successor)
            order.insert(0, self.successor)
        return order.index(self.self_id) if self.self_id in order else None

    def _try(self):
        self.timer = None
        if self.leaving:
            return False
        if self._connect():
            return False
        waited = GLib.get_monotonic_time() // 1000 - self.lost_since
        if stopping():   # 大家剛一起退出：不接手、不把大家叫回來，跟著走
            store.log("大家剛一起退出了，跟著走")
            self.leaving = True
            self.api.hub_main_lost()
            return False
        rank = self._rank()
        if rank is not None and waited >= rank * self.STEP_MS and self.api.hub_try_lead():
            store.log("接手當負責人")
            self.leaving = True   # 這一頭不用了，桌寵已經換成負責人那一頭
            return False
        limit = (self.LOST_WAIT_MS if self.ever_connected else self.START_WAIT_MS) + (rank or 0) * self.STEP_MS
        if waited >= limit:
            store.log("找不到負責人，跟著退出")
            self.leaving = True
            self.api.hub_main_lost()
            return False
        self.timer = GLib.timeout_add(self.RETRY_MS, self._try)
        return False

    def _connect(self):
        s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        try:
            s.settimeout(2)
            s.connect(str(self.path))
        except OSError:
            s.close()
            return False
        self.link = Link(s, self._on_msg, self._on_close)
        self.ever_connected = True
        info = self.api.hub_info()
        self.link.send({"type": "hello", "id": self.self_id, "name": info["name"], "mode": info["mode"],
                        "join": self.join})
        return True

    def close(self):
        """正常走：先跟負責人說再見（沒說就斷的會被叫回來）"""
        self.leaving = True
        if self.timer:
            GLib.source_remove(self.timer)
            self.timer = None
        link = self.link   # 發再見時對面可能已經斷了（斷開處理會把 self.link 清掉），先拿住
        if link:
            link.send({"type": "bye"})
            link.close()

    def _on_close(self, link):
        if link is not self.link:
            return
        self.link = None
        for done in self.waiting.values():
            done(False, "和負責人斷開了")
        self.waiting.clear()
        self._search()

    def _on_msg(self, link, msg):
        t = msg.get("type")
        if t == "roster" and isinstance(msg.get("pets"), list):
            self.pets = [p for p in msg["pets"] if isinstance(p, dict)]
            self.leader = msg.get("leader")
            self.successor = None
            self.api.hub_roster_changed()
        elif t == "cmd" and msg.get("action") in ACTIONS:
            if msg["action"] == "dismiss":
                self.leaving = True
            self.api.hub_apply(msg["action"], msg.get("value"))
            if msg.get("rid"):
                link.send({"type": "done", "rid": msg["rid"]})
        elif t == "signal" and msg.get("what") in ("hide", "show", "quit"):
            if msg["what"] == "quit":
                self.leaving = True
            self.api.hub_signal(msg["what"])
        elif t == "app":
            self.api.hub_app_changed()
        elif t == "sessions" and isinstance(msg.get("states"), list):
            self.api.hub_sessions([s for s in msg["states"] if isinstance(s, dict)])
        elif t == "handoff":
            self.successor = msg.get("next")
        elif t == "reply":
            done = self.waiting.pop(msg.get("rid"), None)
            if done:
                done(bool(msg.get("ok")), msg.get("error") or "")

    def roster(self, self_id=None):
        self_id = self_id or self.self_id
        if not self.pets:   # 還沒連上：至少列出自己
            info = self.api.hub_info()
            return [{"id": self_id, "index": 1, "self": True, "name": info["name"], "mode": info["mode"], "online": True}]
        return [dict(p, self=p.get("id") == self_id) for p in self.pets]

    def report(self):
        """自己的名字 / 待在哪變了：報給負責人（它再廣播名單）"""
        if self.link:
            info = self.api.hub_info()
            self.link.send({"type": "state", "name": info["name"], "mode": info["mode"]})

    def request(self, op, pid=None, action=None, value=None, reply=None):
        reply = reply or (lambda ok, error="": self.api.hub_notice(error) if not ok and error else None)
        if not self.link:
            return reply(False, "正在換負責人，等一下再試")
        rid = next(self.rids)
        self.waiting[rid] = reply
        self.link.send({"type": "req", "rid": rid, "op": op, "id": pid, "action": action,
                        "value": value if isinstance(value, str) else ""})
