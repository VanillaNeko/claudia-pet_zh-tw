using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Claudia
{
    /// <summary>用到的幾個 Windows 系統呼叫：視窗樣式、層級、按畫素擺位置和前景程序識別。</summary>
    static class Native
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2), HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

        // 換檔用：一次 rename 蓋掉目標檔，目標檔不會有「暫時不在」的空檔（File.Replace 會先把舊檔挪走，中途失敗還留下 ~RF*.TMP）
        public const int MOVEFILE_REPLACE_EXISTING = 0x1, MOVEFILE_WRITE_THROUGH = 0x8;
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool MoveFileEx(string existing, string target, int flags);

        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        /// <summary>不搶焦點、不出現在 Alt+Tab 裡</summary>
        public static void MakeToolWindow(IntPtr hwnd) =>
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);

        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);

        static readonly uint MyPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        /// <summary>取消置頂（變成普通視窗，會被別的視窗擋住）</summary>
        /// 取消置頂後系統會把它放在所有普通視窗最前面，還是壓在你正在用的視窗上，要等那個視窗再啟用一次才蓋過來：
        /// 所以再把它挪到當前前景視窗的後面（就像你剛點了一下那個視窗）
        public static void DropFromTop(IntPtr hwnd)
        {
            SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            var front = GetForegroundWindow();
            if (front == IntPtr.Zero || front == hwnd) return;
            var root = GetAncestor(front, 2); if (root != IntPtr.Zero) front = root;   // GA_ROOT
            var cls = new StringBuilder(64); GetClassName(front, cls, 64);
            GetWindowThreadProcessId(front, out var pid);
            // 前景是置頂視窗（工作管理員「保持在最上層」、置頂播放器）時不插到它下面：插在置頂視窗之間，她自己也會變成置頂（2026-12-12 review）
            if ((GetWindowLong(front, -20) & 0x8) != 0) return;   // GWL_EXSTYLE, WS_EX_TOPMOST
            if (ZOrderRule.TuckBelow(cls.ToString(), pid == MyPid))   // 桌面、工作列、自己的選單下面不插（見 ZOrderRule）
                SetWindowPos(hwnd, front, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        public static bool MoveTo(IntPtr hwnd, int x, int y) =>
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

        public static uint ForegroundPid()
        {
            var front = GetForegroundWindow();
            if (front == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(front, out var pid); return pid;
        }
    }
}
