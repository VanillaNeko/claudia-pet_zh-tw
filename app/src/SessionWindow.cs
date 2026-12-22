using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Claudia
{
    /// <summary>
    /// 按一下工作階段小卡片，切到那個工作階段所在的視窗（VS Code、Windows Terminal、Claude 桌面端……）。
    /// 兩步：
    ///   1. 工作階段開始時外掛跑 claudia-pet.exe --whoami（WhoAmI）：從自己往上找祖先程序，第一個有看得見的頂層視窗的就是宿主，
    ///      把它的程序編號和程式名印出來，外掛寫進 claude-session-&lt;sid&gt;.json（host、hostExe）。
    ///      經典主控台（conhost）的視窗不屬於任何祖先，另外用 AttachConsole 問它的主控台視窗。Windows Terminal 的偽主控台視窗看不見，會接著往上找到 WindowsTerminal.exe
    ///   2. 按卡片時（Focus）：列出宿主程序看得見的頂層視窗，標題裡有專案資料夾名的優先（VS Code 預設標題帶資料夾名，
    ///      開了好幾個 VS Code 視窗時靠它分），都沒有就拿最上面那個，叫到前面來。程式名對不上（程序結束、編號被別的程式用了）就不動
    /// </summary>
    static class SessionWindow
    {
        public struct Win { public IntPtr Handle; public int Pid; public string Title; }

        /// <summary>--whoami：印出 {"host":程序編號,"exe":"Code.exe"}，找不到印 {"host":0}</summary>
        public static void WhoAmI()
        {
            var output = Console.OpenStandardOutput();   // 先拿住：下面 AttachConsole 會動標準控制代碼
            int host = 0; string exe = "";
            try
            {
                var procs = Processes();
                var byPid = TopWindows().GroupBy(w => w.Pid).ToDictionary(g => g.Key, g => g.Count());
                foreach (var pid in Ancestors(Process.GetCurrentProcess().Id, procs))
                {
                    if (byPid.ContainsKey(pid)) { host = pid; break; }
                    var console = ConsoleWindowOf(pid);
                    if (console != IntPtr.Zero)
                    {
                        GetWindowThreadProcessId(console, out var cp);
                        host = (int)cp; break;
                    }
                }
                if (host != 0 && procs.TryGetValue(host, out var p)) exe = p.exe;
            }
            catch { host = 0; }
            var bytes = new UTF8Encoding(false).GetBytes(Store.Json.Serialize(new Dictionary<string, object> { ["host"] = host, ["exe"] = exe }));
            try { output.Write(bytes, 0, bytes.Length); output.Flush(); } catch { }
        }

        /// <summary>把宿主的視窗叫到前面。沒找到（程序沒了、程式名對不上、沒有看得見的視窗）返回 false。
        /// others：別的工作階段的專案資料夾名，標題裡沒有 project 時，避開寫著這些名字的視窗（見 Pick）</summary>
        public static bool Focus(int host, string hostExe, string project, IEnumerable<string> others = null)
        {
            if (host <= 0) return false;
            var procs = Processes();
            if (!procs.TryGetValue(host, out var p)) return false;
            if (!string.IsNullOrEmpty(hostExe) && !string.Equals(p.exe, hostExe, StringComparison.OrdinalIgnoreCase)) return false;
            var wins = TopWindows().Where(w => w.Pid == host).ToList();
            var h = Pick(wins, project, others);
            if (h == IntPtr.Zero) return false;
            if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
            if (!SetForegroundWindow(h) || GetForegroundWindow() != h)
            {
                // 系統不讓背景程式搶前景：按一下 Alt 算是「剛有輸入」再試（常見做法）
                keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
                keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                SetForegroundWindow(h);
            }
            return true;
        }

        /// <summary>幾個視窗裡挑一個：標題裡有專案資料夾名的優先；都沒有時（VS Code 開多根工作區，標題寫的是工作區名），
        /// 挑最上面那個標題裡沒寫著別的工作階段專案名的，不然會切到別的專案的視窗（DeskShardling 550eb55）；
        /// 每個都被認走了才退回最上面那個（清單按 Z 順序，上面的在前）</summary>
        public static IntPtr Pick(IList<Win> wins, string project, IEnumerable<string> others = null)
        {
            if (wins.Count == 0) return IntPtr.Zero;
            bool Names(Win w, string name) => w.Title.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
            if (string.IsNullOrEmpty(project)) return wins[0].Handle;
            foreach (var w in wins)
                if (Names(w, project)) return w.Handle;
            var claimed = (others ?? Enumerable.Empty<string>())
                .Where(o => !string.IsNullOrEmpty(o) && !string.Equals(o, project, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var w in wins)
                if (w.Title.Length > 0 && !claimed.Any(o => Names(w, o))) return w.Handle;
            return wins[0].Handle;
        }

        static readonly HashSet<string> EditorHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "code.exe", "code - insiders.exe", "cursor.exe", "windsurf.exe", "kiro.exe" };
        /// <summary>前景視窗（程序編號 frontPid、標題 title）是不是這個工作階段的。和網頁 userActive 同一套規則，改了要一起改：
        /// 編輯器一個程序開好幾個視窗，標題要有專案資料夾名才算（沒有「 - 」的標題也算）；別的宿主對得上程序就算</summary>
        public static bool IsFront(uint host, string hostExe, string project, uint frontPid, string title)
        {
            if (host == 0 || host != frontPid) return false;
            if (!EditorHosts.Contains(hostExe ?? "") || string.IsNullOrEmpty(project)) return true;
            return title.Contains(project) || !title.Contains(" - ");
        }

        /// <summary>從 self 的父程序往上，最多 16 層；父程序不在了、繞回來了就停</summary>
        static IEnumerable<int> Ancestors(int self, Dictionary<int, (int parent, string exe)> procs)
        {
            var seen = new HashSet<int> { self };
            var pid = self;
            for (var i = 0; i < 16 && procs.TryGetValue(pid, out var p); i++)
            {
                pid = p.parent;
                if (pid <= 4 || !seen.Add(pid) || !procs.ContainsKey(pid)) yield break;
                yield return pid;
            }
        }

        static Dictionary<int, (int parent, string exe)> Processes()
        {
            var map = new Dictionary<int, (int, string)>();
            var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
            try
            {
                var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32)) };
                for (var ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e))
                    map[(int)e.th32ProcessID] = ((int)e.th32ParentProcessID, e.szExeFile ?? "");
            }
            finally { CloseHandle(snap); }
            return map;
        }

        /// <summary>看得見、有標題、不屬於別的視窗、不是工具視窗、沒被系統藏起來（別的虛擬桌面、UWP 收起來的）的頂層視窗，按 Z 順序</summary>
        static List<Win> TopWindows()
        {
            var list = new List<Win>();
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
                if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
                if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                var len = GetWindowTextLength(h);
                if (len <= 0) return true;
                var sb = new StringBuilder(len + 1);
                GetWindowText(h, sb, sb.Capacity);
                GetWindowThreadProcessId(h, out var pid);
                list.Add(new Win { Handle = h, Pid = (int)pid, Title = sb.ToString() });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        /// <summary>pid 掛在一個看得見的經典主控台視窗上：返回那個視窗（屬於 conhost.exe）。只在 --whoami 這個一次性程序裡用</summary>
        static IntPtr ConsoleWindowOf(int pid)
        {
            if (!AttachConsole((uint)pid)) return IntPtr.Zero;
            try { var h = GetConsoleWindow(); return h != IntPtr.Zero && IsWindowVisible(h) ? h : IntPtr.Zero; }
            finally { FreeConsole(); }
        }

        const uint TH32CS_SNAPPROCESS = 2;
        const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, DWMWA_CLOAKED = 14, SW_RESTORE = 9;
        const uint GW_OWNER = 4, KEYEVENTF_KEYUP = 2;
        const byte VK_MENU = 0x12;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)] static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)] static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool AttachConsole(uint pid);
        [DllImport("kernel32.dll")] static extern bool FreeConsole();
        [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    }
}
