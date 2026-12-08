using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---- 藏起來 / 露出來 ----
        // 「隱身」：視窗一直開著，不透明度 0、滑鼠穿過整個視窗、取消置頂（不壓在全螢幕遊戲 / 影片上面），網頁動畫暫停。
        // （以前是 WPF 視窗：反覆 Hide / Show 有機率讓 WPF 渲染執行緒掛掉，所以一直這麼藏；換成 DirectHost 後照舊，省得視窗來回建）
        bool concealed, sessionLocked;
        void SetConcealed(bool c)
        {
            if (Host == null || concealed == c) return;
            concealed = c;
            if (c) { openMenu?.Close(); Host.SetVisible(false); if (hwnd != IntPtr.Zero) Native.DropFromTop(hwnd); }
            else Host.SetVisible(true);
            // 藏著時滑鼠穿過整個視窗：不透明度 0 也照樣接滑鼠（Windows 看的是每個畫素自己的透明度，見 ConcealStyle），
            // DirectHost 平時又按滑鼠位置切穿透，所以交給它一直穿著
            Host.ForcePassThrough = c || ClickThrough;   // 開著滑鼠穿透時露出來也照樣穿（Pet.Fullscreen）
            if (!c) UpdateDeskLayer();   // 桌面模式：出來後馬上按層級設定擺好
            UpdateFollowMark();   // 藏起來就不算排在 Claude 上面那一組裡了
            UpdatePageHidden();
        }
        void UpdatePageHidden() => Js($"setPageHidden({(concealed || sessionLocked || !shownInClaude ? "true" : "false")})");

        // 跟著 Claude 時層級由 PlaceAbove 排、不能置頂；桌面模式的層級見 Pet.Fullscreen 的 UpdateDeskLayer
        void ApplyLayer()
        {
            if (desktopMode || hwnd == IntPtr.Zero) return;
            if ((Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) & 0x8 /* WS_EX_TOPMOST */) != 0)
                Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
    }
}
