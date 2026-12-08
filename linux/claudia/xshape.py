"""視窗只在桌寵本體、氣泡、名牌、額度上收滑鼠，其餘地方點選穿透到後面（X11 的 SHAPE 擴充功能，輸入區域）。

直接用 ctypes 調 libXext：GTK 的 input_shape_combine_region 要 python3-gi-cairo，Ubuntu 預設沒裝。
桌寵視窗走 XWayland（GDK_BACKEND=x11），所以這裡一定是 X11。
"""
import ctypes
import ctypes.util

from . import store


class _Rect(ctypes.Structure):
    _fields_ = [("x", ctypes.c_short), ("y", ctypes.c_short), ("width", ctypes.c_ushort), ("height", ctypes.c_ushort)]


_x11 = _ext = _dpy = None


def _init():
    global _x11, _ext, _dpy
    if _dpy is not None:
        return True
    try:
        _x11 = ctypes.CDLL(ctypes.util.find_library("X11") or "libX11.so.6")
        _ext = ctypes.CDLL(ctypes.util.find_library("Xext") or "libXext.so.6")
        _x11.XOpenDisplay.restype = ctypes.c_void_p
        _x11.XOpenDisplay.argtypes = [ctypes.c_char_p]
        _x11.XFlush.argtypes = [ctypes.c_void_p]
        _ext.XShapeCombineRectangles.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_int, ctypes.c_int,
                                                 ctypes.POINTER(_Rect), ctypes.c_int, ctypes.c_int, ctypes.c_int]
        _dpy = _x11.XOpenDisplay(None)
        return bool(_dpy)
    except OSError as e:
        store.log("沒能載入 X11 庫，點選穿透不可用: " + str(e))
        _dpy = 0
        return False


SHAPE_INPUT, SHAPE_SET, UNSORTED = 2, 0, 0


def set_input(xid, rects):
    """rects: [(x, y, w, h), …]，視窗內的畫素座標；空列表 = 整個視窗都不收滑鼠"""
    if not _init() or not xid:
        return False
    arr = (_Rect * max(1, len(rects)))()
    for i, (x, y, w, h) in enumerate(rects):
        arr[i] = _Rect(max(-32768, min(32767, int(x))), max(-32768, min(32767, int(y))),
                       max(0, min(65535, int(w))), max(0, min(65535, int(h))))
    _ext.XShapeCombineRectangles(_dpy, xid, SHAPE_INPUT, 0, 0, arr, len(rects), SHAPE_SET, UNSORTED)
    _x11.XFlush(_dpy)
    return True


SHAPE_BOUNDING = 0


def set_visible(xid, visible):
    """視窗畫不畫出來（SHAPE 擴充功能的外形區域）：False = 外形只剩左上角 1×1（那裡在人物外面，本來就透明），
    視窗在螢幕上等於看不見；True = 恢復成整個視窗。
    視窗從螢幕外挪進來的頭一兩幀，合成器可能還拿著沒畫好的緩衝區，會閃一個空方塊：先把外形縮掉，等畫好了再恢復。
    不用「零個矩形」的空外形：GNOME 50（Mutter，Wayland 工作階段、視窗走 XWayland）實測不認空外形，X 伺服器那邊外形已經
    是空的，螢幕上卻還留著視窗最後一幀——最小化 Claude 後她停在原地不動（2026-11-22）。
    恢復也不用「取消外形」（XShapeCombineMask 給 None）：Mutter 同樣不認，外形會一直停在 1×1、她就再也不出來了。
    改成設一個遠大於視窗的矩形：伺服器按視窗大小截掉多出來的部分，等於整個視窗，以後改大小也不會被裁"""
    if not _init() or not xid:
        return False
    rect = _Rect(0, 0, 32767, 32767) if visible else _Rect(0, 0, 1, 1)
    arr = (_Rect * 1)(rect)
    _ext.XShapeCombineRectangles(_dpy, xid, SHAPE_BOUNDING, 0, 0, arr, 1, SHAPE_SET, UNSORTED)
    # 這是另一條 X 連線：等伺服器處理完再回去，不然 GTK 那邊接著發的「顯示視窗」可能先到
    _x11.XSync.argtypes = [ctypes.c_void_p, ctypes.c_int]
    _x11.XSync(_dpy, 0)
    return True
