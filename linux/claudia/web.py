"""網頁控制元件：Qt WebEngine（Chromium 核心，和 Windows 版的 WebView2 同一個核心）。

2026-11-27 從 WebKitGTK 換過來：這臺虛擬機器上實測，WebKitGTK 經 GStreamer 解透明 VP9 時好時壞（派任務每次失敗）、
連著換影片會整頁卡死，同一個頁面播影片 CPU 23～28%；Qt WebEngine 32/32、157 段連播都正常，CPU 5～6%。

- 自訂協議 claudia://：app 主機給安裝目錄/web 裡的網頁，data 主機給資料目錄裡的立繪和影片（規則見 store.resolve_sprite）。
  只在這兩個地址裡導航，外部網頁一律不開。
- 網頁裡的 window.chrome.webview.postMessage(…) 是 WebView2 的介面：注入一個同名的墊片，經 console 訊息轉給外殼
  （帶一個不會和普通記錄檔撞上的字首；不用 QWebChannel，免得網頁一載入就發訊息時通道還沒連上）。
- 協議要在 QApplication 之前註冊：main.py 啟動時先調 register_scheme()。
"""
import json
import mimetypes
import os
from urllib.parse import unquote

from PySide6.QtCore import QBuffer, QByteArray, QIODevice, Qt, QUrl
from PySide6.QtGui import QColor
from PySide6.QtWebEngineCore import (QWebEnginePage, QWebEngineProfile, QWebEngineScript, QWebEngineSettings,
                                     QWebEngineUrlRequestJob, QWebEngineUrlScheme, QWebEngineUrlSchemeHandler)
from PySide6.QtWebEngineWidgets import QWebEngineView

from . import store

_PREFIX = "\u0001claudia-msg:"
_SHIM = """
(function () {
  if (window.chrome && window.chrome.webview) return;
  window.chrome = window.chrome || {};
  window.chrome.webview = {
    postMessage: function (m) { try { console.debug('%s' + JSON.stringify(m)); } catch (e) {} }
  };
})();
""" % _PREFIX.replace("\u0001", "\\u0001")


def register_scheme():
    """claudia:// 當安全、可跨主機讀取（網頁在 app 主機、素材在 data 主機，影片要 fetch 成 blob）的本地協議。QApplication 之前調"""
    s = QWebEngineUrlScheme(store.SCHEME.encode())
    s.setSyntax(QWebEngineUrlScheme.Syntax.Host)
    s.setFlags(QWebEngineUrlScheme.Flag.SecureScheme | QWebEngineUrlScheme.Flag.LocalAccessAllowed
               | QWebEngineUrlScheme.Flag.CorsEnabled | QWebEngineUrlScheme.Flag.FetchApiAllowed
               | QWebEngineUrlScheme.Flag.ContentSecurityPolicyIgnored)
    QWebEngineUrlScheme.registerScheme(s)


class _Scheme(QWebEngineUrlSchemeHandler):
    def requestStarted(self, job):
        url = job.requestUrl()
        try:
            host, path = url.host(), unquote(url.path())
            if host == store.APP_HOST:
                root = (store.INSTALL / "web").resolve()
                full = (root / path.lstrip("/")).resolve()
                if root not in full.parents or not full.is_file():
                    return job.fail(QWebEngineUrlRequestJob.Error.UrlNotFound)
                mime = "text/javascript" if full.suffix == ".js" else (mimetypes.guess_type(full.name)[0] or "application/octet-stream")
                return self._reply(job, full.read_bytes(), mime)
            if host == store.DATA_HOST:
                hit = store.resolve_sprite(path)
                if hit is None or not hit[0].is_file():
                    return job.fail(QWebEngineUrlRequestJob.Error.UrlNotFound)
                return self._reply(job, hit[0].read_bytes(), hit[1])
            job.fail(QWebEngineUrlRequestJob.Error.UrlNotFound)
        except Exception as e:  # 漏出去的異常會讓請求一直掛著
            store.log(f"讀取 {url.toString()} 失敗: {e}")
            try:
                job.fail(QWebEngineUrlRequestJob.Error.RequestFailed)
            except Exception:
                pass

    @staticmethod
    def _reply(job, data, mime):
        # 網頁在 claudia://app、素材在 claudia://data，不同源：fetch 要響應裡帶 Access-Control-Allow-Origin（Qt 6.6 起能加響應頭）
        if hasattr(job, "setAdditionalResponseHeaders"):
            try:
                job.setAdditionalResponseHeaders({QByteArray(b"Access-Control-Allow-Origin"): QByteArray(b"*")})
            except Exception:
                pass
        buf = QBuffer(parent=job)
        buf.setData(QByteArray(data))
        buf.open(QIODevice.OpenModeFlag.ReadOnly)
        job.reply(mime.encode(), buf)


_profile = None
_handler = None


