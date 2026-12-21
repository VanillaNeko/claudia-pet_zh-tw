using System;
using System.Collections.Generic;
using System.Linq;

namespace Claudia
{
    /// <summary>工作階段編號 → 最近的狀態，只留 10 分鐘內的。網頁重新載入時重放，按工作階段卡片時從這裡找它開在哪個視窗</summary>
    sealed class SessionBook
    {
        public const int KeepS = 600;
        readonly Dictionary<string, Dictionary<string, object>> bySid = new Dictionary<string, Dictionary<string, object>>();
        static double Ts(Dictionary<string, object> s) => Convert.ToDouble(s["ts"]);   // 進來前查過：一定是有限的數字

        /// <summary>有工作階段編號和有限的時間戳才算一筆能用的狀態</summary>
        public static bool Valid(Dictionary<string, object> s) =>
            s != null && s.TryGetValue("sid", out var sid) && sid is string id && id.Length > 0
            && s.TryGetValue("ts", out var ts)
            && (ts is int || ts is long || ts is decimal || (ts is double d && !double.IsNaN(d) && !double.IsInfinity(d)));

        /// <summary>收下一批：壞記錄跳過，同一個工作階段留新的，過期的扔掉。返回收下的（原樣順序）</summary>
        public List<Dictionary<string, object>> Merge(IEnumerable<Dictionary<string, object>> states)
        {
            var good = states.Where(Valid).ToList();
            foreach (var st in good)
            {
                var sid = (string)st["sid"];
                if (!bySid.TryGetValue(sid, out var old) || Ts(old) <= Ts(st)) bySid[sid] = st;
            }
            var cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - KeepS;
            foreach (var sid in bySid.Where(kv => Ts(kv.Value) < cutoff).Select(kv => kv.Key).ToList()) bySid.Remove(sid);
            return good;
        }
        public List<Dictionary<string, object>> Values => bySid.Values.ToList();
        public IEnumerable<string> Ids => bySid.Keys;
        public int Count => bySid.Count;
    }
}
