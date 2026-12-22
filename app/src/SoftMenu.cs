using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace Claudia
{
    /// <summary>
    /// 本地加的：右鍵選單換成柔和樣式，參照 dsh-pet 的選單（白底、圓角、細淺邊、柔和陰影、圓角懸停塊），
    /// 懸停色用 Claude 娘自己的主題橙（#e8a33d 淡化），不用 dsh-pet 的淺藍。
    /// 圓角和陰影交給 Windows 11 的 DWM（選單視窗本身變圓角），Windows 10 上退回直角，其他樣式照常。
    /// </summary>
    static class SoftMenu
    {
        static readonly Color Back = Color.White;
        static readonly Color Text = Color.FromArgb(0x2b, 0x2b, 0x2b);
        static readonly Color TextDisabled = Color.FromArgb(0xa8, 0xa8, 0xa8);
        static readonly Color Hover = Color.FromArgb(0xFB, 0xEE, 0xDB);        // #e8a33d 約 18% 疊在白底上
        static readonly Color HoverEdge = Color.FromArgb(0xF3, 0xD9, 0xB0);    // 懸停塊的一圈淡橙描邊
        static readonly Color Arrow = Color.FromArgb(0x9a, 0xa0, 0xa6);
        static readonly Color Line = Color.FromArgb(0xEE, 0xEA, 0xE5);
        static readonly Color Border = Color.FromArgb(0xE2, 0xDD, 0xD6);       // 約等於 rgba(0,0,0,.12)，略帶暖色
        // 選單項橫向尺寸（96 DPI 下的畫素，按螢幕縮放放大）：TextOrigin 是 WinForms 按 Padding.Left = 6 畫字的起點，
        // 最長那項文字的最後一筆後面統一留 RightBlank（三級一樣）；有子選單的箭頭 WinForms 畫在離右邊約 12 處，落在這段留白裡
        const int TextOrigin = 12, RightBlank = 32, ArrowGap = 8;
        static Font baseFont, font;
        static readonly System.Collections.Generic.Dictionary<int, Font> fonts = new System.Collections.Generic.Dictionary<int, Font>();
        static Forms.Padding itemPadding = new Forms.Padding(6, 4, 6, 4);
        static float menuScale = 1;   // 這次選單彈出那個螢幕的縮放（1 = 100%）：寬度、箭頭位置按它算
        static readonly Renderer renderer = new Renderer();

        /// <summary>
        /// 套上柔和樣式，按選單彈出那個螢幕（滑鼠所在的螢幕）的縮放定大小。
        /// WinForms（.NET Framework，沒在 App.config 裡開按顯示器縮放）裡，字號換成畫素、選單的 DeviceDpi 都按「系統縮放」
        /// （登入時主螢幕的縮放）算，選單彈到縮放不同的另一個螢幕上就整個大一圈 / 小一圈：2026-11-22 使用者主螢幕是筆記本 2K 150%，
        /// 在外接 1080p 100% 上選單大了一半。所以字號和內邊距乘「這個螢幕的縮放 ÷ 系統縮放」，寬度、箭頭按這個螢幕的縮放算；
        /// 在和系統縮放一樣的螢幕上比例是 1，和原來完全一樣
        /// </summary>
        public static void Apply(Forms.ToolStripDropDown menu)
        {
            if (baseFont == null)
            {
                try { baseFont = new Font("Microsoft YaHei UI", 9.75f); } catch { baseFont = Forms.SystemInformation.MenuFont; }
            }
            float monitor = MonitorDpi(Forms.Cursor.Position), system = SystemDpi();
            menuScale = monitor / 96f;
            float ratio = monitor / system;
            var key = (int)Math.Round(ratio * 100);
            if (!fonts.TryGetValue(key, out font))
                fonts[key] = font = key == 100 ? baseFont : new Font(baseFont.FontFamily, baseFont.SizeInPoints * ratio, baseFont.Style);
            int px(int v) => Math.Max(1, (int)Math.Round(v * ratio));
            itemPadding = new Forms.Padding(px(6), px(4), px(6), px(4));
            Style(menu);
        }

        /// <summary>某一點所在顯示器的縮放（DPI，96 = 100%）；查不到就當和系統縮放一樣</summary>
        static float MonitorDpi(Point p)
        {
            try
            {
                var monitor = MonitorFromPoint(p, 2 /* MONITOR_DEFAULTTONEAREST */);
                if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var x, out _) == 0 && x > 0) return x;
            }
            catch { }
            return SystemDpi();
        }
        /// <summary>系統縮放（GDI 把字號換成畫素按的就是它）</summary>
        static float SystemDpi()
        {
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiY > 0 ? g.DpiY : 96; }
            catch { return 96; }
        }
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point pt, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

        static void Style(Forms.ToolStripDropDown dd)
        {
            dd.Renderer = renderer;
            dd.Font = font;
            dd.BackColor = Back;
            // 不設 Padding / MinimumSize：兩個邊欄都關掉後 WinForms 不認 Padding（讀回來總是左 8 右 1），
            // MinimumSize 撐寬了視窗卻不撐寬選單項，右邊留一大塊空白，下一級還按選單項右邊緣擺、蓋住這塊空白
            if (dd is Forms.ToolStripDropDownMenu m) { m.ShowImageMargin = false; m.ShowCheckMargin = false; }
            if (!(dd.Tag is string t && t == "soft"))
            {
                dd.Tag = "soft";
                dd.Opening += (_, __) => FitWidth(dd);
                dd.Opened += (_, __) => { Round(dd); KeepDirection(dd); };
            }
            foreach (Forms.ToolStripItem it in dd.Items)
            {
                it.Font = font;
                it.ForeColor = Text;
                if (it is Forms.ToolStripSeparator) continue;
                it.Padding = itemPadding;
                if (it is Forms.ToolStripMenuItem mi && mi.HasDropDownItems)
                {
                    if (!(mi.DropDown.Tag is string st && st == "soft")) EnsureExpand(mi);   // 只掛一次
                    Style(mi.DropDown);
                }
            }
        }

        /// <summary>
        /// 補救 WinForms 不展開子選單的缺陷：從「動作」斜著移進二級、途中擦過一級的別項時，WinForms 的 MenuTimer 正在
        /// 「換到那一項」的過渡裡（MenuShowDelay，預設 400 毫秒），這期間進入的二級項不會啟動展開計時，之後停多久都只有反白、不展開。
        /// 所以自己也計時，比 WinForms 晚一點：到時還選著、還沒展開就幫它展開；平常 WinForms 已經先展開，這裡什麼都不做
        /// </summary>
        static void EnsureExpand(Forms.ToolStripMenuItem item)
        {
            item.MouseEnter += (_, __) =>
            {
                if (expandTimer == null)
                {
                    expandTimer = new Forms.Timer { Interval = Forms.SystemInformation.MenuShowDelay + 100 };
                    expandTimer.Tick += (___, ____) => ExpandPending();
                }
                expandTimer.Stop();
                expandItem = item;
                expandTimer.Start();
            };
            item.MouseLeave += (_, __) => { if (expandItem == item) { expandTimer.Stop(); expandItem = null; } };
        }
        static Forms.Timer expandTimer;
        static Forms.ToolStripMenuItem expandItem;   // 滑鼠停著、等著看要不要幫忙展開的那一項
        static void ExpandPending()
        {
            expandTimer.Stop();
            var item = expandItem; expandItem = null;
            if (item == null || item.IsDisposed || !item.Selected || !item.Enabled || item.DropDown.Visible) return;
            if (item.GetCurrentParent()?.Visible == true) item.ShowDropDown();   // 選單已經關了就不展開
        }

        /// <summary>
        /// 視窗寬度對齊選單項。兩個邊欄都關掉時 WinForms 把選單項排得比視窗寬 11 畫素（從 x=0 排起），
        /// 下一級按選單項右邊緣擺，於是向右展開時兩級之間空出一條縫，向左展開時又壓進上一級。
        /// </summary>
        static void FitWidth(Forms.ToolStripDropDown dd)
        {
            // 選單項寬度自己定：WinForms 給每項右邊預留的一截（箭頭列 + 內邊距）太長，最長那項文字後面還空 54–68 畫素。
            // 改成 文字左邊距 + 最長文字 + 統一的右邊留白，三級一樣寬的留白；有子選單的箭頭畫在留白裡（見 OnRenderArrow）
            float s = menuScale;   // 不用 dd.DeviceDpi：那是系統縮放，不是選單所在那個螢幕的（見 Apply）
            int text = 0, hItem = 0;
            foreach (Forms.ToolStripItem it in dd.Items)
            {
                if (!(it is Forms.ToolStripMenuItem) || !it.Available) continue;
                text = Math.Max(text, InkRight(it.Text, it.Font));
            }
            int itemW = (int)Math.Round(TextOrigin * s) + text + (int)Math.Round(RightBlank * s);
            foreach (Forms.ToolStripItem it in dd.Items)
            {
                if (!(it is Forms.ToolStripMenuItem)) continue;
                it.AutoSize = true;
                hItem = it.GetPreferredSize(Size.Empty).Height;
                it.AutoSize = false;
                it.Size = new Size(itemW, hItem);
            }
            dd.AutoSize = true;          // 先讓它照常量一遍（系統匣選單每次重填，上次的寬度不能留著）
            dd.PerformLayout();
            int w = 0;
            // 只看選單項：分隔線會被 WinForms 拉滿整個視窗，算進來就把視窗按舊寬度撐住了
            foreach (Forms.ToolStripItem it in dd.Items) if (it.Available && it is Forms.ToolStripMenuItem) w = Math.Max(w, it.Bounds.Right);
            if (w <= 0) return;
            int h = dd.PreferredSize.Height;
            dd.AutoSize = false;
            dd.Size = new Size(w, h);
        }

        /// <summary>
        /// 文字最後一筆（有墨的最右一列）離起筆點多遠。量字寬的介面會把字形自帶的空白算進去，
        /// 全形「）」一個就多出十來畫素，結尾是括號的那級留白會比別的級寬一截，所以畫出來找墨
        /// </summary>
        static readonly System.Collections.Generic.Dictionary<string, int> inkCache = new System.Collections.Generic.Dictionary<string, int>();
        static int InkRight(string text, Font f)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var key = f.Name + "|" + f.Size + "|" + text;
            if (inkCache.TryGetValue(key, out var v)) return v;
            var size = Forms.TextRenderer.MeasureText(text, f, Size.Empty, Forms.TextFormatFlags.NoPadding);
            v = size.Width;
            using (var bmp = new Bitmap(size.Width + 8, size.Height + 4))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White);
                    Forms.TextRenderer.DrawText(g, text, f, Point.Empty, Color.Black, Color.White, Forms.TextFormatFlags.NoPadding);
                }
                for (int x = bmp.Width - 1; x >= 0; x--)
                {
                    bool ink = false;
                    for (int y = 0; y < bmp.Height && !ink; y++) { var c = bmp.GetPixel(x, y); ink = c.R < 160 && c.G < 160 && c.B < 160; }
                    if (ink) { v = x + 1; break; }
                }
            }
            inkCache[key] = v;
            return v;
        }

        /// <summary>
        /// 這一級是往左開的，它的下一級也往左開。WinForms 每一級都重新先試右邊：
        /// 二級因為螢幕右邊放不下翻到了一級左邊，三級就又朝右開、整塊蓋在一級上面，滑鼠在上面移動時會閃。
        /// 往左放不下時 WinForms 自己會再翻回右邊。
        /// </summary>
        static void KeepDirection(Forms.ToolStripDropDown dd)
        {
            var parent = (dd.OwnerItem as Forms.ToolStripItem)?.Owner as Forms.ToolStripDropDown;
            bool leftward = parent != null && dd.Bounds.Right <= parent.Bounds.Left + 1;
            foreach (Forms.ToolStripItem it in dd.Items)
                if (it is Forms.ToolStripMenuItem mi && mi.HasDropDownItems)
                    mi.DropDownDirection = leftward ? Forms.ToolStripDropDownDirection.Left : Forms.ToolStripDropDownDirection.Default;
        }

        // ---- Windows 11：讓選單視窗本身變圓角，並給一圈淺色細邊（陰影 DWM 會自動給圓角視窗加） ----
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2, DWMWA_BORDER_COLOR = 34;
        static void Round(Forms.ToolStripDropDown dd)
        {
            try
            {
                if (!dd.IsHandleCreated) return;
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(dd.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                int color = Border.R | (Border.G << 8) | (Border.B << 16);   // COLORREF = 0x00BBGGRR
                DwmSetWindowAttribute(dd.Handle, DWMWA_BORDER_COLOR, ref color, sizeof(int));
            }
            catch { /* 老系統沒有這兩個屬性：保持直角 */ }
        }

        static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        sealed class Renderer : Forms.ToolStripProfessionalRenderer
        {
            public Renderer() { RoundedEdges = false; }

            protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e) => e.Graphics.Clear(Back);
            protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e) { /* 邊框交給 DWM（圓角視窗自帶細邊） */ }
            protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e) { }

            protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected || !e.Item.Enabled) return;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var r = new Rectangle(1, 1, e.Item.Width - 3, e.Item.Height - 3);
                using (var path = RoundRect(r, 6))
                using (var fill = new SolidBrush(Hover))
                using (var pen = new Pen(HoverEdge))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }
            }

            protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Text : TextDisabled;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = Arrow;
                if (e.Item != null)
                {
                    // 選單項定寬後 WinForms 把箭頭貼到離右邊兩三畫素，挪回離邊 ArrowGap（和左邊文字的 13 差不多對稱）
                    var r = e.ArrowRectangle;
                    float s = menuScale;
                    r.X = e.Item.Width - (int)Math.Round(ArrowGap * s) - r.Width;
                    e.ArrowRectangle = r;
                }
                base.OnRenderArrow(e);
            }

            protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using (var pen = new Pen(Line)) e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
            }
        }
    }
}
