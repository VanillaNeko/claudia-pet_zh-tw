using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Claudia
{
    /// <summary>
    /// claudia-pet.exe --ensure：Claude Code 外掛、桌面端 MCP 用它把桌寵叫出來。
    /// 已經在跑就什麼都不做；你從選單退出過、而 Claude 是在那之前就開著的，也不開（等 Claude 重開或重啟電腦）。
    /// 用 CREATE_BREAKAWAY_FROM_JOB 起一個獨立的程序：外掛和 MCP 都是 Claude 的子程序，Claude 重啟 / 更新時會連帶清掉它們的整棵程序樹，
    /// 桌寵不能跟著被清掉（她自己會在 Claude 關掉後退出，見 Pet.Follow.cs）。
    /// </summary>
    static class Ensure
    {
        public static string MutexName => @"Local\Claudia-" + Environment.UserName;
        /// <summary>由 Claude 叫出來的帶這個引數，自己按兩下開啟的沒有：第一次執行時據此選執行方式（見 Program）</summary>
        public const string ByClaudeArg = "--by-claude";

        public static bool PetRunning()
        {
            try { using (Mutex.OpenExisting(MutexName)) return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }
        }

        /// <summary>返回這次的結果（寫進記錄檔，排查「為什麼沒出來」用）</summary>
        public static string Run()
        {
            if (PetRunning()) return "已經在跑";
            var quit = Pet.UserQuitFlag;
            if (File.Exists(quit))
            {
                var quitAt = File.GetLastWriteTimeUtc(quit);
                var claudeAt = ClaudeStartedAt();
                if (claudeAt == null || claudeAt <= quitAt) return "不開啟：你從選單退出過，這個 Claude 是在那之前就開著的";
            }
            return Launch(Process.GetCurrentProcess().MainModule.FileName, ByClaudeArg);
        }

        /// <summary>Claude 桌面端最早的那個程序是什麼時候開的（UTC）；沒開返回 null</summary>
        static DateTime? ClaudeStartedAt()
        {
            DateTime? first = null;
            foreach (var p in Process.GetProcessesByName("claude"))
            {
                try
                {
                    var path = p.MainModule?.FileName ?? "";
                    if (path.IndexOf(@"\WindowsApps\Claude_", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var t = p.StartTime.ToUniversalTime();
                    if (first == null || t < first) first = t;
                }
                catch { }
                finally { p.Dispose(); }
            }
            return first;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO { public int cb; public string lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessW(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000, CREATE_NEW_PROCESS_GROUP = 0x00000200;

        static string Launch(string exe, string args)
        {
            var cmd = $"\"{exe}\"" + (args == "" ? "" : " " + args);
            var dir = Path.GetDirectoryName(exe);
            foreach (var flags in new[] { CREATE_BREAKAWAY_FROM_JOB | CREATE_NEW_PROCESS_GROUP, CREATE_NEW_PROCESS_GROUP })   // 程序組不許脫離時退回普通啟動
            {
                var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
                if (CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, dir, ref si, out var pi))
                {
                    CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
                    return (flags & CREATE_BREAKAWAY_FROM_JOB) != 0 ? $"已開啟（獨立程序 {pi.dwProcessId}）" : $"已開啟（程序 {pi.dwProcessId}，沒能脫離 Claude 的程序組）";
                }
            }
            return "開啟失敗：錯誤 " + Marshal.GetLastWin32Error();
        }
    }
}
