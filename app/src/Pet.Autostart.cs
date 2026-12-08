using System;
using System.IO;
using System.Windows;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 退出 ----------------
        // 她由 Claude 拉起（Claude Code 外掛、桌面端 MCP 都調 claudia-pet.exe --ensure，見 Ensure.cs），Claude 關了她自己走（Pet.Follow.cs）。
        // 從選單手動退出 = 這會兒不想看到她：記下 user-quit（看檔案修改時間），在那之前就開著的 Claude 不再把她叫出來；
        // Claude 關掉重開、重啟電腦後作廢，自己按兩下開啟也會清掉（見 Program）。
        public static string UserQuitFlag => Path.Combine(Store.Data, "user-quit");

        /// <summary>選單裡的「退出」：只走這一隻（請負責人把我從名單去掉，它再叫我揮手走）</summary>
        void QuitSelf()
        {
            if (hub != null) hub.Request("leave");
            else Leave();
        }

        public void Quit()
        {
            StopMotion();
            if (hwnd != IntPtr.Zero) FollowNative.Mark(hwnd, IntPtr.Zero);   // 視窗銷燬前撕掉標記
            GiveUpLeading();
            hub?.Close();
            UnregisterAppBar();
            Application.Current.Shutdown();
        }
    }
}
