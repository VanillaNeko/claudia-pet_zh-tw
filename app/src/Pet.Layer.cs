using System;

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
            if (!c) UpdateDeskLayer();   // 出來後馬上按層級設定擺好
            UpdatePageHidden();
        }
        void UpdatePageHidden() => Js($"setPageHidden({(concealed || sessionLocked || !placed ? "true" : "false")})");
    }
}
