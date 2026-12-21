using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Claudia
{
    /// <summary>
    /// claudia-pet.exe --ensure：Claude Code 外掛在工作階段開始、你發訊息時用它把桌寵叫出來。
    /// 已經在跑就什麼都不做；你從選單退出過也不開（重開機後、或自己按兩下開啟後恢復）。
    /// 用 CREATE_BREAKAWAY_FROM_JOB 起一個獨立的程序：外掛是 Claude Code 的子程序，工作階段結束時會連帶清掉整棵程序樹，桌寵不能跟著被清掉。
    /// </summary>
    static class Ensure
    {
        public static string MutexName => @"Local\Claudia-" + Environment.UserName;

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
                var bootAt = DateTime.UtcNow - TimeSpan.FromMilliseconds(GetTickCount64());
                if (File.GetLastWriteTimeUtc(quit) > bootAt) return "不開啟：你從選單退出過（重開機後、或自己開啟後恢復）";
            }
            return Launch(Process.GetCurrentProcess().MainModule.FileName, "");
        }

        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();   // 開機到現在的毫秒數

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
