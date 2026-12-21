using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Claudia
{
    /// <summary>
    /// 「完成 / 出錯」留到你回來（2026-12-12，參考 DeskShardling）：網頁有留著的話（訊息 watchFront: true），
    /// 每 0.5 秒看一次有沒有新的鍵盤 / 滑鼠輸入；有就把前景視窗的程序編號和標題交給網頁（userActive），
    /// 由網頁比對是不是那個工作階段所在的視窗（工作階段狀態裡的 host、hostExe、project）。
    /// 只看前景不夠：VS Code 一直開在前景、人卻走開了，回來動一下鍵盤滑鼠才算回來。
    /// 另外不管有沒有留著，有新輸入就呼叫網頁的 userPresent（最多兩秒一次）：網頁靠它分辨人走開了（深睡）還是人在（只打盹）
    /// </summary>
    sealed partial class Pet
    {
        bool watchFront;
        uint lastInputSeen;
        uint presenceSeen;    // 睡覺用（2026-12-21）：不管有沒有留著，有新的鍵鼠輸入就告訴網頁人還在（userPresent），最多兩秒一次
        int presencePushed;

        void StartBackWatch() => Every(TimeSpan.FromMilliseconds(500), BackTick);

        void SetWatchFront(bool on)
        {
            if (on && !watchFront) lastInputSeen = BackNative.LastInputTick();   // 只算開始留著之後的輸入
            watchFront = on;
        }

        void BackTick()
        {
            if (!ready) return;
            var tick = BackNative.LastInputTick();
            if (tick == 0) return;
            if (tick != presenceSeen)
            {
                presenceSeen = tick;
                var now = Environment.TickCount;
                if (unchecked(now - presencePushed) >= 2000 || presencePushed == 0) { presencePushed = now; Js("userPresent()"); }
            }
            if (!watchFront || tick == lastInputSeen) return;
            lastInputSeen = tick;
            var (pid, title) = BackNative.Front();
            Js($"userActive({pid}, {Q(title)})");
        }
    }

    static class BackNative
    {
        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);

        /// <summary>最後一次鍵盤 / 滑鼠輸入的時間（開機後的毫秒數，取不到 = 0）</summary>
        public static uint LastInputTick()
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            return GetLastInputInfo(ref info) ? info.dwTime : 0;
        }

        /// <summary>前景視窗（頂層）的程序編號和標題</summary>
        public static (uint pid, string title) Front()
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return (0, "");
            var root = GetAncestor(h, 2); if (root != IntPtr.Zero) h = root;   // GA_ROOT
            GetWindowThreadProcessId(h, out var pid);
            var title = new StringBuilder(512);
            GetWindowText(h, title, title.Capacity);
            return (pid, title.ToString());
        }
    }
}
