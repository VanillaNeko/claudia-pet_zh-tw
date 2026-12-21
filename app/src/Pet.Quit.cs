using System;
using System.IO;
using System.Windows;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 退出 ----------------
        // Claude Code 外掛在工作階段開始、你發訊息時調 claudia-pet.exe --ensure，她不在就叫出來（見 Ensure.cs）。
        // 從選單手動退出 = 這會兒不想看到她：記下 user-quit，之後 --ensure 先不叫她；重開機後作廢，自己按兩下開啟也會清掉（見 Program）。
        public static string UserQuitFlag => Path.Combine(Store.Data, "user-quit");

        bool leaving;

        /// <summary>選單裡的「退出」：記下是你讓她走的，再揮手走</summary>
        void QuitByUser()
        {
            try { File.WriteAllText(UserQuitFlag, ""); } catch { }
            Leave();
        }

        /// <summary>揮手再走</summary>
        void Leave()
        {
            if (leaving) return;
            leaving = true;
            Js("farewell(null, 2000)");
            After(2000, Quit);
        }

        public void Quit()
        {
            StopMotion();
            if (hwnd != IntPtr.Zero) UnregisterHotKey(hwnd, HotKeyId);
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            UnregisterAppBar();
            Application.Current.Shutdown();
        }
    }
}
