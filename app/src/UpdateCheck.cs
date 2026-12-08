using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace Claudia
{
    /// <summary>檢查更新（2026-11-28 使用者定：預設開，只提醒、不自動下載）。Linux 版是 linux/claudia/update.py，兩邊規則一樣。
    /// 只向 GitHub 問一句「最新發布的版本號是多少」（releases/latest），不帶任何使用者資訊，不上傳資料。
    /// 由負責人做（一台電腦只問一次）：一天最多一次，當上負責人一分鐘後才第一次問；設定「關於」裡可以「現在檢查」。
    /// 結果記在資料目錄的 update.json：{checkedAt 上次問的時間（秒）, latest 最新版本號, url 下載頁, error 上次沒問成的原因, notified 已經讓她說過的版本}。
    /// 每隻的設定頁都讀這個檔案顯示；有新版本時負責人讓她在氣泡裡說一次（同一個版本只說一次）</summary>
    static class UpdateCheck
    {
        /// <summary>總開關。這個 repo 是 claudia-pet 的 zh-TW fork，自己沒有發布 release；Api 指的還是上游，
        /// 上游一發新版就會叫使用者去下載上游（簡體）版本，所以先關掉：不問 GitHub、不說話、設定頁不顯示檢查更新。
        /// 以後這個 fork 自己發 release 時，把 Api / ReleasesPage 改成這個 repo 再打開</summary>
        public static readonly bool Enabled = false;
        public const string Api = "https://api.github.com/repos/kirito1207/claudia-pet/releases/latest";
        public const string ReleasesPage = "https://github.com/kirito1207/claudia-pet/releases/latest";
        public const int IntervalS = 24 * 3600, FirstDelayS = 60;
        static string StateFile => Path.Combine(Store.Data, "update.json");

        /// <summary>latest 比 current 新：按「數字.數字.數字」比，前面的 v、後面的 -beta 之類不看；認不出來的不算新</summary>
        public static bool Newer(string latest, string current)
        {
            var a = Parts(latest); var b = Parts(current);
            if (a == null || b == null) return false;
            for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
                if (x != y) return x > y;
            }
            return false;
        }
        static int[] Parts(string v)
        {
            v = (v ?? "").Trim().TrimStart('v', 'V');
            var cut = v.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0) v = v.Substring(0, cut);
            var parts = v.Split('.');
            if (parts.Length == 0 || parts.Length > 4) return null;
            var nums = new int[parts.Length];
            for (var i = 0; i < parts.Length; i++) if (!int.TryParse(parts[i], out nums[i]) || nums[i] < 0) return null;
            return nums;
        }

        /// <summary>從 GitHub 的回答裡取版本號和下載頁；認不出來返回 null</summary>
        public static (string version, string url)? Parse(string json)
        {
            Dictionary<string, object> d;
            try { d = Store.Json.DeserializeObject(json) as Dictionary<string, object>; } catch { return null; }
            if (d == null || !(d.TryGetValue("tag_name", out var t) && t is string tag) || Parts(tag) == null) return null;
            var url = d.TryGetValue("html_url", out var u) && u is string s && s.StartsWith("https://github.com/", StringComparison.Ordinal) ? s : ReleasesPage;
            return (tag.Trim().TrimStart('v', 'V'), url);
        }

        public static Dictionary<string, object> Load() => Store.ReadJson(StateFile) ?? new Dictionary<string, object>();
        public static void Save(Dictionary<string, object> state) { try { Store.WriteJson(StateFile, state); } catch (Exception e) { Store.Log("記不下檢查更新的結果: " + e.Message); } }
        public static double Num(Dictionary<string, object> d, string key) { try { return d.TryGetValue(key, out var v) && v != null ? Convert.ToDouble(v) : 0; } catch { return 0; } }
        public static string Str(Dictionary<string, object> d, string key) => d.TryGetValue(key, out var v) ? v as string : null;

        /// <summary>背景問一次 GitHub（不在介面執行緒上等）。成功返回 (版本, 下載頁)；沒問成返回 null，error 是原因</summary>
        public static async Task<((string version, string url)? release, string error)> Fetch()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;   // .NET Framework 預設可能還沒開 TLS 1.2，GitHub 只認它
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("claudia-pet");   // GitHub 要求帶 User-Agent；只寫程式名，不帶使用者資訊
                    http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                    using (var r = await http.GetAsync(Api).ConfigureAwait(false))
                    {
                        if (!r.IsSuccessStatusCode) return (null, "GitHub 回了 " + (int)r.StatusCode);
                        var body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var release = Parse(body);
                        if (release == null) return (null, "沒認出最新版本號");
                        return (release, null);
                    }
                }
            }
            catch (Exception e) { return (null, "沒連上 GitHub（" + e.GetBaseException().Message + "）"); }
        }

        /// <summary>給設定頁的一份：開沒開、最新版本、比現在的新不新、下載頁、上次什麼時候問的、上次沒問成的原因、正在問</summary>
        public static Dictionary<string, object> ForPage(bool checking)
        {
            var d = Load();
            var latest = Str(d, "latest");
            return new Dictionary<string, object>
            {
                ["enabled"] = Enabled, ["latest"] = latest, ["newer"] = latest != null && Newer(latest, Store.Version),
                ["url"] = Str(d, "url") ?? ReleasesPage, ["checkedAt"] = Num(d, "checkedAt"),
                ["error"] = Str(d, "error"), ["checking"] = checking,
            };
        }
    }
}
