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
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Claudia
{
    /// <summary>
    /// 桌寵本體：透明、不搶焦點的視窗承載 web/index.html，跟隨 Claude 主視窗。
    /// 讀取 Claude 外掛的狀態與額度，管理互動、系統匣、通知及設定。
    /// 視窗是 DirectHost（2026-11-22 照 CrossPet 換的）：網頁由系統直接合成，逐畫素半透明（柔和邊緣、光暈），
    /// 換屏換縮放跟著走，畫面也不經介面執行緒。以前的 WPF 透明視窗 + WebView2CompositionControl 為什麼換掉，見 DirectHost.cs
    /// </summary>
    sealed partial class Pet
    {
        CoreWebView2Environment env;   // 瀏覽器程序崩潰後要換一個新的（見 RecoverWeb）
        public DirectHost Host { get; private set; }
        WebView2 web;
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        IntPtr hwnd;
        bool ready;
        string current;
        bool paused;
        public bool Paused                     // 開發者控制台測試時，先不把真實 AI 的狀態交給桌寵
        {
            get => paused;
            set => paused = value;
        }
        public string ManifestJson { get; private set; } = "{}";
        readonly Dictionary<string, string> stamps = new Dictionary<string, string>();
        Forms.NotifyIcon tray;
        SettingsWindow settings;
        const double BaseWidth = 380, BaseHeight = 362;   // 380：派任務裡左邊的小人跑到最遠時 330 還會被切掉（2026-11-26）；之前 260 → 330 是為了派任務的小布偶（2026-11-24）
        // 文字大小：網頁按「人物大小、文字大小」算出的畫布（網頁 CSS 尺寸），視窗 = 畫布 × 人物大小（app/web/text-size.js）
        double pageW = BaseWidth, pageH = BaseHeight;
        double pageFoot = 62;      // 畫布底欄高（網頁畫素）
        double shownFootPx;        // 視窗現在的底欄在螢幕上多高（物理畫素）；0 = 還沒按畫布設過

        public Pet(CoreWebView2Environment env) { this.env = env; }

        // ---------------- 啟動 ----------------
        public void Start()
        {
            if (LeaderLock != null) Store.SyncResources();   // 啟動時就是負責人：素材由它同步
            // 先看一眼 Claude 在不在：獨立執行時 Claude 沒開就從桌面上開始，開著就直接進視窗，不先在桌面上閃一下
            claudePids = FollowNative.ClaudeAppPids();
            claudeHwnd = claudePids.Count > 0 ? FollowNative.FindClaudeMain(claudePids) : IntPtr.Zero;
            wasStandalone = Store.Standalone;
            desktopMode = WantDesktop();
            Store.Log($"執行方式：{(wasStandalone ? "獨立執行" : "跟著 Claude")}，{(desktopMode ? "待在桌面上" : "待在 Claude 視窗裡")}");
            current = Store.Settings.TryGetValue("character", out var c) && c is string s ? s : "claude";

            // 先放螢幕外，拿到視窗控制代碼後按畫素擺到儲存的位置（大小在 HandleCreated 裡按當時所在螢幕的縮放重設）
            Host = new DirectHost(Store.AppName, (int)Math.Round(BaseWidth * Scale), (int)Math.Round(BaseHeight * Scale));
            web = Host.Web;
            Host.MessageHook = HotKeyHook;   // 快速鍵只有負責人註冊（RegisterHideHotKey），別的幾隻收不到 WM_HOTKEY
            Host.RawMessage += AppBarMessage;   // 全螢幕開啟 / 關閉的通知（Pet.Fullscreen）
            Host.HandleCreated += (_, __) =>
            {
                hwnd = Host.Handle;
                ResizeHost(Scale);
                RestorePosition();
                RegisterHideHotKey();
                RegisterAppBar();   // 全螢幕開啟 / 關閉時系統來通知（Pet.Fullscreen）
                Host.ForcePassThrough = ClickThrough;
            };
            // 拖曳 / 按一下 / 右鍵：網頁收到滑鼠後交給外殼（pointer 訊息，見 Pet.Mouse.cs 的 HandlePointer）；
            // 滑鼠只在桌寵本體、氣泡、名牌、額度上才接（hitRects，見 UpdateHitRects），視窗其餘地方穿過去，點選直接落到後面的視窗
            // 換了系統縮放（改了縮放、拖到縮放不同的另一塊螢幕）：視窗按新縮放重設物理畫素大小，腳底不動。網頁控制元件自己跟著縮放走，不用再逼它對齊
            Host.DpiScaleChanged += (_, __) => ui.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                Store.Log($"系統縮放變了：現在 {Math.Round(Host.DpiScale * 100)}%");
                var scale = shownScale > 0 ? shownScale : Scale;
                if (dragging || flying) { RescaleInMotion(scale); return; }   // 拖著、飛著：中心不動，網頁接著算（見 RescaleInMotion）
                lastMotionPosition = null;   // 換屏時系統可能已重新擺放視窗
                ApplyScale(scale, Anchor.Feet);
            }));
            Host.Load += async (_, __) => await InitWeb();
            Host.Show();

            // 負責人（系統匣、快速鍵、通知、多開名單都歸它，見 PetHub.cs）：啟動時搶到了鎖就當，不然連上它
            if (LeaderLock != null) BecomeLeader();
            else { hub = new PetHubClient(this); hub.Start(); }

            Every(TimeSpan.FromMilliseconds(300), Poll);
            StartSysLoad();
            StartFollow();
            StartBackWatch();
            // 鎖定螢幕時動畫全停（看不見還在畫，白白耗電）
            SystemEvents.SessionSwitch += (_, e) =>
            {
                if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.SessionUnlock)
                    ui.BeginInvoke(new Action(() =>
                    {
                        var locked = e.Reason == SessionSwitchReason.SessionLock;
                        sessionLocked = locked;
                        UpdatePageHidden();
                    }));
            };
        }

        static void Every(TimeSpan t, Action a)
        {
            var timer = new DispatcherTimer { Interval = t };
            timer.Tick += (_, __) => { try { a(); } catch (Exception e) { Store.Log("定時任務出錯: " + e); } };
            timer.Start();
        }

        int imageErrors, jsErrors, videoErrors;
        async Task InitWeb()
        {
            try
            {
                await web.EnsureCoreWebView2Async(env);
                var core = web.CoreWebView2;
                Map(core);
                core.NavigationStarting += (_, a) => { if (!a.Cancel) { StopMotion(); ready = false; hitRects = null; watchFront = false; } };   // 網頁重來：留著的「完成」也沒了
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                web.ZoomFactor = Scale * zoomFix;
                // 網頁程序 / 瀏覽器程序崩潰（顯示卡驅動、系統睡眠醒來、記憶體不夠時偶爾會）：不處理的話她就一直停住，
                // 之後每次調網頁都報「控制元件已失效」
                core.ProcessFailed += (_, a) => ui.BeginInvoke(new Action(() => _ = RecoverWeb(a.ProcessFailedKind)));
                core.NavigationCompleted += async (_, a) =>
                {
                    ready = false;
                    if (!a.IsSuccess) { Store.Log("桌寵頁面載入失敗: " + a.WebErrorStatus); return; }
                    LoadCharacters();
                    await core.ExecuteScriptAsync($"init({ManifestJson}); setCharacter({Q(current)}, true); setAuraMode({Q(AuraMode)}); setShowName({(ShowName ? "true" : "false")}); setFootPanel({(FootPanel ? "true" : "false")}); setQuotaStyle({Q(QuotaStyle)}); {SysLoadModeJs}; setBehavior({Store.Json.Serialize(BehaviorState())}); setWeather({Weather.WebArgs()}); setPointerBridge(true)");   // 滑鼠由網頁交給外殼（見 HandlePointer）
                    // 剛更新完（上次開啟的是別的版本）：讓她說一聲
                    var last = Store.Settings.TryGetValue("lastVersion", out var lv) ? lv as string : null;
                    // 「新功能」頁看到哪一版了（設定裡的小紅點用）：沒記過時，老使用者按上次的版本算（有沒看過的就亮），新安裝按當前版本（不亮）。要在下面改掉 lastVersion 之前記
                    if (!(Store.Settings.TryGetValue("whatsNewSeen", out var wn) && wn is string)) { Store.Settings["whatsNewSeen"] = last ?? Store.Version; Store.SaveSettings(); }
                    if (last != Store.Version) { Store.Settings["lastVersion"] = Store.Version; Store.SaveSettings(); }
                    sentCpu = sentMem = -2;   // 新頁面還沒有電腦負載數字
                    ready = true;
                    UpdateHitRects();
                    UpdatePageHidden();
                    if (RenderRecovery.Ready()) tray?.ShowBalloonTip(6000, Store.AppName, "上次畫面出了問題，現已重新開啟。", Forms.ToolTipIcon.Info);
                    ApplySizes(anchor: Anchor.Corner);   // 解鎖過文字大小的：按畫布重設視窗，左上角不動（鎖著的尺寸不變）
                    stamps.Clear();
                    Poll();
                    // 網頁重新載入了：工作階段狀態重放一遍（負責人自己掃的、別的幾隻收到的都在 sessionBook 裡）
                    if (sessionBook.Count > 0) Js($"setSessionStates('claude', {Store.Json.Serialize(sessionBook.Values)})");
                };
                // 立繪載入失敗時網頁發訊息過來：記進記錄檔（每次啟動最多 5 條），便於定位載入問題
                core.WebMessageReceived += (_, a) =>
                {
                    try
                    {
                        if (!(Store.Json.DeserializeObject(a.WebMessageAsJson) is Dictionary<string, object> m)) return;
                        if (m.TryGetValue("hitRects", out var rects) && rects is object[] regions)
                        {
                            if (core == web?.CoreWebView2) { hitRects = regions; UpdateHitRects(); }
                            return;
                        }
                        if (core == web?.CoreWebView2 && HandlePointer(m)) return;   // 按下 / 拖曳 / 按一下 / 右鍵（見 Pet.Mouse.cs）
                        if (m.TryGetValue("motion", out var mm) && mm is Dictionary<string, object> movement) { AcceptMotion(movement); return; }
                        if (m.ContainsKey("walk")) { HandleWalk(m["walk"] as Dictionary<string, object>); return; }
                        if (m.TryGetValue("focusSession", out var fs) && fs is string sid) { FocusSession(sid); return; }   // 按了工作階段小卡片
                        if (m.TryGetValue("watchFront", out var wf) && wf is bool watch) { SetWatchFront(watch); return; }   // 有「完成 / 出錯」留著等你回來（見 Pet.Back.cs）
                        if (m.ContainsKey("openChat")) { ui.BeginInvoke(new Action(OpenChat)); return; }   // 雙擊了額度那一塊（見 Pet.Chat.cs）
                        // 網頁指令碼出錯：記進記錄檔（每次啟動最多 20 條）
                        if (m.TryGetValue("jsError", out var je)) { if (jsErrors++ < 20) Store.Log("網頁指令碼出錯: " + je); return; }
                        if (m.TryGetValue("videoError", out var ve)) { if (videoErrors++ < 30) Store.Log("影片出錯: " + ve); return; }   // 網頁重讀 / 改播待機，見 sheet-player.js 的 videoTrouble
                        if (imageErrors >= 5 || !m.TryGetValue("imageError", out var src)) return;
                        imageErrors++;
                        Store.Log($"立繪載入失敗: {src}");
                    }
                    catch { }
                };
                core.Navigate(Store.PageUrl("index.html"));
            }
            catch (Exception e)
            {
                Store.Log("WebView2 初始化失敗: " + e);
                MessageBox.Show("桌寵畫面啟動失敗：\n" + e.Message + "\n\n記錄檔：" + Path.Combine(Store.Data, "windows.log"), Store.AppName);
            }
        }

        readonly List<DateTime> crashes = new List<DateTime>();
        /// <summary>WebView2 崩潰後恢復：網頁程序掛了就重新載入；瀏覽器程序掛了控制元件就廢了，換新的環境和控制元件重來。
        /// 顯示卡程序掛了 WebView2 會自己重啟，不用管。10 分鐘內最多恢復 3 次，免得一直崩一直重來</summary>
        async Task RecoverWeb(CoreWebView2ProcessFailedKind kind)
        {
            Store.Log("WebView2 程序崩潰: " + kind);
            if (kind == CoreWebView2ProcessFailedKind.GpuProcessExited) return;
            crashes.RemoveAll(t => (DateTime.UtcNow - t).TotalMinutes > 10);
            if (crashes.Count >= 3) { Store.Log("10 分鐘內崩潰太多次，不再自動恢復"); return; }
            crashes.Add(DateTime.UtcNow);
            ready = false;
            try
            {
                if (kind != CoreWebView2ProcessFailedKind.BrowserProcessExited && web?.CoreWebView2 != null)
                {
                    web.CoreWebView2.Reload();
                    return;
                }
                var old = Host.ReplaceWeb();   // 瀏覽器程序掛了控制元件就廢了：視窗裡換一個新的網頁控制元件
                web = Host.Web;
                try { old.Dispose(); } catch { }
                env = await CoreWebView2Environment.CreateAsync(null, Store.WebViewDir);
                await InitWeb();
                Store.Log("WebView2 已恢復");
            }
            catch (Exception e) { Store.Log("WebView2 恢復失敗: " + e); }
        }

        /// <summary>兩個虛擬域名：程式自帶的網頁（安裝目錄\web，資料夾對映）、角色立繪（資料目錄\characters，程式自己讀檔案，
        /// 不能用資料夾對映，原因見 SpriteResources）。只在網頁的域名裡導航，外部網頁一律不開</summary>
        public static void Map(CoreWebView2 core)
        {
            core.SetVirtualHostNameToFolderMapping(Store.AppHost, Path.Combine(Store.Install, "web"), CoreWebView2HostResourceAccessKind.Allow);
            SpriteResources.Attach(core);
            core.NavigationStarting += (_, a) => { if (!a.Uri.StartsWith($"https://{Store.AppHost}/")) a.Cancel = true; };
            core.NewWindowRequested += (_, a) => a.Handled = true;
        }

        List<(string id, string name)> characters = new List<(string id, string name)>();   // 當前素材清單中的角色
        Dictionary<string, object> manifest;
        /// <summary>掃一遍角色目錄（素材、character.json），整份交給網頁的清單也跟著換</summary>
        public void LoadCharacters()
        {
            manifest = Store.Manifest();
            ApplyManifest();
        }
        void ApplyManifest()
        {
            ManifestJson = Store.Json.Serialize(manifest);
            var chars = (Dictionary<string, object>)manifest["characters"];
            characters = chars
                              .Select(kv => (kv.Key, (kv.Value as Dictionary<string, object>)?["name"] as string ?? kv.Key)).ToList();
            if (!characters.Any(c => c.id == current)) current = characters.FirstOrDefault().id ?? "claude";
        }
        /// <summary>改了名字：只換清單裡這一個名字，不重掃素材（2026-11-27）</summary>
        void RefreshCharacterName(string cid)
        {
            if (!(manifest?["characters"] is Dictionary<string, object> chars) || !chars.TryGetValue(cid, out var v) || !(v is Dictionary<string, object> info))
            { LoadCharacters(); return; }
            info["name"] = Store.Names.TryGetValue(cid, out var n) && n is string s && s.Trim() != "" ? s.Trim()
                : info.TryGetValue("defaultName", out var d) && d is string ds ? ds : cid;
            ApplyManifest();
        }
        List<(string id, string name)> Characters() => characters;

    }
}
