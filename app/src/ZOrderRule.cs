using System;
using System.Collections.Generic;

namespace Claudia
{
    static class ZOrderRule
    {
        /// <summary>跟同一個 Claude 視窗的桌寵排成一組（2026-11-27，照 Codex 的方案）：從 Claude 往上看，看不見的視窗跳過，
        /// 連著遇到的同組桌寵（視窗上貼著同一個 Claude 的標記）都算排好了；這一段裡有自己就不用動。
        /// 先碰到別的看得見的視窗，說明自己掉出了隊伍，要插回 Claude 正上方。
        /// 原來每隻都要求「緊挨 Claude 的就是我」：兩隻跟同一個視窗時互相插隊，每 0.1 秒（切視窗後每 1 毫秒）來回換一次</summary>
        /// <param name="above">從緊挨 Claude 的那個往上，依次是 (視窗, 看不看得見, 它貼的標記：跟著哪個 Claude，沒有是 0)</param>
        public static bool InClaudeStack(IEnumerable<(IntPtr h, bool visible, IntPtr mark)> above, IntPtr pet, IntPtr claude)
        {
            foreach (var (h, visible, mark) in above)
            {
                if (h == pet) return true;
                if (!visible) continue;
                if (mark == claude && claude != IntPtr.Zero) continue;   // 同組的另一隻
                return false;   // 別的看得見的視窗
            }
            return false;
        }

        /// <summary>桌面和工作列視窗類</summary>
        public static bool IsShell(string cls) =>
            cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd";

        /// <summary>隱藏時只插到外部普通視窗下方，避開桌面、工作列和自己的選單。</summary>
        public static bool TuckBelow(string frontClass, bool frontIsOurs) =>
            !frontIsOurs && !string.IsNullOrEmpty(frontClass) && !IsShell(frontClass);

    }
}
