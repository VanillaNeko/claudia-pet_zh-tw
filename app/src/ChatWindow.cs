using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Claudia
{
    /// <summary>
    /// 聊天視窗：載入 web/chat.html，對話本身在 ClaudeChat。頁面用 chrome.webview.postMessage 發 {type, ...}，
    /// 這裡轉成事件；要顯示的東西用 PostWebMessageAsJson 推過去（Markdown 在頁面裡轉成 HTML）。
    /// 開的時候才建、關掉就釋放網頁控制元件（和設定視窗一樣，不然網頁程序一直留著）。
    /// 改寫自 DeskShardling 的 ChatWindow.cs（那邊是純 Win32 視窗，這裡換成 WPF Window，和 SettingsWindow 同一套）
    /// </summary>
    sealed class ChatWindow
    {
        const double WidthDip = 480, HeightDip = 640;
        readonly Window window;
        readonly WebView2 web;
        bool closed, pageLoaded;

        public event Action<string> SendRequested, OpenRequested, DeleteRequested;
        public event Action StopRequested, NewChatRequested, HistoryRequested, Ready, Closed;
        public event Action<int, bool> PermissionAnswered;

        public bool IsReady { get; private set; }
        public bool IsOpen => !closed;

        public ChatWindow(CoreWebView2Environment env)
        {
            web = new WebView2();
            window = new Window { Title = "跟 Claude 聊天", Width = WidthDip, Height = HeightDip, MinWidth = 320, MinHeight = 300, Content = web, WindowStartupLocation = WindowStartupLocation.Manual };
            try { window.Icon = BitmapFrame.Create(new Uri(Path.Combine(Store.Install, "AppIcon.ico"))); } catch { }
            window.SourceInitialized += (_, __) =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                ApplyTheme(hwnd);
                WindowPlacement.FitOnCursorMonitor(hwnd, WidthDip, HeightDip);
            };
            window.Closed += (_, __) =>
            {
                closed = true; IsReady = false;
                try { web.Dispose(); } catch (Exception e) { Store.Log("釋放聊天視窗網頁控制元件出錯: " + e.Message); }
                Closed?.Invoke();
            };
            window.Activated += (_, __) => Post(new Dictionary<string, object> { ["type"] = "focus" });
            window.Loaded += async (_, __) =>
            {
                try { await web.EnsureCoreWebView2Async(env); }
                catch (Exception e) { if (!closed) Store.Log("聊天視窗網頁控制元件初始化失敗: " + e.Message); return; }
                if (closed || web.CoreWebView2 == null) return;
                var core = web.CoreWebView2;
                core.SetVirtualHostNameToFolderMapping(Store.AppHost, Path.Combine(Store.Install, "web"), CoreWebView2HostResourceAccessKind.Allow);
                core.Settings.AreDefaultContextMenusEnabled = true;   // 文字要能複製
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;   // 不讓 F5 / Ctrl+R 把對話洗掉
                // 頁面自己不換頁：連結交給預設瀏覽器
                core.NavigationStarting += (_, a) =>
                {
                    if (!pageLoaded && a.Uri.StartsWith($"https://{Store.AppHost}/")) return;
                    a.Cancel = true;
                    OpenExternal(a.Uri);
                };
                core.NavigationCompleted += (_, __) => pageLoaded = true;
                core.NewWindowRequested += (_, a) => { a.Handled = true; OpenExternal(a.Uri); };
                core.WebMessageReceived += OnWebMessage;
                core.Navigate(Store.PageUrl("chat.html"));
            };
        }

        public void Show() { window.Show(); Activate(); }
        public void Activate()
        {
            if (closed) return;
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            Post(new Dictionary<string, object> { ["type"] = "focus" });
        }
        public void Close() { if (!closed) window.Close(); }

        public void Clear() => Post(new Dictionary<string, object> { ["type"] = "clear" });

        public void SetCommands(IEnumerable<(string name, string description, string hint)> commands) =>
            Post(new Dictionary<string, object>
            {
                ["type"] = "commands",
                ["items"] = commands.Select(c => new Dictionary<string, object> { ["name"] = c.name, ["description"] = c.description, ["hint"] = c.hint }).ToArray(),
            });

        public void ShowHistory(IEnumerable<(string id, string title, DateTime when)> items, string current) =>
            Post(new Dictionary<string, object>
            {
                ["type"] = "history",
                ["items"] = items.Select(i => new Dictionary<string, object> { ["id"] = i.id, ["title"] = i.title, ["when"] = i.when.ToString("yyyy-MM-dd HH:mm") }).ToArray(),
                ["current"] = current,
            });

        public void SetBusy(bool busy, string status) =>
            Post(new Dictionary<string, object> { ["type"] = "busy", ["on"] = busy, ["text"] = status });

        /// <summary>一條對話：原文交給頁面，回覆的 Markdown 由頁面轉（關掉原始 HTML、連結只留 http(s)）</summary>
        public void Show(ChatEntry e) =>
            Post(new Dictionary<string, object> { ["type"] = "entry", ["id"] = e.Id, ["kind"] = e.Kind.ToString(), ["text"] = e.Text, ["answer"] = e.Answer });

        void Post(Dictionary<string, object> message)
        {
            if (!IsReady || closed || web.CoreWebView2 == null) return;
            try { web.CoreWebView2.PostWebMessageAsJson(Store.Json.Serialize(message)); } catch { }
        }

        /// <summary>只開 http(s) 網址，其餘不理</summary>
        internal static void OpenExternal(string uri)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return;
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
        }

        void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            try
            {
                if (!(Store.Json.DeserializeObject(args.WebMessageAsJson) is Dictionary<string, object> m)) return;
                switch (J.Str(m, "type"))
                {
                    case "ready":
                        IsReady = true;
                        Ready?.Invoke();
                        Post(new Dictionary<string, object> { ["type"] = "focus" });
                        break;
                    case "send": SendRequested?.Invoke(J.Str(m, "text") ?? ""); break;
                    case "stop": StopRequested?.Invoke(); break;
                    case "new": NewChatRequested?.Invoke(); break;
                    case "perm": PermissionAnswered?.Invoke(Convert.ToInt32(m["id"]), m.TryGetValue("allow", out var a) && a is bool b && b); break;
                    case "history": HistoryRequested?.Invoke(); break;
                    case "link": OpenExternal(J.Str(m, "href") ?? ""); break;
                    case "open": OpenRequested?.Invoke(J.Str(m, "id") ?? ""); break;
                    case "delete": DeleteRequested?.Invoke(J.Str(m, "id") ?? ""); break;
                    case "drop":
                        var paths = new List<string>();
                        if (args.AdditionalObjects != null)
                            foreach (var o in args.AdditionalObjects)
                                if (o is CoreWebView2File f) paths.Add(f.Path.IndexOf(' ') >= 0 ? $"\"{f.Path}\"" : f.Path);
                        if (paths.Count > 0) Post(new Dictionary<string, object> { ["type"] = "insert", ["text"] = string.Join(" ", paths) });
                        break;
                }
            }
            catch (Exception e) { Store.Log("聊天視窗訊息出錯: " + e.Message); }
        }

        /// <summary>標題列跟著 Windows 的應用程式深淺色</summary>
        static void ApplyTheme(IntPtr hwnd)
        {
            bool dark = true;
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    dark = !(key?.GetValue("AppsUseLightTheme") is int light) || light == 0;
            }
            catch { }
            int on = dark ? 1 : 0;
            try { DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); } catch { }   // DWMWA_USE_IMMERSIVE_DARK_MODE
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    }
}
