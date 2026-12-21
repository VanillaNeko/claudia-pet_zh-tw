using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Forms = System.Windows.Forms;

namespace Claudia
{
    // 背景的活：系統匣、檢查更新、天氣、掃工作階段、清舊狀態檔案。每 0.3 秒從 Poll 進來（BackgroundTick），不看網頁好沒好
    sealed partial class Pet
    {
        /// <summary>單執行個體鎖（外掛的 --ensure 看它判斷在不在跑）：搶不到 = 已經有一隻在跑，返回 null。程序結束時自然放開</summary>
        public static System.Threading.Mutex TakeInstanceLock()
        {
            var m = new System.Threading.Mutex(true, Ensure.MutexName, out var mine);
            if (mine) return m;
            m.Dispose(); return null;
        }

        /// <summary>系統匣圖示（右鍵是同一份選單，按兩下叫她出來）</summary>
        void SetupTray()
        {
            started = DateTime.UtcNow; updateCheckedAt = UpdateCheck.Num(UpdateCheck.Load(), "checkedAt"); var wx = Weather.Load(); weatherCheckedAt = UpdateCheck.Num(wx, "checkedAt"); weatherFor = UpdateCheck.Str(wx, "for");
            try { Directory.CreateDirectory(Store.State); File.WriteAllText(Path.Combine(Store.State, "pet.pid"), Process.GetCurrentProcess().Id.ToString()); } catch { }
            tray = new Forms.NotifyIcon { Text = Store.AppName, Visible = true };
            try { tray.Icon = new System.Drawing.Icon(Path.Combine(Store.Install, "AppIcon.ico")); } catch { tray.Icon = System.Drawing.SystemIcons.Application; }
            var trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Opening += (_, e) => { FillTrayMenu(trayMenu); e.Cancel = false; };
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += (_, __) => ShowAgain();   // 只叫出來、不挪位置（2026-11-07 使用者定）；要回預設位置用選單
        }

        /// <summary>已經在跑時又按兩下了程式：那一次的程序發這個訊號就走，這邊收到就叫她出來（藏著的話）</summary>
        static string ShowSignalName => Ensure.MutexName + "-show";
        public static void SignalShow()
        {
            try { using (var e = System.Threading.EventWaitHandle.OpenExisting(ShowSignalName)) e.Set(); } catch { }
        }
        void WatchShowSignal()
        {
            var signal = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, ShowSignalName);
            new System.Threading.Thread(() =>
            {
                while (signal.WaitOne()) ui.BeginInvoke(new Action(ShowAgain));
            }) { IsBackground = true, Name = "show-signal" }.Start();
        }

        /// <summary>掃工作階段 / 通知檔案用的記號，和網頁那份（stamps）分開：網頁重新載入不用整份重掃</summary>
        readonly Dictionary<string, string> scanStamps = new Dictionary<string, string>();

        void BackgroundTick()
        {
            if (!Paused) ScanSessions();
            PollTaskNotices();
            CleanStaleState();
            UpdateTick();
            WeatherTick();
        }

