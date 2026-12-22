using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Web.WebView2.WinForms;
using Forms = System.Windows.Forms;

namespace Claudia
{
    /// <summary>
    /// 放桌寵網頁的視窗，照 CrossPet（app/windows/src/DirectHost.cs，MIT）改的：普通 WinForms 視窗去掉重定向畫布
    /// （WS_EX_NOREDIRECTIONBITMAP）+ 普通 WebView2 子視窗，網頁由系統（DWM）直接合成，透明的地方逐畫素透出後面。
    /// 以前用 WPF 透明視窗 + WebView2CompositionControl（把網頁每一幀截下來貼進 WPF）：
    /// - 換屏 / 換系統縮放後網頁區域停在舊縮放的畫素上，補對齊、換新控制元件都不行，只有重啟才對（2026-11-22，WebView2 157）；
    /// - 外殼佔用和網頁幀率成正比（每一幀都要拷進透明視窗，2026-11-06 實測待機外殼 15%）；
    /// - 介面執行緒一停，畫面就凍在半截；反覆藏、放還有機率讓 WPF 渲染執行緒掛掉（UCEERR_RENDERTHREADFAILURE）。
    /// 普通 WebView2 子視窗自己跟著顯示器縮放走，畫面也不經介面執行緒。
    /// 滑鼠：分層視窗（WS_EX_LAYERED，整體不透明度 255）+ 按滑鼠位置切 WS_EX_TRANSPARENT——滑鼠在能點的那幾塊上才接，別處穿到後面的視窗。
    /// 網頁直接收滑鼠，setPointerBridge(true) 後把按下、拖曳、按一下、右鍵交給外殼（見 index.html 和 Pet.Mouse.cs）。
    /// 視窗位置、大小一律是物理畫素。置頂不在這裡管：由 Pet.Fullscreen 的 UpdateDeskLayer 按三檔擺
    /// </summary>
    sealed class DirectHost : Forms.Form
    {
        public WebView2 Web { get; private set; } = NewWeb();
        static WebView2 NewWeb() => new WebView2 { DefaultBackgroundColor = Color.Transparent, Dock = Forms.DockStyle.Fill };
        readonly DispatcherTimer passTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        List<Rectangle> hitRects = new List<Rectangle>();   // 能點的那幾塊，視窗內的物理畫素
        byte alpha = 255;

        /// <summary>視窗收到的訊息先給它看（第一隻的全域快速鍵 WM_HOTKEY）：返回 true = 處理掉了</summary>
        public Func<int, IntPtr, bool> MessageHook { get; set; }
        /// <summary>每條視窗訊息都通知一下（msg、wParam、lParam），不攔截</summary>
        public event Action<int, IntPtr, IntPtr> RawMessage;

        /// <summary>一直讓滑鼠穿過（藏起來時）：不管滑鼠在哪都不接</summary>
        public bool ForcePassThrough
        {
            get => forcePass;
            set { forcePass = value; UpdatePassThrough(); SyncPassTimer(); }
        }
        bool forcePass;
        /// <summary>人不在（鎖定螢幕）：不用看滑鼠在哪</summary>
        public bool Away { set { away = value; SyncPassTimer(); } }
        bool away;
        /// <summary>一直穿著、或人不在時，滑鼠在哪都一樣：計時器停掉，不白白每秒醒 30 次</summary>
        void SyncPassTimer()
        {
            if (forcePass || away || IsDisposed) passTimer.Stop();
            else if (!passTimer.IsEnabled) passTimer.Start();
        }

        public DirectHost(string title, int width, int height)
        {
            Text = title;
            FormBorderStyle = Forms.FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = Forms.FormStartPosition.Manual;
            AutoScaleMode = Forms.AutoScaleMode.None;   // 大小由外殼按畫布 × 人物大小 × 系統縮放算好，不讓 WinForms 再縮
            Bounds = new Rectangle(-10000, -10000, width, height);   // 先放螢幕外，拿到視窗控制代碼後按畫素擺到該在的位置
            Controls.Add(Web);
            passTimer.Tick += (_, __) => UpdatePassThrough();
            passTimer.Start();
        }

        protected override bool ShowWithoutActivation => true;
        protected override Forms.CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_NOREDIRECTIONBITMAP | WS_EX_LAYERED | WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetLayeredWindowAttributes(Handle, 0, alpha, LWA_ALPHA);
        }
        protected override void OnPaintBackground(Forms.PaintEventArgs e) { }   // 沒有重定向畫布，畫了也看不見
        protected override void WndProc(ref Forms.Message m)
        {
            RawMessage?.Invoke(m.Msg, m.WParam, m.LParam);   // 只通知、不攔（AppBar 的全螢幕通知要 lParam，見 Pet.Fullscreen）
            if (MessageHook != null && MessageHook(m.Msg, m.WParam)) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
            // 換到縮放不同的螢幕、改了系統縮放：外殼按新縮放重設物理畫素大小（Pet.Start 裡接）。
            // 不靠 Form.DpiChanged：.NET Framework 上它要在 App.config 裡另開 WinForms 的按顯示器縮放才會來
            if (m.Msg == WM_DPICHANGED) DpiScaleChanged?.Invoke(this, EventArgs.Empty);
        }
        /// <summary>視窗所在螢幕的系統縮放變了（WM_DPICHANGED）</summary>
        public event EventHandler DpiScaleChanged;
        const int WM_DPICHANGED = 0x02E0;

        /// <summary>瀏覽器程序掛了（網頁控制元件廢了）：換一個新的網頁控制元件，返回舊的（呼叫方 Dispose）</summary>
        public WebView2 ReplaceWeb()
        {
            var old = Web;
            Web = NewWeb();
            Controls.Remove(old);
            Controls.Add(Web);
            return old;
        }

        /// <summary>整個視窗的不透明度：藏起來時 0（以前 WPF 視窗的 Opacity = 0）</summary>
        public void SetVisible(bool on)
        {
            alpha = on ? (byte)255 : (byte)0;
            if (IsHandleCreated) SetLayeredWindowAttributes(Handle, 0, alpha, LWA_ALPHA);
        }

        public void SetHitRects(IEnumerable<Rectangle> rects) { hitRects = rects.ToList(); UpdatePassThrough(); }
        /// <summary>現在用著的能點區域（外殼測試 tests/MotionHandoff.cs 看）</summary>
        public IReadOnlyList<Rectangle> HitRects => hitRects;

        /// <summary>滑鼠在能點的那幾塊上才接。按住左鍵時不改：拖曳中（視窗跟著滑鼠走），或在別的視窗上按著拖過來</summary>
        void UpdatePassThrough()
        {
            if (!IsHandleCreated || IsDisposed) return;
            bool over = false;
            if (!forcePass)
            {
                if ((Forms.Control.MouseButtons & Forms.MouseButtons.Left) != 0) return;
                Native.GetWindowRect(Handle, out var wr);
                var p = Forms.Cursor.Position;
                var local = new Point(p.X - wr.Left, p.Y - wr.Top);
                over = hitRects.Any(r => r.Contains(local));
            }
            var ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            var want = over ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT;
            if (want != ex) Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, want);
        }

        /// <summary>視窗所在螢幕的系統縮放（1 = 100%）</summary>
        public double DpiScale
        {
            get
            {
                if (!IsHandleCreated) return 1;
                try { var d = GetDpiForWindow(Handle); return d > 0 ? d / 96.0 : 1; } catch { return 1; }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) passTimer.Stop();
            base.Dispose(disposing);
        }

        const int WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        const uint LWA_ALPHA = 2;
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    }
}
