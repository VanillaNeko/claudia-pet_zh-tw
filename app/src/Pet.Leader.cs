using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Forms = System.Windows.Forms;

namespace Claudia
{
    // 負責人的活（2026-11-27 收攏：原來散在 Pet.Pets.cs、Poll 和好幾個函式裡各自判斷 isLeader）。
    // 系統裡只能有一份的事都在這裡：BecomeLeader 一次開齊（協調中心、系統匣、快速鍵），GiveUpLeading 一次關掉；
    // 每 0.3 秒的活都從 LeaderTick 進（掃工作階段發給大家、彈任務通知、每小時清舊狀態檔案），不看自己的網頁好沒好。
    // 別的地方只剩幾處看 isLeader：快速鍵註冊、通知（系統匣在負責人這兒）、設定頁顯示快速鍵佔用。誰當負責人、怎麼交接見 PetHub.cs 開頭
    sealed partial class Pet
    {
        /// <summary>搶負責人鎖（就是原來的單執行個體互斥量，外掛 / MCP 看它判斷在不在跑）；搶不到返回 null</summary>
        public static Mutex TakeLeaderLock()
        {
            var m = new Mutex(false, Ensure.MutexName);
            try { if (m.WaitOne(0)) return m; }
            catch (AbandonedMutexException) { return m; }   // 上一任崩潰沒放：等於放了
            m.Dispose(); return null;
        }

        /// <summary>當負責人：開協調中心、系統匣、隱藏快速鍵（每 0.3 秒的活見 LeaderTick）</summary>
        void BecomeLeader()
        {
            isLeader = true;
            Store.Log("當負責人");
            leaderSince = DateTime.UtcNow; updateCheckedAt = UpdateCheck.Num(UpdateCheck.Load(), "checkedAt"); var wx = Weather.Load(); weatherCheckedAt = UpdateCheck.Num(wx, "checkedAt"); weatherFor = UpdateCheck.Str(wx, "for");
            try { Directory.CreateDirectory(Store.State); File.WriteAllText(Path.Combine(Store.State, "pet.pid"), Process.GetCurrentProcess().Id.ToString()); } catch { }
            hub?.Close();
            hub = new PetHubServer(this, sessions: sessionBook);
            hub.Start();
            tray = new Forms.NotifyIcon { Text = Store.AppName, Visible = true };
            try { tray.Icon = new System.Drawing.Icon(Path.Combine(Store.Install, "AppIcon.ico")); } catch { tray.Icon = System.Drawing.SystemIcons.Application; }
            var trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Opening += (_, e) => { FillTrayMenu(trayMenu); e.Cancel = false; };
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += (_, __) => ShowAgain();   // 只叫出來、不挪位置（2026-11-07 使用者定）；要回預設位置用選單
            RegisterHideHotKey();
            PushSettings();
        }

        /// <summary>不當負責人了（要走了）：馬上放開鎖、關掉系統匣和快速鍵，下一任才能立刻接手</summary>
        void GiveUpLeading()
        {
            if (!isLeader) return;
            isLeader = false;
            if (hwnd != IntPtr.Zero) UnregisterHotKey(hwnd, HotKeyId);
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            hub?.Close();
            if (LeaderLock != null) { try { LeaderLock.ReleaseMutex(); } catch { } LeaderLock.Dispose(); LeaderLock = null; }
        }

        public bool HubTryLead()
        {
            var m = TakeLeaderLock();
            if (m == null) return false;
            LeaderLock = m;
            BecomeLeader();
            ((PetHubServer)hub).Adopt();   // 崩潰的上一任、沒在跑的幾隻叫回來
            return true;
        }

        /// <summary>負責人掃工作階段 / 通知檔案用的記號，和網頁那份（stamps）分開：網頁重新載入不用整份重掃、重發給大家</summary>
        readonly Dictionary<string, string> leaderStamps = new Dictionary<string, string>();

        void LeaderTick()
        {
            if (!isLeader) return;
            if (!Paused) ScanSessions();
            PollTaskNotices();
            CleanStaleState();
            UpdateTick();
            WeatherTick();
        }

        // ---- 檢查更新（規則見 UpdateCheck.cs）：負責人一天最多問一次 GitHub，有新版本讓她說一次 ----
        DateTime leaderSince;
        double updateCheckedAt;   // 上次問的時間（秒），當上負責人時從 update.json 讀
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
            if ((DateTime.UtcNow - leaderSince).TotalSeconds < UpdateCheck.FirstDelayS) return;   // 剛啟動先不搶網路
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
            (hub as PetHubServer)?.TellAppChanged();   // 別的幾隻的設定頁也跟著顯示
            PushSettings();
        }
        public void HubCheckUpdate() { if (isLeader) CheckUpdateNow(); }

