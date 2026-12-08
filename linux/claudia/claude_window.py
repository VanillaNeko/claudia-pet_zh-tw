"""收 GNOME Shell 擴充功能（linux/gnome-extension/）報來的 Claude 視窗狀態。

Wayland 下桌寵自己看不到 Claude 的視窗：擴充功能在工作階段總線上提供 io.github.kirito1207.ClaudiaPet，
GetState() 給當前狀態，StateChanged(s) 在 Claude 視窗挪動、改大小、最小化、換工作區、被別的視窗蓋住時廣播。
狀態是 JSON：{protocol, found, rect: [x, y, w, h], minimized, onWorkspace, visible, fullscreen, focused, scale, covers: [[x, y, w, h], …]}
擴充功能沒裝、沒啟用、GNOME 版本不認它時，available 是 False，桌寵就待在桌面上。
"""
import json

from gi.repository import Gio, GLib

from . import store

BUS_NAME = "io.github.kirito1207.ClaudiaPet"
OBJECT_PATH = "/io/github/kirito1207/ClaudiaPet"
INTERFACE = "io.github.kirito1207.ClaudiaPet"
EXTENSION_UUID = "claudia-pet@kirito1207.github.io"


def _parse(text):
    try:
        v = json.loads(text)
    except (TypeError, ValueError):
        return None
    return v if isinstance(v, dict) else None


class ClaudeWindowWatch:
    def __init__(self, on_change):
        """on_change(watch)：狀態變了（含擴展出現 / 消失）時調，讀 watch.available、watch.state"""
        self.on_change = on_change
        self.available = False
        self.state = None
        try:
            self.bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
        except GLib.Error as e:
            store.log("連不上工作階段匯流排，跟不了 Claude 視窗: " + e.message)
            self.bus = None
            return
        self.fetch_sync()
        self.bus.signal_subscribe(BUS_NAME, INTERFACE, "StateChanged", OBJECT_PATH, None,
                                  Gio.DBusSignalFlags.NONE, self._on_signal)
        Gio.bus_watch_name_on_connection(self.bus, BUS_NAME, Gio.BusNameWatcherFlags.NONE,
                                         self._on_appeared, self._on_vanished)

    def fetch_sync(self):
        """啟動時先同步問一次：一開始就知道該待在 Claude 視窗裡還是桌面上，不先在別處出現再跳過去"""
        try:
            r = self.bus.call_sync(BUS_NAME, OBJECT_PATH, INTERFACE, "GetState", None, GLib.VariantType("(s)"),
                                   Gio.DBusCallFlags.NO_AUTO_START, 500, None)
            self.state = _parse(r.unpack()[0])
            self.available = self.state is not None
        except GLib.Error:
            self.available, self.state = False, None
        return self.available

    def _changed(self):
        try:
            self.on_change(self)
        except Exception as e:
            store.log("處理 Claude 視窗狀態出錯: " + repr(e))

    def _on_signal(self, _conn, _sender, _path, _iface, _signal, params):
        state = _parse(params.unpack()[0])
        if state is None:
            return
        self.available, self.state = True, state
        self._changed()

    def _on_appeared(self, *_):
        if self.available:
            return
        store.log("GNOME 擴充功能在了：可以跟著 Claude 視窗")
        self.fetch_sync()
        self._changed()

    def _on_vanished(self, *_):
        if not self.available and self.state is None:
            return
        store.log("GNOME 擴充功能不在了（沒啟用、沒裝或 GNOME 不認它）：待在桌面上")
        self.available, self.state = False, None
        self._changed()
