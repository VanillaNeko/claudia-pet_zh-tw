using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 能點到的區域 ----------------
        // 網頁報來（hitRects 訊息，畫布座標）：桌寵本體、氣泡、名牌、額度。換成視窗裡的物理畫素交給 DirectHost：
        // 滑鼠在這幾塊上視窗才接，別處整個穿過去，點選直接落到後面的視窗（視窗比桌寵大，是給動作、氣泡留的空間）
        object[] hitRects, appliedHitRects;
        int appliedHitWidth;
        void UpdateHitRects()
        {
            if (Host == null || !ready || hitRects == null) return;
            var width = Host.Width;   // 物理畫素
            if (hitRects == appliedHitRects && width == appliedHitWidth) return;
            var zoom = width / pageW;   // 畫布畫素 → 視窗裡的物理畫素（畫布可能因為文字大小比 380 寬）
            Host.SetHitRects(HitRectsToWindow(hitRects, zoom));
            appliedHitRects = hitRects; appliedHitWidth = width;
        }
        static IEnumerable<System.Drawing.Rectangle> HitRectsToWindow(object[] rects, double zoom) =>
            rects.OfType<object[]>().Where(r => r.Length == 4).Select(r => new System.Drawing.Rectangle(
                (int)Math.Floor(Convert.ToDouble(r[0]) * zoom), (int)Math.Floor(Convert.ToDouble(r[1]) * zoom),
                (int)Math.Ceiling(Convert.ToDouble(r[2]) * zoom), (int)Math.Ceiling(Convert.ToDouble(r[3]) * zoom)));

        // ---------------- 滑鼠：按一下摸頭、拖曳換位置、右鍵選單 ----------------
        // 網頁收到滑鼠後交來（pointer 訊息，見 index.html 的 setPointerBridge）。以前是 WPF 視窗裡一層透明畫布自己接滑鼠。
        // 拖曳開始以後網頁就不再報了：軌跡由每幀從系統滑鼠歷史取，鬆手按物理按鍵狀態判斷（見 Pet.Physics.cs 的 PumpOnFrame）
        double downX, downY;   // 左鍵按下時滑鼠在螢幕上的位置（物理畫素）：拖曳從哪兒拎起來的
        bool pressed;          // 按下了、還沒開始拖、也還沒按一下
        bool HandlePointer(Dictionary<string, object> m)
        {
            if (!(m.TryGetValue("pointer", out var pv) && pv is string pointer)) return false;
            switch (pointer)
            {
                case "down":
                    StopMotion(); releasedEarly = false;   // 飛著的時候一把抓住
                    var cursor = Forms.Cursor.Position;
                    downX = cursor.X; downY = cursor.Y; pressed = true;
                    break;
                case "drag":
                    if (!pressed || dragging) break;
                    pressed = false;
                    // 訊息晚到時手可能早就鬆開了：按鍵確實還按著才開始拖曳。
                    // 前景程式權限比我們高時讀不到按鍵（見 PrimaryButtonDown），就信網頁：它是看著左鍵按著移動才報的
                    if (PrimaryButtonDown() || KeyStateBlocked()) BeginDrag(downX, downY);
                    break;
                case "up":
                    // 拖曳開始後網頁收到的鬆手。平常掛鉤和按鍵狀態早就收完尾了，這裡只補一種情況：
                    // 讀不到按鍵、手又在掛鉤掛上之前就鬆開，掛鉤等不到放開，拖曳停不下來
                    pressed = false;
                    if (dragging) { releasedEarly = true; EndDrag(hookUpSeen ? unchecked((int)hookUpAt) : Environment.TickCount); }
                    break;
                case "click":
                    pressed = false;
                    double x = m.TryGetValue("x", out var xv) ? Convert.ToDouble(xv) : 0, y = m.TryGetValue("y", out var yv) ? Convert.ToDouble(yv) : 0;
                    Js($"handleClick('pat', {Num(x)}, {Num(y)})");
                    break;
                case "menu":
                    pressed = false;
                    ui.BeginInvoke(new Action(ShowMenu));   // 等網頁控制元件的回呼返回再彈
                    break;
            }
            return true;
        }

        void ShowMenu()
        {
            openMenu?.Close();
            var menu = new Forms.ContextMenuStrip();
            FillMenu(menu);
            // 選單靠「程式失去焦點」來關，可桌寵視窗從不拿焦點（WS_EX_NOACTIVATE），點別的程式它收不到，選單一直掛著。
            // 開著時自己看：滑鼠在選單（含展開的子選單）外面按下就關
            var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            watch.Tick += (_, ___) =>
            {
                if (Forms.Control.MouseButtons != Forms.MouseButtons.None && !MenuCovers(menu, Forms.Cursor.Position)) menu.Close();
            };
            menu.Opened += (_, ___) => watch.Start();
            menu.Closed += (_, ___) =>
            {
                watch.Stop();
                if (openMenu == menu) openMenu = null;
                ui.BeginInvoke(new Action(menu.Dispose));
            };
            openMenu = menu;
            menu.Show(Forms.Cursor.Position);
        }

        /// <summary>開著的右鍵選單：藏起來（全螢幕、快速鍵）時一起關掉，不然桌寵藏了、選單還單獨掛在螢幕上</summary>
        Forms.ContextMenuStrip openMenu;

        static bool MenuCovers(Forms.ToolStripDropDown d, System.Drawing.Point p) =>
            d.Visible && (d.Bounds.Contains(p) || d.Items.OfType<Forms.ToolStripDropDownItem>().Any(i => i.HasDropDownItems && MenuCovers(i.DropDown, p)));
    }
}
