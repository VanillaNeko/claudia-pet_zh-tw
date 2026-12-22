using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Claudia
{
    /// <summary>
    /// 右鍵「今天的成績」「最近 7 天的成績」：Claude Code 外掛每個工作階段每天寫一份 claude-day-&lt;日期&gt;-&lt;sid&gt;.json（見 plugin/hooks/register.ts 的 Day；
    /// 2026-12-22 前的檔名沒有日期），這裡按檔案裡的日期挑出要的幾份加起來，排成她要說的幾句話。改過的檔案各份只有路徑的短雜湊，合起來去重，同一個檔案在兩個工作階段都改過只算一個
    /// </summary>
    static class DayStats
    {
        public const int WeekDays = 7;   // 含今天
        public static string[] Summary(string stateDir, DateTime now, bool week)
        {
            var records = new List<Dictionary<string, object>>();
            try
            {
                foreach (var file in new DirectoryInfo(stateDir).EnumerateFiles("claude-day-*.json"))
                {
                    if (file.Length > 1_000_000) continue;
                    var r = Store.ReadJson(file.FullName);
                    if (r != null) records.Add(r);
                }
            }
            catch (Exception e) { Store.Log("讀今天的成績出錯: " + e.Message); }
            return Summary(records, Day(now), week ? Day(now.AddDays(1 - WeekDays)) : null);
        }

        static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>from 是 null：只算 today 那天；否則算 from～today（都是 yyyy-MM-dd，含頭尾），多說一句哪天最忙</summary>
        public static string[] Summary(IEnumerable<Dictionary<string, object>> records, string today, string from = null)
        {
            var span = from == null ? "今天" : $"最近 {WeekDays} 天";
            var workOf = new SortedDictionary<string, long>(StringComparer.Ordinal);
            long turns = 0, tools = 0, work = 0, longest = 0, commits = 0, testPass = 0, testFail = 0;
            var files = new HashSet<string>();
            foreach (var r in records)
            {
                if (!(r.TryGetValue("day", out var d) && d is string day)) continue;
                if (string.CompareOrdinal(day, from ?? today) < 0 || string.CompareOrdinal(day, today) > 0) continue;
                workOf[day] = (workOf.TryGetValue(day, out var had) ? had : 0) + Num(r, "work");
                turns += Num(r, "turns"); tools += Num(r, "tools"); work += Num(r, "work");
                longest = Math.Max(longest, Num(r, "longest"));
                commits += Num(r, "commits"); testPass += Num(r, "testPass"); testFail += Num(r, "testFail");
                if (r.TryGetValue("files", out var f) && f is System.Collections.IEnumerable list && !(f is string))
                    foreach (var h in list) if (h is string s && s != "") files.Add(s);
            }
            if (turns == 0 && tools == 0) return new[] { span + "還沒一起工作過喔" };

            var said = new List<string> { $"{span}陪你跑了 {turns} 輪、共 {Duration(work)}，用了 {tools} 次工具" };
            var done = new List<string>();
            if (files.Count > 0) done.Add($"改了 {files.Count} 個檔案");
            if (commits > 0) done.Add($"commit {commits} 次");
            if (done.Count > 0) said.Add(string.Join("，", done));
            var more = new List<string>();
            if (testPass + testFail > 0) more.Add(testFail == 0 ? $"測試跑了 {testPass} 次，全都綠燈" : $"測試綠了 {testPass} 次、紅了 {testFail} 次");
            if (longest >= 60) more.Add($"最長一輪 {Duration(longest)}");
            if (more.Count > 0) said.Add(string.Join("，", more));
            if (workOf.Count > 1)
            {
                var best = "";
                foreach (var kv in workOf) if (best == "" || kv.Value > workOf[best]) best = kv.Key;
                if (DateTime.TryParseExact(best, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var b))
                    said.Add($"有 {workOf.Count} 天一起工作，最忙的是 {b.Month}/{b.Day}（{"日一二三四五六"[(int)b.DayOfWeek]}），共 {Duration(workOf[best])}");
            }
            return said.ToArray();
        }

        /// <summary>「不到 1 分鐘」「12 分鐘」「1 小時 20 分」</summary>
        public static string Duration(long secs)
        {
            if (secs < 60) return "不到 1 分鐘";
            var m = (secs + 30) / 60;
            if (m < 60) return $"{m} 分鐘";
            return m % 60 == 0 ? $"{m / 60} 小時" : $"{m / 60} 小時 {m % 60} 分";
        }

        static long Num(Dictionary<string, object> r, string key)
        {
            if (!r.TryGetValue(key, out var v) || v == null) return 0;
            try { var n = Convert.ToDouble(v, CultureInfo.InvariantCulture); return n > 0 && n < 1e12 ? (long)n : 0; }
            catch { return 0; }
        }
    }
}
