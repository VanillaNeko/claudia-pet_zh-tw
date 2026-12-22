using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 待在桌面上 ----------------
        // 照 dsh-pet 的桌面模式：預設始終置頂（層級三檔見 Pet.Fullscreen）；活動範圍是她所在那塊顯示器的工作區（不含工作列），
        // 拖著她時按滑鼠所在的顯示器算，這樣能拖到另一塊螢幕上，鬆手後就在那塊螢幕裡飛和落地。位置按螢幕上的絕對畫素記（settings 的 desk）。
        // 2026-12-21 起只有這一種：貼在 Claude 桌面端視窗裡跟著走的模式拿掉了
        const int DefaultOffRight = 40;
        bool placed, dragging;   // placed：已經擺到螢幕上了（還沒擺好時網頁暫停動畫，見 UpdatePageHidden）
        DateTime deskLayerAt = DateTime.MinValue;
        int deskLayerChecks;
        string lastCoveredBy;

        void StartDesktop()
        {
            deskTimer = Every(DeskFast, DeskTick);
            Host.RawMessage += (msg, _, __) => { if (msg == WM_DISPLAYCHANGE || msg == WM_SETTINGCHANGE) DeskSoon(); };   // 解析度、工作列變了
            // 前景換了就重擺層級：被別的置頂視窗擠下去時釘回來、不置頂時讓到新前景視窗後面、剛進獨佔全螢幕時讓開。
            // 回呼在介面執行緒上（WINEVENT_OUTOFCONTEXT）；新視窗有時啟用後才把自己提上來，0.3 秒後再擺一次
            foregroundHook = DeskNative.OnForeground(() => { UpdateDeskLayer(); After(300, UpdateDeskLayer); });
        }
        IntPtr foregroundHook;
        const int WM_SETTINGCHANGE = 0x001A, WM_DISPLAYCHANGE = 0x007E;

        // 站著不動時每秒看一次就夠；拖著、飛著、走著、還沒擺好時每 0.1 秒。
        // 會讓她需要重擺的事（開始拖、能點的區域變了、螢幕或工作列變了）用 DeskSoon 提前叫
        static readonly TimeSpan DeskFast = TimeSpan.FromMilliseconds(100), DeskIdle = TimeSpan.FromSeconds(1);
        DispatcherTimer deskTimer;
        void DeskSoon() { if (deskTimer != null && deskTimer.Interval != DeskFast) deskTimer.Interval = DeskFast; }
        void DeskTick()
        {
            DesktopPlace();
            var next = dragging || flying || walking || !placed ? DeskFast : DeskIdle;
            if (deskTimer.Interval != next) deskTimer.Interval = next;
        }

        /// <summary>她能活動的範圍：所在顯示器的工作區（拖著時按滑鼠所在的顯示器）</summary>
        bool AreaRect(out Native.RECT r) => DeskNative.WorkArea(hwnd, dragging, out r);

        // 視窗比人物大（頭頂留著氣泡，左右給動作留空：派任務的小布偶會跑到人物兩邊，2026-11-24 視窗從 260 加寬到 330，11-26 再加到 380）。
        // 碰邊、走到邊、夾回看得見的地方都按人物本體算，不按視窗邊，不然人離螢幕邊還空著一截就被彈回來。
        // 本體 = 網頁報來的能點到的區域裡最大的那塊；拖曳、飛行時用開始那一刻的，免得邊界跟著氣泡變來變去
        (int l, int t, int r)? motionMargins;
        (int l, int t, int r) BodyMargins()
        {
            if ((dragging || flying) && motionMargins.HasValue) return motionMargins.Value;
            if (Host == null || hitRects == null || pageW <= 0) return (0, 0, 0);
            double[] best = null;
            foreach (var o in hitRects)
            {
                if (!(o is object[] a) || a.Length != 4) continue;
                double[] v;
                try { v = new[] { Convert.ToDouble(a[0]), Convert.ToDouble(a[1]), Convert.ToDouble(a[2]), Convert.ToDouble(a[3]) }; } catch { continue; }
                if (best == null || v[2] * v[3] > best[2] * best[3]) best = v;
            }
            if (best == null) return (0, 0, 0);
            var z = Host.Width / pageW;   // 畫布畫素 → 視窗物理畫素（同 UpdateHitRects）
            return (Math.Max(0, (int)Math.Round(best[0] * z)), Math.Max(0, (int)Math.Round(best[1] * z)),
                    Math.Max(0, (int)Math.Round(Host.Width - (best[0] + best[2]) * z)));
        }
        /// <summary>把視窗左上角夾進 a：人物本體不出 a 的左、上、右邊；視窗底邊（腳下的額度）站在 a 的底邊上</summary>
        void ClampToArea(Native.RECT a, int w, int h, ref int x, ref int y)
        {
            var (ml, mt, mr) = BodyMargins();
            x = Math.Max(a.Left - ml, Math.Min(x, Math.Max(a.Left - ml, a.Right - w + mr)));
            y = Math.Max(a.Top - mt, Math.Min(y, Math.Max(a.Top - mt, a.Bottom - h)));
        }

        /// <summary>DeskTick 定時叫：還沒擺好就擺；解析度、工作列變了就夾回看得見的地方；每秒看一眼層級</summary>
        void DesktopPlace()
        {
            if (hwnd == IntPtr.Zero) return;
            if (dragging || flying) { UpdateMotionGeometry(); return; }
            if (!placed) { PlaceOnDesktop(); UpdatePageHidden(); }
            else if (!walking && AreaRect(out var a) && Native.GetWindowRect(hwnd, out var pr))
            {
                // 解析度、工作列位置變了，或者那塊螢幕拔掉了：夾回看得見的地方
                int w = pr.Right - pr.Left, h = pr.Bottom - pr.Top, x = pr.Left, y = pr.Top;
                ClampToArea(a, w, h, ref x, ref y);
                if (x != pr.Left || y != pr.Top) Native.MoveTo(hwnd, x, y);
            }
            // 層級由全螢幕通知和前景切換來擺（Pet.Fullscreen）；另外每秒看一眼該不該讓開：網頁裡點影片全螢幕、F11 時前景視窗沒換，
            // 系統工作列不在（MyDockFinder 之類）時全螢幕通知也不一定來。只量一下前景視窗，變了才動層級
            // 拖著、飛著時先不查（要從她往上翻一遍視窗，介面執行緒會頓一下，拖曳就忽快忽慢；放下後馬上補上，2026-11-27）
            if ((DateTime.UtcNow - deskLayerAt).TotalSeconds >= 0.9)   // 計時器也是 1 秒一次：留點誤差，免得隔次才看
            {
                deskLayerAt = DateTime.UtcNow;
                if (ShouldYield() != yielding || !appBarOn && ++deskLayerChecks % 5 == 0) UpdateDeskLayer();   // 全螢幕通知登記失敗：每 5 秒再釘一次置頂
                else if (!yielding && !concealed && DeskLayer != "normal" && (Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) & 0x8 /* WS_EX_TOPMOST */) == 0)
                {
                    // 該在最上面卻不是置頂了（11-26 使用者：退出 PPT 放映後她被蓋住）：記下當時前景是誰，再釘回去
                    Store.Log($"該置頂卻沒置頂（前景 {FullscreenNative.Describe(FullscreenNative.GetForegroundWindow())}），重新置頂");
                    UpdateDeskLayer();
                }
                // 排查（11-26 退出放映後被蓋住）：該在最上面時，有別人的視窗壓在她上面就記一筆，換了視窗才再記
                var over = !yielding && !concealed && DeskLayer != "normal" ? FullscreenNative.CoveredBy(hwnd) : null;
                if (over != lastCoveredBy) { lastCoveredBy = over; if (over != null) Store.Log("她被蓋住了：" + over); }
            }
        }

        /// <summary>啟動時 / 回到預設位置：擺到上次的位置；沒記過就放主螢幕右下角，站在工作列上面</summary>
        void PlaceOnDesktop()
        {
            if (hwnd == IntPtr.Zero) return;
            Native.GetWindowRect(hwnd, out var pr);
            int w = pr.Right - pr.Left, h = pr.Bottom - pr.Top, x, y;
            Native.RECT a;
            if (Store.Settings.TryGetValue("desk", out var dv) && dv is Dictionary<string, object> d && d.ContainsKey("x") && d.ContainsKey("y"))
            {
                x = Convert.ToInt32(d["x"]); y = Convert.ToInt32(d["y"]);
                if (!DeskNative.WorkAreaAt(x + w / 2, y + h / 2, out a)) return;
            }
            else
            {
                if (!DeskNative.WorkAreaAt(0, 0, out a, primary: true)) return;
                x = a.Right - w - DefaultOffRight; y = a.Bottom - h;
            }
            ClampToArea(a, w, h, ref x, ref y);
            Native.MoveTo(hwnd, x, y);
            placed = true;
            UpdateDeskLayer();
        }

        /// <summary>拖完鬆手、走完路、改完大小：夾回工作區裡，記下位置</summary>
        void SavePosition()
        {
            if (!AreaRect(out var a) || !Native.GetWindowRect(hwnd, out var pr)) return;
            int w = pr.Right - pr.Left, h = pr.Bottom - pr.Top, x = pr.Left, y = pr.Top;
            ClampToArea(a, w, h, ref x, ref y);
            if (x != pr.Left || y != pr.Top) Native.MoveTo(hwnd, x, y);
            Store.Settings["desk"] = new Dictionary<string, object> { ["x"] = x, ["y"] = y };
            Store.SaveSettingsSoon();   // 縮放動畫每一幀都會來，停下再寫
        }

        /// <summary>選單「回到預設位置」：忘掉記下的位置，回主螢幕右下角</summary>
        void ResetPosition()
        {
            Store.Settings.Remove("desk"); Store.SaveSettings();
            PlaceOnDesktop();
        }

        static class DeskNative
        {
            delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
            [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
            static WinEventProc foregroundProc;   // 留著引用：委託被回收後系統再回調會崩
            /// <summary>前景視窗換了就調 a（EVENT_SYSTEM_FOREGROUND；WINEVENT_OUTOFCONTEXT，自己程序的不算）</summary>
            public static IntPtr OnForeground(Action a)
            {
                foregroundProc = (_, __, ___, ____, _____, ______, _______) => { try { a(); } catch (Exception e) { Store.Log("前景切換處理出錯: " + e.Message); } };
                return SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, foregroundProc, 0, 0, 0x0000 | 0x0002);
            }

            // ---- 顯示器工作區：按物理畫素，和視窗位置同一套座標 ----
            [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
            [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public Native.RECT rcMonitor, rcWork; public uint dwFlags; }
            [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
            [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
            [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
            [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
            static bool WorkOf(IntPtr monitor, out Native.RECT r)
            {
                r = default;
                if (monitor == IntPtr.Zero) return false;
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (!GetMonitorInfo(monitor, ref mi)) return false;
                r = mi.rcWork;
                return r.Right > r.Left && r.Bottom > r.Top;
            }
            /// <summary>視窗所在顯示器的工作區；atCursor = 按滑鼠所在的顯示器（拖著她的時候）</summary>
            public static bool WorkArea(IntPtr hwnd, bool atCursor, out Native.RECT r)
            {
                if (atCursor && GetCursorPos(out var p)) return WorkOf(MonitorFromPoint(p, 2), out r);   // MONITOR_DEFAULTTONEAREST
                return WorkOf(MonitorFromWindow(hwnd, 2), out r);
            }
            /// <summary>某個點所在（最近）的顯示器的工作區；primary = 主顯示器</summary>
            public static bool WorkAreaAt(int x, int y, out Native.RECT r, bool primary = false) =>
                WorkOf(MonitorFromPoint(new POINT { x = x, y = y }, primary ? 1u : 2u), out r);   // 1 = MONITOR_DEFAULTTOPRIMARY
        }
    }
}
