using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Claudia
{
    /// <summary>
    /// 右鍵「今天的成績」：Claude Code 外掛每個工作階段寫一份 claude-day-&lt;sid&gt;.json（見 plugin/hooks/register.ts 的 Day），
    /// 這裡把日期是今天的幾份加起來，排成她要說的幾句話。改過的檔案各份只有路徑的短雜湊，合起來去重，同一個檔案在兩個工作階段都改過只算一個
    /// </summary>
    static class DayStats
    {
        public static string[] Summary(string stateDir, DateTime now)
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
            return Summary(records, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        public static string[] Summary(IEnumerable<Dictionary<string, object>> records, string today)
        {
            long turns = 0, tools = 0, work = 0, longest = 0, commits = 0, testPass = 0, testFail = 0;
            var files = new HashSet<string>();
            foreach (var r in records)
            {
                if (!(r.TryGetValue("day", out var d) && d as string == today)) continue;
                turns += Num(r, "turns"); tools += Num(r, "tools"); work += Num(r, "work");
                longest = Math.Max(longest, Num(r, "longest"));
                commits += Num(r, "commits"); testPass += Num(r, "testPass"); testFail += Num(r, "testFail");
                if (r.TryGetValue("files", out var f) && f is System.Collections.IEnumerable list && !(f is string))
                    foreach (var h in list) if (h is string s && s != "") files.Add(s);
            }
            if (turns == 0 && tools == 0) return new[] { "今天還沒一起工作過喔" };

            var said = new List<string> { $"今天陪你跑了 {turns} 輪、共 {Duration(work)}，用了 {tools} 次工具" };
            var done = new List<string>();
            if (files.Count > 0) done.Add($"改了 {files.Count} 個檔案");
            if (commits > 0) done.Add($"commit {commits} 次");
            if (done.Count > 0) said.Add(string.Join("，", done));
            var more = new List<string>();
            if (testPass + testFail > 0) more.Add(testFail == 0 ? $"測試跑了 {testPass} 次，全都綠燈" : $"測試綠了 {testPass} 次、紅了 {testFail} 次");
            if (longest >= 60) more.Add($"最長一輪 {Duration(longest)}");
            if (more.Count > 0) said.Add(string.Join("，", more));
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