        // ---- 天氣（規則見 Weather.cs）：跟著天氣或頭上顯示天氣開著時負責人一小時最多問一次，問到了叫大家重讀 weather.json ----
        double weatherCheckedAt;   // 上次問的時間（秒），當上負責人時從 weather.json 讀
        string weatherFor;         // 上次問的是哪個位置（Weather.PlaceKey）：設定裡換了位置就馬上重問，不等一小時
        bool weatherFetching;
        void WeatherTick()
        {
            if (weatherFetching || !Weather.Wanted || sessionLocked) return;
            if ((DateTime.UtcNow - leaderSince).TotalSeconds < Weather.FirstDelayS) return;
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
            (hub as PetHubServer)?.TellAppChanged();   // 別的幾隻重讀
            PushWeather();
        }
        /// <summary>把 weather.json 和兩個開關交給自己的網頁（見 Weather.WebArgs）</summary>
        void PushWeather() { if (ready) Js($"setWeather({Weather.WebArgs()})"); }

        /// <summary>各個 Claude Code 工作階段的狀態：只有負責人掃目錄，掃到的變化自己用、經 PetHub 發給大家</summary>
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
                        leaderStamps.Remove(path);
                        continue;
                    }
                    var stamp = file.LastWriteTimeUtc.Ticks + ":" + file.Length;
                    if (leaderStamps.TryGetValue(path, out var old) && old == stamp) continue;
                    var state = Store.ReadJson(path);
                    if (state == null) continue;
                    leaderStamps[path] = stamp;
                    changed.Add(state);
                }
            }
            catch (IOException) { }   // 下次輪詢重試。
            catch (UnauthorizedAccessException) { }
            // 記進 sessionBook（協調中心拿的是同一份）、發給大家，再交給自己的網頁
            ShowSessions(((PetHubServer)hub).ShareSessions(changed));
        }

        /// <summary>各個工作階段最近的狀態（負責人自己掃的、別的幾隻收到的都記在這），網頁重新載入時重放</summary>
        readonly SessionBook sessionBook = new SessionBook();
        /// <summary>工作階段狀態（負責人自己掃到的，或者負責人發來的）：記下來，網頁好了就交給它。壞記錄只跳過那一條</summary>
        void ReceiveSessions(List<Dictionary<string, object>> states) => ShowSessions(sessionBook.Merge(states));
        /// <summary>按了工作階段小卡片：切到那個工作階段的視窗（外掛記下的 host、hostExe、project，見 SessionWindow）。找不到就說一聲</summary>
        void FocusSession(string sid)
        {
            var st = sessionBook.Values.FirstOrDefault(s => s.TryGetValue("sid", out var v) && v as string == sid);
            string Text(string key) => st != null && st.TryGetValue(key, out var v) ? v as string : null;
            var host = 0;
            try { if (st != null && st.TryGetValue("host", out var h) && h != null) host = Convert.ToInt32(h); } catch { }
            // 宿主是 claudia-pet 自己：是某一隻開的「跟 Claude 聊天」，切到聊天視窗，別切到桌寵視窗（Pet.Chat.cs）
            if (host > 0 && string.Equals(Text("hostExe"), "claudia-pet.exe", StringComparison.OrdinalIgnoreCase)) { FocusChat(host); return; }
            var ok = false;
            var others = sessionBook.Values.Where(s => s != st)
                .Select(s => s.TryGetValue("project", out var v) ? v as string : null).ToList();
            try { ok = SessionWindow.Focus(host, Text("hostExe"), Text("project"), others: others); }
            catch (Exception e) { Store.Log("切到工作階段視窗出錯: " + e.Message); }
            if (!ok) Js($"say({Q(host > 0 ? "找不到那個視窗了…" : "不知道它開在哪個視窗耶（新開的工作階段才知道）")})");
        }

        void ShowSessions(List<Dictionary<string, object>> good)
        {
            if (good.Count != 0 && ready) Js($"setSessionStates('claude', {Store.Json.Serialize(good)})");
        }

        // 外掛每個工作階段寫一個 claude-session-<sid>.json、一個 claude-notify-<sid>.json，自己從不刪：工作階段多了 state 目錄一直攢小檔案。
        // 這兩種只認最近 10 分鐘 / 2 分鐘的（claude-day-<sid>.json 只認今天的），超過一天的由負責人刪掉（當上負責人時一次、之後每小時一次；幾隻一起刪會搶）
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