def profile():
    """所有網頁共用一個配置（同一個程序裡的桌寵頁和設定頁）；本地儲存放在這一隻自己的目錄裡"""
    global _profile, _handler
    if _profile is not None:
        return _profile
    base = str(store.webview_dir())
    _profile = QWebEngineProfile("claudia-" + store.pet_id if getattr(store, "pet_id", None) else "claudia")
    _profile.setPersistentStoragePath(base)
    _profile.setCachePath(os.path.join(base, "cache"))
    _handler = _Scheme()
    _profile.installUrlSchemeHandler(store.SCHEME.encode(), _handler)
    shim = QWebEngineScript()
    shim.setName("claudia-shim")
    shim.setSourceCode(_SHIM)
    shim.setInjectionPoint(QWebEngineScript.InjectionPoint.DocumentCreation)
    shim.setWorldId(QWebEngineScript.ScriptWorldId.MainWorld)
    shim.setRunsOnSubFrames(False)
    _profile.scripts().insert(shim)
    return _profile


class _Page(QWebEnginePage):
    def __init__(self, on_message, parent=None):
        super().__init__(profile(), parent)
        self.on_message = on_message

    def javaScriptConsoleMessage(self, level, message, line, source):
        if message.startswith(_PREFIX):
            try:
                msg = json.loads(message[len(_PREFIX):])
            except ValueError:
                return
            if isinstance(msg, dict):
                try:
                    self.on_message(msg)
                except Exception as e:
                    store.log("處理網頁訊息出錯: " + repr(e))
        elif os.environ.get("CLAUDIA_DEBUG"):
            print(f"[網頁] {message} ({source}:{line})", flush=True)

    def acceptNavigationRequest(self, url, nav_type, is_main_frame):
        # 只在自己的頁面裡導航；外部網頁一律不開
        return url.toString().startswith(f"{store.SCHEME}://{store.APP_HOST}/")

    def createWindow(self, _type):
        return None


class WebView(QWebEngineView):
    """沿用原來 WebKitGTK 封裝的幾個方法名，外殼少改：load_uri / set_zoom_level / reload。
    on_started()：開始載入；on_loaded(ok)：載入完；on_crash(reason)：網頁程序掛了"""

    def __init__(self, on_message, transparent=False, parent=None):
        super().__init__(parent)
        page = _Page(on_message, self)
        self.setPage(page)
        self.setContextMenuPolicy(Qt.ContextMenuPolicy.NoContextMenu)   # 不要網頁自帶的右鍵選單
        s = page.settings()
        s.setAttribute(QWebEngineSettings.WebAttribute.PlaybackRequiresUserGesture, False)
        s.setAttribute(QWebEngineSettings.WebAttribute.ShowScrollBars, False)
        if transparent:
            page.setBackgroundColor(QColor(0, 0, 0, 0))
            self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground)
            self.setStyleSheet("background: transparent")
        self.on_started = None
        self.on_loaded = None
        self.on_crash = None
        page.loadStarted.connect(lambda: self.on_started and self.on_started())
        page.loadFinished.connect(lambda ok: self.on_loaded and self.on_loaded(ok))
        page.renderProcessTerminated.connect(lambda status, code: self.on_crash and self.on_crash(f"{status} {code}"))

    def load_uri(self, uri):
        self.setUrl(QUrl(uri))

    def set_zoom_level(self, z):
        self.setZoomFactor(max(0.25, min(5.0, float(z))))

    def reload(self):
        self.page().triggerAction(QWebEnginePage.WebAction.Reload)


def create(on_message, transparent=False):
    """新建一個網頁控制元件。on_message(dict) 收網頁 postMessage 過來的訊息"""
    return WebView(on_message, transparent)


def run_js(view, code):
    if view is None:
        return
    try:
        view.page().runJavaScript(code, 0)
    except Exception as e:
        store.log("JS 出錯: " + str(e))


def eval_js(view, code, callback):
    """執行指令碼並把結果（JSON 能表示的值）交給 callback；出錯交 None。
    結果先在網頁裡 JSON.stringify 再取回，和原來 WebKitGTK 版一樣拿到的是普通的 dict / list / 數字"""
    # 用 eval 執行：表示式、多條語句（除錯指令）都行，取最後一個表示式的值
    wrapped = ("(function(){ try { const v = (0, eval)(" + json.dumps(code) + "); return v === undefined ? null : JSON.stringify(v) }"
               " catch (e) { return JSON.stringify({__error: String(e)}) } })()")

    def done(text):
        value = None
        try:
            value = json.loads(text) if isinstance(text, str) else None
            if isinstance(value, dict) and "__error" in value and len(value) == 1:
                store.log("JS 求值出錯: " + str(value["__error"]))
                value = None
        except Exception as e:
            store.log("JS 求值出錯: " + str(e))
        callback(value)

    try:
        view.page().runJavaScript(wrapped, 0, done)
    except Exception as e:
        store.log("JS 出錯: " + str(e))
        callback(None)
