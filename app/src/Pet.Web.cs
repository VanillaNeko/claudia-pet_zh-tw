using System;
using System.IO;
using System.Threading.Tasks;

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