        // ---- 檢查更新（規則見 UpdateCheck.cs）：一天最多問一次 GitHub，有新版本讓她說一次 ----
        DateTime started;
        double updateCheckedAt;   // 上次問的時間（秒），啟動時從 update.json 讀
        bool updateChecking;
        string updateToSay;       // 有新版本、還沒說：等她露著臉、網頁好了再說
        void UpdateTick()
        {
            if (!UpdateCheck.Enabled) return;   // 總開關（見 UpdateCheck.Enabled）
            if (updateToSay != null && ready && !concealed && !userHidden && !Paused)
            {
                var v = updateToSay; updateToSay = null;
                Js($"say({Q($"有新版本 {v} 啦，去設定「關於」裡看看～")})");
                var d = UpdateCheck.Load(); d["notified"] = v; UpdateCheck.Save(d);   // 同一個版本只說一次
            }
            if (updateChecking || !Store.AppOn("checkUpdates")) return;
            if ((DateTime.UtcNow - started).TotalSeconds < UpdateCheck.FirstDelayS) return;   // 剛啟動先不搶網路
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - updateCheckedAt < UpdateCheck.IntervalS) return;
            CheckUpdateNow();
        }
        /// <summary>現在問一次（到點了、或者設定裡點了「現在檢查」）。問的時候在背景，問完回介面執行緒記下結果</summary>
        void CheckUpdateNow()
        {
            if (updateChecking || !UpdateCheck.Enabled) return;
            updateChecking = true;
            updateCheckedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();   // 沒問成也算問過：一天後再試，不每 0.3 秒重試
            PushSettings();
            UpdateCheck.Fetch().ContinueWith(t => ui.BeginInvoke(new Action(() => UpdateDone(t.Result.release, t.Result.error))));
        }
        void UpdateDone((string version, string url)? release, string error)
        {
            updateChecking = false;
            var d = UpdateCheck.Load();
            d["checkedAt"] = updateCheckedAt;
            if (release.HasValue)
            {
                var v = release.Value.version;
                d["latest"] = v; d["url"] = release.Value.url; d.Remove("error");
                var isNew = UpdateCheck.Newer(v, Store.Version);
                Store.Log(isNew ? $"有新版本 {v}（現在 {Store.Version}）" : $"檢查更新：已是最新（{v}）");
                if (isNew && UpdateCheck.Str(d, "notified") != v) updateToSay = v;
            }
            else { d["error"] = error; Store.Log("檢查更新沒成：" + error); }
            UpdateCheck.Save(d);
            PushSettings();
        }

        // ---- 天氣（規則見 Weather.cs）：跟著天氣或頭上顯示天氣開著時一小時最多問一次 ----
        double weatherCheckedAt;   // 上次問的時間（秒），啟動時從 weather.json 讀
        string weatherFor;         // 上次問的是哪個位置（Weather.PlaceKey）：設定裡換了位置就馬上重問，不等一小時
        bool weatherFetching;
        void WeatherTick()
        {
            if (weatherFetching || !Weather.Wanted || sessionLocked) return;
            if ((DateTime.UtcNow - started).TotalSeconds < Weather.FirstDelayS) return;
            var key = Weather.PlaceKey();
            if (key == weatherFor && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - weatherCheckedAt < Weather.IntervalS) return;
            weatherFetching = true; weatherFor = key;
            weatherCheckedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();   // 沒問成也算問過：一小時後再試
            Weather.Fetch().ContinueWith(t => ui.BeginInvoke(new Action(() => WeatherDone(t.Result.now, t.Result.placeName, t.Result.error, key))));
        }
        void WeatherDone((bool rain, double temp, int code, bool day)? now, string placeName, string error, string key)
        {
            weatherFetching = false;
            var d = Weather.Load();
            // 換了位置卻沒問成：舊位置的天氣不能當成新位置的用，整份清掉
            if (!now.HasValue && UpdateCheck.Str(d, "for") != key) foreach (var k in new[] { "at", "temp", "rain", "code", "day", "place" }) d.Remove(k);
            d["checkedAt"] = weatherCheckedAt; d["for"] = key;
            if (placeName != null) d["place"] = placeName;
            if (now.HasValue)
            {
                d["at"] = weatherCheckedAt; d["rain"] = now.Value.rain; d["temp"] = now.Value.temp; d["code"] = now.Value.code; d["day"] = now.Value.day; d.Remove("error");
                Store.Log($"天氣：{now.Value.temp:0.#}°C、代碼 {now.Value.code}{(now.Value.rain ? "（下雨）" : "")}");
            }
            else { d["error"] = error; Store.Log("天氣沒問成：" + error); }
            Weather.Save(d);
            PushWeather();
        }
        /// <summary>把 weather.json 和兩個開關交給自己的網頁（見 Weather.WebArgs）</summary>
        void PushWeather() { if (ready) Js($"setWeather({Weather.WebArgs()})"); }

        /// <summary>各個 Claude Code 工作階段的狀態：掃目錄，有變化的記進 sessionBook、交給網頁</summary>
        void ScanSessions()
        {
            var cutoff = DateTime.UtcNow.AddSeconds(-SessionBook.KeepS);
            var changed = new List<Dictionary<string, object>>();
            try
            {
                foreach (var file in new DirectoryInfo(Store.State).EnumerateFiles("claude-session-*.json"))
                {
                    var path = file.FullName;
                    if (!file.Exists || file.LastWriteTimeUtc < cutoff || file.Length > 65536)
                    {
                        scanStamps.Remove(path);
                        continue;
                    }
                    var stamp = file.LastWriteTimeUtc.Ticks + ":" + file.Length;
                    if (scanStamps.TryGetValue(path, out var old) && old == stamp) continue;
                    var state = Store.ReadJson(path);
                    if (state == null) continue;
                    scanStamps[path] = stamp;
                    changed.Add(state);
                }
            }
            catch (IOException) { }   // 下次輪詢重試。
            catch (UnauthorizedAccessException) { }
            if (changed.Count > 0) ShowSessions(sessionBook.Merge(changed));   // 壞記錄只跳過那一條
        }

        /// <summary>各個工作階段最近的狀態，網頁重新載入時重放</summary>
        readonly SessionBook sessionBook = new SessionBook();
        /// <summary>按了工作階段小卡片：切到那個工作階段的視窗（外掛記下的 host、hostExe、project，見 SessionWindow）。找不到就說一聲</summary>
        void FocusSession(string sid)
        {
            var st = sessionBook.Values.FirstOrDefault(s => s.TryGetValue("sid", out var v) && v as string == sid);
            string Text(string key) => st != null && st.TryGetValue(key, out var v) ? v as string : null;
            var host = 0;
            try { if (st != null && st.TryGetValue("host", out var h) && h != null) host = Convert.ToInt32(h); } catch { }
            var ok = false;
            var others = sessionBook.Values.Where(s => s != st)
                .Select(s => s.TryGetValue("project", out var v) ? v as string : null).ToList();
            try { ok = SessionWindow.Focus(host, Text("hostExe"), Text("project"), others); }
            catch (Exception e) { Store.Log("切到工作階段視窗出錯: " + e.Message); }
            if (!ok) Js($"say({Q(host > 0 ? "找不到那個視窗了…" : "不知道它開在哪個視窗耶（新開的工作階段才知道）")})");
        }

        void ShowSessions(List<Dictionary<string, object>> good)
        {
            if (good.Count != 0 && ready) Js($"setSessionStates('claude', {Store.Json.Serialize(good)})");
        }

        // 外掛每個工作階段寫一個 claude-session-<sid>.json、一個 claude-notify-<sid>.json，自己從不刪：工作階段多了 state 目錄一直攢小檔案。
        // 這兩種只認最近 10 分鐘 / 2 分鐘的（claude-day-<sid>.json 只認今天的），超過一天的刪掉（啟動時一次、之後每小時一次）
        DateTime stateCleanedAt = DateTime.MinValue;
        void CleanStaleState()
        {
            if ((DateTime.UtcNow - stateCleanedAt).TotalHours < 1) return;
            stateCleanedAt = DateTime.UtcNow;
            int n = 0;
            try
            {
                var cutoff = DateTime.UtcNow.AddDays(-1);
                foreach (var pattern in new[] { "claude-session-*.json", "claude-notify-*.json", "claude-day-*.json" })   // 今天的成績只看今天的，一天前的沒用了
                    foreach (var file in new DirectoryInfo(Store.State).EnumerateFiles(pattern))
                        try { if (file.LastWriteTimeUtc < cutoff) { file.Delete(); n++; } } catch { }
            }
            catch (Exception e) { Store.Log("清理舊工作階段狀態出錯: " + e.Message); }
            if (n > 0) Store.Log($"清掉 {n} 個一天前的工作階段狀態檔案");
        }
    }
}
