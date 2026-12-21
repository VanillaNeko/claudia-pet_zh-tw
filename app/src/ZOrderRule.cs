using System;
using System.Collections.Generic;

namespace Claudia
{
    static class ZOrderRule
    {
        /// <summary>桌面和工作列視窗類</summary>
        public static bool IsShell(string cls) =>
            cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd";

        /// <summary>隱藏時只插到外部普通視窗下方，避開桌面、工作列和自己的選單。</summary>
        public static bool TuckBelow(string frontClass, bool frontIsOurs) =>
            !frontIsOurs && !string.IsNullOrEmpty(frontClass) && !IsShell(frontClass);

    }
}
