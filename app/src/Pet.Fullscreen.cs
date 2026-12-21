using System;
using System.Runtime.InteropServices;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 桌面上的層級、全螢幕時讓開、滑鼠穿透（2026-11-26） ----------------
        // 使用者定三檔（settings 的 deskLayer）：
        //   top    始終在最上面：什麼情況都不讓開（獨佔全螢幕的遊戲會接管整塊螢幕，多半還是看不到她）
        //   yield  預設：她所在的螢幕上有全螢幕的東西就讓開，退出後回來——獨佔全螢幕遊戲、PPT 放映、瀏覽器 / TikTok 的影片全螢幕、
        //          本機播放器全螢幕都算（11-26 使用者實測：原來只認系統報的獨佔全螢幕 / 演示模式，PPT 放映和網頁全螢幕系統只報「全螢幕程式」，沒讓開）
        //   normal 不置頂：普通視窗的層級，誰都能蓋住她
        // 不定時去查：把自己登記成 AppBar，有程式全螢幕開啟 / 關閉時系統發 ABN_FULLSCREENAPP 過來（工作列就是這麼知道的），
        // 再用 SHQueryUserNotificationState 看是不是獨佔全螢幕 / 演示模式（系統決定要不要彈通知也看它）。
        // 前景視窗換了（Pet.Desktop 的前景掛鉤）也重排一次：被別的置頂視窗擠下去時由它釘回來，替掉原來每 5 秒一次的 KeepOnTop（登記全螢幕通知失敗時才退回每 5 秒查一次，見 DesktopPlace）。
        static string DeskLayer => Store.App.TryGetValue("deskLayer", out var v) && v is string s &&
            (s == "top" || s == "yield" || s == "normal") ? s : "yield";
        /// <summary>滑鼠穿透（settings 的 clickThrough，預設關）：整個人點不到，點選落到後面的視窗；只能從系統匣選單 / 設定頁關</summary>
        static bool ClickThrough => Store.AppOn("clickThrough");

        uint appBarMsg;
        bool appBarOn, yielding;
        string lastYieldNote;

        void RegisterAppBar()
        {
            if (appBarOn || hwnd == IntPtr.Zero) return;
            try
            {
                appBarMsg = FullscreenNative.RegisterWindowMessage("ClaudiaPetAppBar");
                var d = FullscreenNative.Data(hwnd, appBarMsg);
                appBarOn = FullscreenNative.SHAppBarMessage(FullscreenNative.ABM_NEW, ref d) != IntPtr.Zero;   // 只登記、不佔位置（不調 ABM_SETPOS），工作區不變
                if (!appBarOn) Store.Log("登記全螢幕通知失敗：全螢幕時不會自動讓開");
            }
            catch (Exception e) { Store.Log("登記全螢幕通知出錯: " + e.Message); }
        }

        void UnregisterAppBar()
        {
            if (!appBarOn) return;
            appBarOn = false;
            try { var d = FullscreenNative.Data(hwnd, appBarMsg); FullscreenNative.SHAppBarMessage(FullscreenNative.ABM_REMOVE, ref d); }
            catch (Exception e) { Store.Log("登出全螢幕通知出錯: " + e.Message); }
        }

        /// <summary>DirectHost.RawMessage：AppBar 的回呼（wParam = 通知種類，ABN_FULLSCREENAPP 時 lParam = 開啟 1 / 關閉 0）</summary>
        void AppBarMessage(int msg, IntPtr wParam, IntPtr lParam)
        {
            if (!appBarOn || msg != (int)appBarMsg || wParam.ToInt64() != FullscreenNative.ABN_FULLSCREENAPP) return;
            Store.Log($"有程式全螢幕{(lParam != IntPtr.Zero ? "開啟" : "關閉")}（系統狀態 {FullscreenNative.State()}；{FullscreenNative.Detail(FullscreenNative.GetForegroundWindow(), hwnd)}）");
            UpdateDeskLayer();
        }

        /// <summary>該不該讓開：選了「全螢幕時讓開」，而且她這個螢幕上的前景視窗鋪滿了整個螢幕（不是最大化：要蓋住工作列、沒有標題欄），
        /// 或者系統說現在是獨佔全螢幕（D3D，有的遊戲前景視窗量不準）/ 演示模式</summary>
        bool ShouldYield()
        {
            if (DeskLayer != "yield") return false;
            var front = FullscreenNative.GetForegroundWindow();
            string why = null;
            var covers = front != IntPtr.Zero && FullscreenNative.SameMonitor(front, hwnd) && FullscreenNative.CoversMonitor(front, out why);
            // 排查用：她這個螢幕上的前景視窗鋪滿整個螢幕卻沒算全螢幕（最大化 / 有標題欄）時記一筆，同一個視窗同一個原因只記一次
            var note = why == null ? null : $"{FullscreenNative.Describe(front)} {front.ToInt64():X}：{why}";
            if (note != lastYieldNote) { lastYieldNote = note; if (note != null) Store.Log("前景視窗鋪滿整個螢幕，" + note); }
            if (covers) return true;
            var st = FullscreenNative.State();
            if (st != FullscreenNative.QUNS_RUNNING_D3D_FULL_SCREEN && st != FullscreenNative.QUNS_PRESENTATION_MODE) return false;
            return front == IntPtr.Zero || FullscreenNative.SameMonitor(front, hwnd);
        }

        /// <summary>桌面模式下按三檔擺層級。全螢幕通知、前景視窗換了、剛擺到桌面上、從隱藏出來、改設定時調；不定時</summary>
        void UpdateDeskLayer()
        {
            if (concealed || hwnd == IntPtr.Zero) return;
            var yieldNow = ShouldYield();
            if (yieldNow != yielding) Store.Log(yieldNow ? $"有全螢幕視窗（{FullscreenNative.Describe(FullscreenNative.GetForegroundWindow())}，系統狀態 {FullscreenNative.State()}）：讓開" : "全螢幕結束：回到最上面");
            yielding = yieldNow;
            if (DeskLayer == "normal" || yieldNow) Native.DropFromTop(hwnd);
            else Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        void SetDeskLayer(object value)
        {
            if (!(value is string s) || (s != "top" && s != "yield" && s != "normal")) return;
            Store.Log("桌面上的層級：" + (s == "top" ? "始終在最上面" : s == "yield" ? "全螢幕時讓開" : "不置頂"));
            SetApp("deskLayer", s);
        }

        void SetClickThrough(bool on)
        {
            Store.Log(on ? "滑鼠穿透：開" : "滑鼠穿透：關");
            SetApp("clickThrough", on);
        }

        /// <summary>改一項程式層級的設定（app.json），存好了照著來；存不進去在設定頁底部說原因</summary>
        void SetApp(string key, object value)
        {
            var text = value is bool b ? (b ? "true" : "false") : value as string ?? "";
            if (Store.SetApp(key, text, out var error)) AppChanged();
            else { settings?.Notice(error); PushSettings(); }
        }
        /// <summary>程式層級的設定（快速鍵、通知、滑鼠穿透、層級、天氣）重讀一遍、照著來</summary>
        void AppChanged()
        {
            Store.LoadApp();
            if (Host != null) Host.ForcePassThrough = concealed || ClickThrough;
            UpdateDeskLayer();
            RegisterHideHotKey();
            PushWeather();
            PushSettings();
        }
    }

    static class FullscreenNative
    {
        public const uint ABM_NEW = 0, ABM_REMOVE = 1;
        public const long ABN_FULLSCREENAPP = 2;
        public const int QUNS_RUNNING_D3D_FULL_SCREEN = 3, QUNS_PRESENTATION_MODE = 4;

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge;
            public Native.RECT rc; public IntPtr lParam;
        }
        public static APPBARDATA Data(IntPtr hwnd, uint msg) =>
            new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)), hWnd = hwnd, uCallbackMessage = msg };

        [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

        /// <summary>系統的「使用者現在在幹嘛」：2 全螢幕程式 / 3 獨佔全螢幕（D3D）/ 4 演示模式 / 5 正常……拿不到時 0</summary>
        public static int State() { try { return SHQueryUserNotificationState(out var s) == 0 ? s : 0; } catch { return 0; } }
        public static bool SameMonitor(IntPtr a, IntPtr b) => MonitorFromWindow(a, 2) == MonitorFromWindow(b, 2);   // MONITOR_DEFAULTTONEAREST

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO { public int cbSize; public Native.RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
        static readonly uint MyPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        static string ClassOf(IntPtr h) { var b = new System.Text.StringBuilder(64); GetClassName(h, b, 64); return b.ToString(); }
        public static string Describe(IntPtr h) => h == IntPtr.Zero ? "無前景視窗" : ClassOf(GetAncestor(h, 2) is var r && r != IntPtr.Zero ? r : h);

        /// <summary>視窗鋪滿了它所在的整個螢幕（顯示器範圍，不是工作區）：瀏覽器 / TikTok 影片全螢幕、PPT 放映、無邊框全螢幕遊戲。
        /// 桌面、工作列、自己的視窗不算；最大化的、帶標題欄的不算：用 MyDockFinder 之類、系統工作列不在 / 自動隱藏時，
        /// 最大化的 Edge 也會鋪滿整個螢幕（11-26 使用者提醒），但它是最大化狀態；影片全螢幕、F11、PPT 放映、無邊框遊戲都不是</summary>
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        static bool Cloaked(IntPtr h) => DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out var v, 4) == 0 && v != 0;

        /// <summary>排查用：層級裡排在她上面、看得見、和她有重疊的第一個別人的視窗（類名 + 是否置頂），沒有就 null</summary>
        public static string CoveredBy(IntPtr pet)
        {
            if (!Native.GetWindowRect(pet, out var me)) return null;
            var h = pet;
            for (int i = 0; i < 500; i++)
            {
                h = GetWindow(h, 3 /* GW_HWNDPREV：層級裡在它上面的那個 */);
                if (h == IntPtr.Zero) return null;
                if (!IsWindowVisible(h) || IsIconic(h) || Cloaked(h)) continue;
                Native.GetWindowThreadProcessId(h, out var pid);
                if (pid == MyPid) continue;
                if (!Native.GetWindowRect(h, out var r) || r.Right <= me.Left || r.Left >= me.Right || r.Bottom <= me.Top || r.Top >= me.Bottom) continue;
                var top = (Native.GetWindowLong(h, Native.GWL_EXSTYLE) & 0x8) != 0;
                return $"{ClassOf(h)} {h.ToInt64():X}（{(top ? "置頂" : "普通")}，程序 {pid}）";
            }
            return null;
        }

        /// <summary>排查用：前景視窗的全部情況（類名、程序、視窗和顯示器範圍、最大化、樣式、和她是不是同一個螢幕）</summary>
        public static string Detail(IntPtr front, IntPtr pet)
        {
            if (front == IntPtr.Zero) return "無前景視窗";
            var h = GetAncestor(front, 2); if (h == IntPtr.Zero) h = front;
            Native.GetWindowThreadProcessId(h, out var pid);
            Native.GetWindowRect(h, out var r);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            GetMonitorInfo(MonitorFromWindow(h, 2), ref mi);
            var m = mi.rcMonitor;
            return $"前景 {ClassOf(h)} {h.ToInt64():X}{(h != front ? $"（子視窗 {ClassOf(front)}）" : "")} 程序 {pid}，" +
                   $"視窗 {r.Left},{r.Top}-{r.Right},{r.Bottom}，屏 {m.Left},{m.Top}-{m.Right},{m.Bottom}，" +
                   $"可見 {IsWindowVisible(h)} 最小化 {IsIconic(h)} 最大化 {IsZoomed(h)} 樣式 {Native.GetWindowLong(h, -16):X8}，" +
                   $"和她同一個螢幕 {(pet == IntPtr.Zero ? "?" : SameMonitor(h, pet).ToString())}，判斷 {(CoversMonitor(h, out var why) ? "全螢幕" : "不是")}{(why != null ? "（" + why + "）" : "")}";
        }

        public static bool CoversMonitor(IntPtr front) => CoversMonitor(front, out _);
        /// <param name="why">鋪滿了整個螢幕時說明算不算：「算全螢幕」「最大化，不算」「有標題欄，不算」；沒鋪滿、不是普通視窗時為 null</param>
        public static bool CoversMonitor(IntPtr front, out string why)
        {
            why = null;
            var h = GetAncestor(front, 2); if (h == IntPtr.Zero) h = front;   // GA_ROOT
            if (!IsWindowVisible(h) || IsIconic(h)) return false;
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pid == MyPid) return false;
            var cls = ClassOf(h);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
            // 系統自己鋪滿整個螢幕的介面不算：Win11 的 Alt+Tab / 任務檢視是 XamlExplorerHostIslandWindow（11-26 記錄檔：按 Alt+Tab 她就讓開一下）
            if (cls == "XamlExplorerHostIslandWindow" || cls == "MultitaskingViewFrame" || cls == "ForegroundStaging" || cls == "TaskSwitcherWnd") return false;
            if (!Native.GetWindowRect(h, out var r)) return false;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfo(MonitorFromWindow(h, 2), ref mi)) return false;
            var m = mi.rcMonitor;
            if (!(r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom)) return false;
            var style = Native.GetWindowLong(h, -16 /* GWL_STYLE */);
            // 最大化的：帶標題欄或可拖曳邊框（WS_THICKFRAME）的是普通最大化（MyDockFinder 下最大化的 Edge 也鋪滿整個螢幕），不算；
            // 兩樣都沒有的算全螢幕——Edge / Chrome 按 F11 或網頁影片全螢幕時視窗仍是最大化，只是去掉了標題欄和邊框（11-26 記錄檔）
            if (IsZoomed(h))
            {
                if ((style & 0x00C40000 /* WS_CAPTION | WS_THICKFRAME */) != 0) { why = $"最大化（樣式 {style:X8}），不算"; return false; }
                why = $"最大化但沒有標題欄和邊框（樣式 {style:X8}），算全螢幕"; return true;
            }
            if ((style & 0x00C00000 /* WS_CAPTION */) == 0x00C00000) { why = $"有標題欄（樣式 {style:X8}），不算"; return false; }
            why = "算全螢幕"; return true;
        }
    }
}
