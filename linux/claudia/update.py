"""檢查更新（2026-11-28 使用者定：預設開，只提醒、不自動下載）。Windows 版是 app/src/UpdateCheck.cs，兩邊規則一樣。

只向 GitHub 問一句「最新發布的版本號是多少」（releases/latest），不帶任何使用者資訊，不上傳資料。
由負責人做（一台電腦只問一次）：一天最多一次，當上負責人一分鐘後才第一次問；設定「關於」裡可以「現在檢查」。
結果記在資料目錄的 update.json：{checkedAt 上次問的時間（秒）, latest 最新版本號, url 下載頁, error 上次沒問成的原因,
notified 已經讓她說過的版本}。每隻的設定頁都讀這個檔案顯示；有新版本時負責人讓她在氣泡裡說一次（同一個版本只說一次）。
"""
import json
import threading
import urllib.request

from . import store

# 總開關。這個 repo 是 claudia-pet 的 zh-TW fork，自己沒有發布 release；API 指的還是上游，
# 上游一發新版就會叫使用者去下載上游（簡體）版本，所以先關掉：不問 GitHub、不說話、設定頁不顯示檢查更新。
# 以後這個 fork 自己發 release 時，把 API / RELEASES_PAGE 改成這個 repo 再打開
ENABLED = False
API = "https://api.github.com/repos/kirito1207/claudia-pet/releases/latest"
RELEASES_PAGE = "https://github.com/kirito1207/claudia-pet/releases/latest"
INTERVAL_S, FIRST_DELAY_S = 24 * 3600, 60


def _parts(v):
    v = str(v or "").strip().lstrip("vV")
    for sep in "-+ ":
        v = v.split(sep, 1)[0]
    parts = v.split(".")
    if not parts or len(parts) > 4 or not all(p.isdigit() for p in parts):
        return None
    return [int(p) for p in parts]


def newer(latest, current):
    """latest 比 current 新：按「數字.數字.數字」比，前面的 v、後面的 -beta 之類不看；認不出來的不算新"""
    a, b = _parts(latest), _parts(current)
    if a is None or b is None:
        return False
    n = max(len(a), len(b))
    return a + [0] * (n - len(a)) > b + [0] * (n - len(b))


def parse(text):
    """從 GitHub 的回答裡取 (版本號, 下載頁)；認不出來返回 None"""
    try:
        d = json.loads(text)
    except ValueError:
        return None
    tag = d.get("tag_name") if isinstance(d, dict) else None
    if not isinstance(tag, str) or _parts(tag) is None:
        return None
    url = d.get("html_url")
    if not (isinstance(url, str) and url.startswith("https://github.com/")):
        url = RELEASES_PAGE
    return tag.strip().lstrip("vV"), url


def state_file():
    return store.DATA / "update.json"


def load():
    return store.read_json(state_file()) or {}


def save(state):
    try:
        store.write_json(state_file(), state)
    except OSError as e:
        store.log("記不下檢查更新的結果: " + str(e))


def fetch(done):
    """背景執行緒問一次 GitHub，問完在那個執行緒上調 done(release, error)：release 是 (版本, 下載頁) 或 None。
    呼叫方自己回主執行緒（GLib.idle_add）"""
    def run():
        try:
            req = urllib.request.Request(API, headers={"User-Agent": "claudia-pet",   # GitHub 要求帶；只寫程式名，不帶使用者資訊
                                                       "Accept": "application/vnd.github+json"})
            with urllib.request.urlopen(req, timeout=15) as r:
                release = parse(r.read(1_000_000).decode("utf-8", "replace"))
            done(release, None if release else "沒認出最新版本號")
        except Exception as e:   # 網路、證書、HTTP 錯誤都一樣：記下原因，下次再問
            code = getattr(e, "code", None)
            done(None, f"GitHub 回了 {code}" if code else f"沒連上 GitHub（{e}）")
    threading.Thread(target=run, daemon=True, name="update-check").start()


def for_page(checking):
    """給設定頁的一份：最新版本、比現在的新不新、下載頁、上次什麼時候問的、上次沒問成的原因、正在問"""
    d = load()
    latest = d.get("latest") if isinstance(d.get("latest"), str) else None
    return {"enabled": ENABLED, "latest": latest, "newer": bool(latest and newer(latest, store.version())),
            "url": d.get("url") if isinstance(d.get("url"), str) else RELEASES_PAGE,
            "checkedAt": d.get("checkedAt") if isinstance(d.get("checkedAt"), (int, float)) else 0,
            "error": d.get("error") if isinstance(d.get("error"), str) else None, "checking": checking}
