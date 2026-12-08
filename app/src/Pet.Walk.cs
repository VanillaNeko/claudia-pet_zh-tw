using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Media;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 自己走路 ----------------
        // 網頁定方向、速度（物理畫素 / 秒）、走多久，發來 {walk: {dir, speed, ms}}；這裡逐幀平移視窗，只走水平方向、不出 Claude 視窗。
        // 走夠了、走到邊、這邊沒地方走、被拖曳 / 隱藏 / Claude 不見了都停下，記下新位置，再告訴網頁 walkEnded(原因)。
        // 網頁發 {walk: null} 是它自己先停了（換了別的狀態），這裡停下、記位置，不再回話
        bool walking;
        int walkDir;
        double walkSpeed, walkX;
        long walkUntil, walkLast;
        static readonly Stopwatch walkClock = Stopwatch.StartNew();
        const int WalkMinRoom = 24;   // 這邊離 Claude 視窗邊不到這麼多畫素就算沒地方走

        void HandleWalk(Dictionary<string, object> w)
        {
            if (w == null) { StopWalk(null); return; }
            if (!w.TryGetValue("dir", out var d) || !w.TryGetValue("speed", out var s) || !w.TryGetValue("ms", out var t)) return;
            double dir, speed, ms;
            try { dir = Convert.ToDouble(d); speed = Convert.ToDouble(s); ms = Convert.ToDouble(t); } catch { return; }
            if (double.IsNaN(speed) || speed <= 0 || speed > 2000 || double.IsNaN(ms) || ms <= 0 || ms > 60000 || (dir != 1 && dir != -1)) return;
            StopWalk(null);
            if (dragging || flying || concealed || sessionLocked || hwnd == IntPtr.Zero || !AreaRect(out var c)) { Js("walkEnded('blocked')"); return; }
            Native.GetWindowRect(hwnd, out var r);
            var (ml, _, mr) = BodyMargins();   // 走到人物本體碰到邊為止（見 Pet.Follow.cs）
            var room = dir < 0 ? r.Left - (c.Left - ml) : (c.Right + mr) - r.Right;
            if (room < WalkMinRoom) { Js("walkEnded('blocked')"); return; }
            walking = true; walkDir = (int)dir; walkSpeed = speed; walkX = r.Left;
            walkLast = walkClock.ElapsedMilliseconds; walkUntil = walkLast + (long)ms;
            if (walkTimer == null)
            {
                walkTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
                walkTimer.Tick += WalkFrame;
            }
            walkTimer.Start();
        }
        // 每幀挪一次。以前掛在 WPF 的 CompositionTarget.Rendering 上；換成 DirectHost 後螢幕上沒有 WPF 視窗在畫，它不一定還來，
        // 改用 16 毫秒（約 60 次 / 秒）的計時器（同 Pet.Physics.cs 的 dragPump）。走多遠按實際經過的時間算，計時器早晚一點不影響速度
        System.Windows.Threading.DispatcherTimer walkTimer;

        void WalkFrame(object sender, EventArgs e)
        {
            if (!walking) { walkTimer?.Stop(); return; }
            if (dragging || flying) { StopWalk(null); return; }   // 拖曳接管
            if (concealed || sessionLocked || !AreaRect(out var c)) { StopWalk("done"); return; }
            var now = walkClock.ElapsedMilliseconds;
            var dt = Math.Min(0.1, (now - walkLast) / 1000.0); walkLast = now;
            Native.GetWindowRect(hwnd, out var r);
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            walkX += walkDir * walkSpeed * dt;
            var edge = false;
            var (ml, _, mr) = BodyMargins();
            if (walkX <= c.Left - ml) { walkX = c.Left - ml; edge = true; }
            if (walkX >= c.Right - w + mr) { walkX = c.Right - w + mr; edge = true; }
            var x = (int)Math.Round(walkX);
            if (x != r.Left) Native.MoveTo(hwnd, x, r.Top);
            // 只在記憶體裡跟著改離右下角的距離：Claude 視窗這時候挪了，跟隨也按走到的新位置擺
            if (!desktopMode) { offRight = c.Right - (x + w); offBottom = c.Bottom - (r.Top + h); }
            if (edge) StopWalk("edge");
            else if (now >= walkUntil) StopWalk("done");
        }

        /// <summary>停下並記下位置；reason 不為空時告訴網頁</summary>
        void StopWalk(string reason)
        {
            if (!walking) return;
            walking = false;
            walkTimer?.Stop();
            if (hwnd != IntPtr.Zero) SavePosition();
            if (reason != null) Js($"walkEnded('{reason}')");
        }
    }
}
