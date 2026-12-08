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
        // ---------------- 設定視窗（web/settings.html） ----------------
        static double Scale => Store.Settings.TryGetValue("size", out var v) && (v is double || v is int || v is decimal) &&
                               Convert.ToDouble(v) >= 0.6 && Convert.ToDouble(v) <= 1.6 ? Convert.ToDouble(v) : 1;
        static bool ShowName => !(Store.Settings.TryGetValue("showName", out var v) && v is bool b && !b);
        /// <summary>額度和電腦負載墊深色半透明底；沒存過 = 關</summary>
        static bool FootPanel => Store.Settings.TryGetValue("footPanel", out var v) && v is bool b && b;
        /// <summary>文字大小（只在解鎖時用）和鎖：沒存過 = 鎖著，文字跟著人物，和以前一樣</summary>
        static double TextScale => Store.Settings.TryGetValue("textSize", out var v) && (v is double || v is int || v is decimal) &&
                                   Convert.ToDouble(v) >= 0.6 && Convert.ToDouble(v) <= 1.6 ? Convert.ToDouble(v) : 1;
        static bool TextLinked => !(Store.Settings.TryGetValue("textLinked", out var v) && v is bool b && !b);
        static string Num(double d) => d.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>調整大小時的視窗錨點：
        /// Corner = 啟動 / 網頁過載，存下的位置本來就是這個畫布的視窗，左上角不動只換大小（不然解鎖的人每次啟動都往旁邊漂）；
        /// Bottom = 改人物大小，底邊中點不動，和以前一樣（螢幕上的底欄高 = 62 × 文字大小，沒變）；
        /// Feet = 改文字大小，底欄在螢幕上變高 / 變矮多少，視窗底邊就往下 / 往上挪多少，人物不動</summary>
        enum Anchor { Corner, Bottom, Feet }

        /// <summary>純計算，物理畫素、y 向下。oldFoot / newFoot：底欄在螢幕上的高</summary>
        static (int, int) PlaceWindow(Native.RECT old, int w, int h, double oldFoot, double newFoot, Anchor anchor)
        {
            if (anchor == Anchor.Corner) return (old.Left, old.Top);
            int x = (old.Left + old.Right) / 2 - w / 2;
            if (anchor == Anchor.Feet) return (x, old.Bottom + (int)Math.Round(newFoot - oldFoot) - h);
            return (x, old.Bottom - h);
        }

        // ---- 網頁大小核對：記記錄檔；系統縮放被算了兩遍時自動修正（見 ZoomCheck.Fix）----
        double shownZoom;   // 視窗現在按的人物大小
        double zoomFix = 1;   // 給網頁的縮放 = 人物大小 × 這個係數；只有 ZoomCheck.Fix 認出「系統縮放算了兩遍」時才不是 1
        int zoomFixes;   // 這次執行修正過幾次：最多 3 次，免得來回改
        DispatcherTimer zoomCheckTimer;
        /// <summary>調完大小 / 換完縮放停 1 秒再量（拖滑塊時每一幀都在變，別每幀都量）</summary>
        void CheckZoomSoon()
        {
            if (zoomCheckTimer == null)
            {
                zoomCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                zoomCheckTimer.Tick += (_, __) => { zoomCheckTimer.Stop(); _ = CheckZoom(); };
            }
            zoomCheckTimer.Stop(); zoomCheckTimer.Start();
        }
        async Task<(double, double)?> PageSize()
        {
            var json = await Eval("JSON.stringify([innerWidth, innerHeight])");
            if (!(Store.Json.DeserializeObject(Store.Json.Deserialize<string>(json)) is object[] a) || a.Length != 2) return null;
            return (Convert.ToDouble(a[0]), Convert.ToDouble(a[1]));
        }
        /// <summary>隔 0.5 秒量兩次網頁實際排出來的大小，兩次一樣又和應有的畫布對不上，記一行記錄檔</summary>
        async Task CheckZoom()
        {
            if (!ready || web?.CoreWebView2 == null || shownZoom <= 0) return;
            try
            {
                var first = await PageSize();
                await Task.Delay(500);
                var second = await PageSize();
                if (first == null || second == null) return;
                var (w1, h1) = first.Value; var (w2, h2) = second.Value;
                if (!ZoomCheck.Off(pageW, pageH, w1, h1, w2, h2)) return;
                var dpi = Host.DpiScale;
                // 以前（WPF 視窗 + WebView2CompositionControl）這裡還要認「換縮放後網頁區域停在舊縮放上」、逼控制元件重算；
                // 換成 DirectHost 後普通 WebView2 子視窗自己跟著顯示器縮放走，那一套刪了（2026-11-22）。剩下的照舊：對不上記記錄檔，
                // 只有「系統縮放算了兩遍」那一種指紋會改縮放；網頁那邊還有 refit 兜底，再怎麼對不上也不會被擠出視窗
                var fix = zoomFixes < 3 ? ZoomCheck.Fix(pageW, pageH, w2, h2, dpi, zoomFix) : null;
                Store.Log($"網頁大小和畫布對不上{(fix == null ? "（只記錄）" : "")}：網頁 {Math.Round(w2)}×{Math.Round(h2)}，應為 {Math.Round(pageW)}×{Math.Round(pageH)}，縮放 {Num(Math.Round(web.ZoomFactor, 3))}，DPI {Math.Round(dpi * 100)}%");
                if (fix == null) return;
                zoomFixes++; zoomFix = fix.Value;
                web.ZoomFactor = shownZoom * zoomFix;
                Store.Log($"系統縮放像是被算了兩遍：網頁縮放自動改成 {Num(Math.Round(web.ZoomFactor, 3))}（人物大小 {Num(shownZoom)} × {Num(Math.Round(zoomFix, 3))}），再量一次");
                CheckZoomSoon();
            }
            catch (Exception e) { Store.Log("檢查網頁大小出錯: " + e.Message); }
        }

        /// <summary>視窗大小（物理畫素）= 畫布 × 人物大小 × 所在螢幕的系統縮放；網頁按人物大小縮放（系統縮放 WebView2 自己乘）</summary>
        void ResizeHost(double scale)
        {
            var dpi = Host.DpiScale;
            Host.Size = new System.Drawing.Size((int)Math.Round(pageW * scale * dpi), (int)Math.Round(pageH * scale * dpi));
            if (web != null) web.ZoomFactor = scale * zoomFix;
        }

        /// <summary>改大小：視窗 = 畫布 × 人物大小，網頁按人物大小縮放；放在哪見 Anchor</summary>
        void ApplyScale(double scale, Anchor anchor = Anchor.Bottom)
        {
            Native.GetWindowRect(hwnd, out var old);
            ResizeHost(scale);
            UpdateHitRects();
            shownZoom = scale;
            CheckZoomSoon();
            Native.GetWindowRect(hwnd, out var now);
            int w = now.Right - now.Left, h = now.Bottom - now.Top;
            double footPx = pageFoot * w / pageW;   // 網頁畫素 → 物理畫素（含系統縮放）
            var (x, y) = PlaceWindow(old, w, h, shownFootPx > 0 ? shownFootPx : footPx, footPx, anchor);
            shownFootPx = footPx;
            Native.MoveTo(hwnd, x, y);
            SavePosition();   // 會把她夾回 Claude 視窗裡，並記下新的相對位置
        }

        /// <summary>人物大小 / 文字大小變了：交給網頁算畫布（規則在 app/web/text-size.js），按回來的尺寸設視窗。
        /// target：人物大小要動畫到哪（底邊不動）；null = 文字變了（Feet）或網頁剛載入完（Corner），按現在的人物大小重設一次</summary>
        int sizeRequest;   // 拖滑塊時好幾次在路上：只按最後一次的結果設視窗（2026-11-27）
        // 被後來的請求作廢時，它要去的人物大小不能跟著丟：「還原」先發大小 100%、緊接著發鎖上文字，
        // 後一條作廢前一條，原來就停在舊大小上（2026-11-27 Codex 複審）。目標留到真正設視窗的那一次
        double? pendingTarget;
        async void ApplySizes(double? target = null, Anchor anchor = Anchor.Feet)
        {
            StopMotion();
            var request = ++sizeRequest;
            if (target != null) pendingTarget = target;
            if (ready && web?.CoreWebView2 != null)   // 網頁還沒載入完：先按舊畫布，載入完（NavigationCompleted）會再調一次
            {
                try
                {
                    var json = await Eval($"setSizes({Num(pendingTarget ?? Scale)}, {Num(TextScale)}, {(TextLinked ? "true" : "false")})");
                    if (request != sizeRequest) return;   // 後面又來了新的，這次的結果作廢
                    if (Store.Json.DeserializeObject(Store.Json.Deserialize<string>(json)) is Dictionary<string, object> o)
                    {
                        double w = Convert.ToDouble(o["w"]), h = Convert.ToDouble(o["h"]), foot = Convert.ToDouble(o["foot"]);
                        pageW = w; pageH = h; pageFoot = foot;
                    }
                }
                catch (Exception e) { Store.Log("文字大小：算畫布失敗 " + e.Message); }
            }
            var goal = pendingTarget; pendingTarget = null;
            if (goal is double t) { AnimateScale(t); return; }
            ApplyScale(shownScale > 0 ? shownScale : Scale, anchor);
        }

        /// <summary>拖滑塊時每次只變一點，直接跟手；一下子變很多（點「還原」）時用 0.2 秒過渡過去</summary>
        DispatcherTimer scaleTimer;
        double shownScale;
        void AnimateScale(double target)
        {
            scaleTimer?.Stop();
            var from = shownScale > 0 ? shownScale : Scale;
            if (Math.Abs(target - from) <= 0.06) { shownScale = target; ApplyScale(target); return; }
            var start = DateTime.Now;
            scaleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            scaleTimer.Tick += (_, __) =>
            {
                var k = Math.Min(1, (DateTime.Now - start).TotalSeconds / 0.2);
                shownScale = from + (target - from) * (1 - Math.Pow(1 - k, 3));
                ApplyScale(shownScale);
                if (k >= 1) scaleTimer.Stop();
            };
            scaleTimer.Start();
        }

        /// <summary>tab：停在哪個標籤頁（null = 上次看的那頁）；視窗已經開著就切過去</summary>
        void OpenSettings(string tab = null)
        {
            if (settings == null) { settings = new SettingsWindow(this, env); settings.Closed += () => settings = null; }
            settings.Show();
            if (tab != null) settings.ShowTab(tab);
        }

        void PushSettings() => settings?.Push();
    }
}
