using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Claudia
{
    /// <summary>
    /// 把視窗放在開啟時滑鼠所在的顯示器上：寬高按那台顯示器的縮放換算，超出工作區就縮到裝得下，再置中。
    /// 不用 SystemParameters.WorkArea + CenterScreen：前者永遠是主顯示器的工作區，後者卻置中在滑鼠所在的顯示器，
    /// 桌寵在較矮或縮放較大的副螢幕上時，視窗會超出螢幕
    /// </summary>
    static class WindowPlacement
    {
        const int Margin = 20;   // 和工作區邊緣至少留的距離（DIP）

        /// <summary>按物理畫素放好視窗；width / height 是想要的大小（DIP）。成功傳回 true</summary>
        public static bool FitOnCursorMonitor(IntPtr hwnd, double width, double height)
        {
            if (hwnd == IntPtr.Zero || !GetCursorPos(out var p)) return false;
            var monitor = MonitorFromPoint(p, 2);   // MONITOR_DEFAULTTONEAREST
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref mi)) return false;
            var work = mi.rcWork;
            int workW = work.Right - work.Left, workH = work.Bottom - work.Top;
            if (workW <= 0 || workH <= 0) return false;
            double scale = 1;
            try { if (GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dpi, out _) == 0 && dpi > 0) scale = dpi / 96.0; } catch { }
            int margin = (int)Math.Round(Margin * scale);
            int w = Math.Max(1, Math.Min((int)Math.Round(width * scale), workW - 2 * margin));
            int h = Math.Max(1, Math.Min((int)Math.Round(height * scale), workH - 2 * margin));
            int x = work.Left + (workW - w) / 2, y = work.Top + (workH - h) / 2;
            // 先只移過去：跨到縮放不同的顯示器時 WPF 會依 WM_DPICHANGED 自己縮放一次，再用第二步把大小定下來
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            return true;
        }

        [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public Native.RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    }

    /// <summary>
    /// 設定視窗（右鍵「設定…」）：載入 web/settings.html，
    /// 頁面通過 chrome.webview.postMessage 發 {cmd, ...}，Pet.HandleSettings 改完設定後用 Push 把最新狀態推回頁面
    /// </summary>
    sealed class SettingsWindow
    {
        readonly Pet pet;
        readonly Window window;
        readonly WebView2 web;
        public event Action Closed;

        /// <summary>page：設定頁 settings.html</summary>
        public SettingsWindow(Pet pet, CoreWebView2Environment env, string page = "settings.html", string title = Store.AppName + " 設定", double width = 560, double height = 780)
        {
            this.pet = pet;
            web = new WebView2();
            window = new Window { Title = title, Width = width, Height = height, MinWidth = 420, Content = web, WindowStartupLocation = WindowStartupLocation.Manual };
            // 視窗代碼有了、還沒顯示時，按滑鼠所在的顯示器放好（右鍵開設定時滑鼠就在桌寵身上）
            window.SourceInitialized += (_, __) => WindowPlacement.FitOnCursorMonitor(new WindowInteropHelper(window).Handle, width, height);
            window.Closed += (_, __) => Closed?.Invoke();
            window.Loaded += async (_, __) =>
            {
                await web.EnsureCoreWebView2Async(env);
                Pet.Map(web.CoreWebView2);
                web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                web.CoreWebView2.WebMessageReceived += (_, e) =>
                {
                    if (Store.Json.DeserializeObject(e.WebMessageAsJson) is Dictionary<string, object> msg)
                        try { pet.HandleSettings(msg); } catch (Exception ex) { Store.Log("設定出錯: " + ex); }
                };
                web.CoreWebView2.NavigationCompleted += (_, __) =>
                {
                    loaded = true;
                    if (pendingTab != null) { var t = pendingTab; pendingTab = null; ShowTab(t); }
                };
                web.CoreWebView2.Navigate(Store.PageUrl(page));
            };
        }

        bool loaded; string pendingTab;
        /// <summary>切到某個標籤頁（「新功能」卡片的「去看看」）；頁面還沒載入完就等載入完再切</summary>
        public void ShowTab(string tab)
        {
            if (!loaded || web.CoreWebView2 == null) { pendingTab = tab; return; }
            try { web.CoreWebView2.ExecuteScriptAsync($"showTab({Store.Json.Serialize(tab)})"); } catch { }
        }

        public void Show() { window.Show(); window.Activate(); }
        public Size Size => new Size(window.ActualWidth, window.ActualHeight);
        /// <summary>頁面底部的提示條（多開請求沒成功時說原因）</summary>
        public void Notice(string text)
        {
            try { web.CoreWebView2?.ExecuteScriptAsync($"notice({Store.Json.Serialize(text)})"); } catch { }
        }
        public void Push()
        {
            try { web.CoreWebView2?.ExecuteScriptAsync($"setState({Store.Json.Serialize(pet.SettingsState())})"); } catch { }
        }
    }

}
