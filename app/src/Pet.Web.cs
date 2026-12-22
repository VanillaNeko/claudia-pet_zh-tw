using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 和網頁打交道 ----------------
        public void Js(string code)
        {
            try { web?.CoreWebView2?.ExecuteScriptAsync(code); } catch (Exception e) { Store.Log("JS 出錯: " + e.Message); }
        }
        public async Task<string> Eval(string code)
        {
            try { return web?.CoreWebView2 == null ? "null" : await web.CoreWebView2.ExecuteScriptAsync(code); }
            catch { return "null"; }
        }
        public static string Q(string s) => Store.Json.Serialize(s);

        // ---- 什麼時候掃 state 目錄 ----
        // 外掛寫檔時 StateWatch 通知，0.05 秒後掃（同一批寫入併成一次），0.3 秒後再補掃一次（剛好讀到寫一半的檔案）；一直在寫時每 0.3 秒一次。
        // 平時每 5 秒兜底掃一次，到點的事（檢查更新、天氣、清舊檔）也靠它。監看不了時退回每 0.3 秒
        static readonly TimeSpan PollFast = TimeSpan.FromMilliseconds(300), PollIdle = TimeSpan.FromSeconds(5);
        StateWatch stateWatch;
        DispatcherTimer pollTimer;
        bool pollAgain;
        int pollQueued;   // 已經請介面執行緒安排、還沒輪到：同一批檔案變動不重複請
        void StartPolling()
        {
            pollTimer = Every(PollFast, PollTick);
            stateWatch = new StateWatch(Store.State, () =>
            {
                if (Interlocked.Exchange(ref pollQueued, 1) == 0)
                    ui.BeginInvoke(new Action(() => { Volatile.Write(ref pollQueued, 0); PollSoon(); }));
            });
        }
        /// <summary>有東西變了：馬上掃一次，之後再補掃一次</summary>
        void PollSoon()
        {
            pollAgain = true;
            if (pollTimer != null && pollTimer.Interval > PollFast) pollTimer.Interval = TimeSpan.FromMilliseconds(50);
        }
        void PollTick()
        {
            stateWatch?.Ensure();
            var next = pollAgain || stateWatch?.Ok != true ? PollFast : PollIdle;
            pollAgain = false;
            if (pollTimer.Interval != next) pollTimer.Interval = next;
            Poll();
        }

        /// <summary>讀取 Claude 外掛寫入 state 目錄的狀態和額度，有變化就交給網頁</summary>
        void Poll()
        {
            BackgroundTick();   // 系統匣通知、工作階段、天氣這些不看網頁好沒好
            if (!ready) return;
            // Claudia 只有 Claude 一個角色：外掛寫 claude-state.json（當前動作）、claude-quota.json（額度）。
            // 各工作階段的 claude-session-*.json 由 ScanSessions 掃（Pet.Background.cs）
            const string id = "claude";
            foreach (var kind in new[] { "state", "quota" })
            {
                var file = Path.Combine(Store.State, $"{id}-{kind}.json");
                FileInfo fi;
                try { fi = new FileInfo(file); if (!fi.Exists || fi.Length > 1_000_000) continue; } catch { continue; }
                var stamp = fi.LastWriteTimeUtc.Ticks + ":" + fi.Length;
                var key = id + "-" + kind;
                if (stamps.TryGetValue(key, out var old) && old == stamp) continue;
                if (kind == "state" && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalMinutes > 10) { stamps[key] = stamp; continue; }  // 只認 10 分鐘內的
                var value = Store.ReadJson(file);
                if (value == null) continue;   // 可能正被另一邊寫一半，下次再讀
                stamps[key] = stamp;
                var json = Store.Json.Serialize(value);
                if (kind == "state")
                {
                    Js($"applyCharState({Q(id)}, {json})");
                }
                else Js($"setQuota({Q(id)}, {json}, {new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds()})");   // 帶上修改時間：網頁據此標「多久前的資料」
            }
        }
    }
}
