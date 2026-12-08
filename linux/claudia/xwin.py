"""別的視窗現在是什麼樣（X11，ctypes 調 libX11）：前景視窗是誰、是不是全螢幕、在螢幕上的範圍。

桌面模式「全螢幕時讓開」用（2026-11-26）：視窗管理器給全螢幕視窗打 _NET_WM_STATE_FULLSCREEN（瀏覽器 F11 / 影片全螢幕、
LibreOffice 放映、遊戲都會打），前景視窗看 root 上的 _NET_ACTIVE_WINDOW。只看得到 X11 視窗：GNOME Wayland 下
原生 Wayland 視窗這裡看不到，那邊由 GNOME 擴充功能報（state 裡的 focusFullscreen）。
"""
import ctypes
import ctypes.util

from . import store

_x11 = _dpy = None
_atoms = {}


def _init():
    global _x11, _dpy
    if _dpy is not None:
        return bool(_dpy)
    try:
        _x11 = ctypes.CDLL(ctypes.util.find_library("X11") or "libX11.so.6")
        _x11.XOpenDisplay.restype = ctypes.c_void_p
        _x11.XOpenDisplay.argtypes = [ctypes.c_char_p]
        _x11.XDefaultRootWindow.restype = ctypes.c_ulong
        _x11.XDefaultRootWindow.argtypes = [ctypes.c_void_p]
        _x11.XInternAtom.restype = ctypes.c_ulong
        _x11.XInternAtom.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int]
        _x11.XGetWindowProperty.argtypes = [
            ctypes.c_void_p, ctypes.c_ulong, ctypes.c_ulong, ctypes.c_long, ctypes.c_long, ctypes.c_int, ctypes.c_ulong,
            ctypes.POINTER(ctypes.c_ulong), ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_ulong),
            ctypes.POINTER(ctypes.c_ulong), ctypes.POINTER(ctypes.c_void_p)]
        _x11.XFree.argtypes = [ctypes.c_void_p]
        _x11.XGetGeometry.argtypes = [
            ctypes.c_void_p, ctypes.c_ulong, ctypes.POINTER(ctypes.c_ulong), ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_int),
            ctypes.POINTER(ctypes.c_uint), ctypes.POINTER(ctypes.c_uint), ctypes.POINTER(ctypes.c_uint), ctypes.POINTER(ctypes.c_uint)]
        _x11.XTranslateCoordinates.argtypes = [
            ctypes.c_void_p, ctypes.c_ulong, ctypes.c_ulong, ctypes.c_int, ctypes.c_int,
            ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_ulong)]
        # 視窗剛關掉時去讀它會收到 BadWindow：預設的錯誤處理會讓整個程式退出，換成只忽略
        handler_t = ctypes.CFUNCTYPE(ctypes.c_int, ctypes.c_void_p, ctypes.c_void_p)
        global _handler
        _handler = handler_t(lambda *_: 0)
        _x11.XSetErrorHandler.argtypes = [handler_t]
        _x11.XSetErrorHandler(_handler)
        _dpy = _x11.XOpenDisplay(None) or 0
        return bool(_dpy)
    except (OSError, AttributeError) as e:
        store.log("沒能載入 X11 庫，看不到別的視窗是否全螢幕: " + str(e))
        _dpy = 0
        return False


_handler = None


def _atom(name):
    if name not in _atoms:
        _atoms[name] = _x11.XInternAtom(_dpy, name.encode(), 0)
    return _atoms[name]


def _longs(xid, prop, max_items=64):
    """讀一個 32 位（ATOM / WINDOW / CARDINAL）屬性，返回整數列表；讀不到返回 []"""
    typ, fmt, n, after, data = ctypes.c_ulong(), ctypes.c_int(), ctypes.c_ulong(), ctypes.c_ulong(), ctypes.c_void_p()
    ok = _x11.XGetWindowProperty(_dpy, xid, _atom(prop), 0, max_items, 0, 0,  # AnyPropertyType
                                 ctypes.byref(typ), ctypes.byref(fmt), ctypes.byref(n), ctypes.byref(after), ctypes.byref(data))
    if ok != 0 or not data.value:
        return []
    try:
        if fmt.value != 32:
            return []
        arr = ctypes.cast(data, ctypes.POINTER(ctypes.c_ulong))   # Xlib 把 32 位屬性存成 long
        return [arr[i] for i in range(n.value)]
    finally:
        _x11.XFree(data)


def active_window():
    """前景視窗（_NET_ACTIVE_WINDOW）；視窗管理器不報或沒有前景視窗時返回 0"""
    if not _init():
        return 0
    v = _longs(_x11.XDefaultRootWindow(_dpy), "_NET_ACTIVE_WINDOW", 1)
    return v[0] if v else 0


def is_fullscreen(xid):
    return bool(xid) and _init() and _atom("_NET_WM_STATE_FULLSCREEN") in _longs(xid, "_NET_WM_STATE")


def is_hidden(xid):
    return bool(xid) and _init() and _atom("_NET_WM_STATE_HIDDEN") in _longs(xid, "_NET_WM_STATE")


def rect(xid):
    """視窗在螢幕上的範圍 (左, 上, 右, 下)；讀不到返回 None"""
    if not xid or not _init():
        return None
    root, x, y, w, h, bw, depth = ctypes.c_ulong(), ctypes.c_int(), ctypes.c_int(), ctypes.c_uint(), ctypes.c_uint(), ctypes.c_uint(), ctypes.c_uint()
    if not _x11.XGetGeometry(_dpy, xid, ctypes.byref(root), ctypes.byref(x), ctypes.byref(y),
                             ctypes.byref(w), ctypes.byref(h), ctypes.byref(bw), ctypes.byref(depth)):
        return None
    ax, ay, child = ctypes.c_int(), ctypes.c_int(), ctypes.c_ulong()
    if not _x11.XTranslateCoordinates(_dpy, xid, root.value, 0, 0, ctypes.byref(ax), ctypes.byref(ay), ctypes.byref(child)):
        return None
    return ax.value, ay.value, ax.value + w.value, ay.value + h.value


def fullscreen_front():
    """前景視窗是全螢幕的話返回它的範圍 (左, 上, 右, 下)，否則 None"""
    w = active_window()
    if not w or not is_fullscreen(w) or is_hidden(w):
        return None
    return rect(w)


def pointer():
    """滑鼠在螢幕上的位置和按鍵狀態（直接問 X 伺服器）：(x, y, 左鍵按著沒有)。拿不到返回 None。
    拖曳時每幀用它判斷左鍵松沒松：滑鼠甩出視窗後在外面鬆開，介面庫不一定收得到鬆開的訊息"""
    if not _init():
        return None
    root = _x11.XDefaultRootWindow(_dpy)
    r, c = ctypes.c_ulong(), ctypes.c_ulong()
    rx, ry, wx, wy, mask = ctypes.c_int(), ctypes.c_int(), ctypes.c_int(), ctypes.c_int(), ctypes.c_uint()
    _x11.XQueryPointer.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.POINTER(ctypes.c_ulong), ctypes.POINTER(ctypes.c_ulong),
                                   ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_int),
                                   ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_uint)]
    if not _x11.XQueryPointer(_dpy, root, ctypes.byref(r), ctypes.byref(c), ctypes.byref(rx), ctypes.byref(ry),
                              ctypes.byref(wx), ctypes.byref(wy), ctypes.byref(mask)):
        return None
    return rx.value, ry.value, bool(mask.value & (1 << 8))   # Button1Mask
