using System;
using System.Collections.Generic;
using System.Globalization;

namespace Claudia
{
    /// <summary>方案的一個額度窗口：用掉的比例（0–1）和什麼時候重置</summary>
    sealed class ChatWindowUse
    {
        public readonly double Used;
        public readonly DateTimeOffset? Resets;
        public ChatWindowUse(double used, DateTimeOffset? resets) { Used = used; Resets = resets; }
    }

    /// <summary>
    /// 指令列報的方案額度：5 小時和 7 天兩個窗口。移植自 DeskShardling 的 ChatLimits.cs
    /// （那邊是 record，.NET Framework 沒有 IsExternalInit，這裡改成普通類別）
    /// </summary>
    sealed class ChatLimits
    {
        public readonly ChatWindowUse FiveHour, SevenDay;
        public readonly bool Rejected;
        public ChatLimits(ChatWindowUse fiveHour, ChatWindowUse sevenDay, bool rejected) { FiveHour = fiveHour; SevenDay = sevenDay; Rejected = rejected; }

        /// <summary>比較接近上限的那個窗口：會先擋住聊天的那個</summary>
        public ChatWindowUse Tighter =>
            FiveHour != null && SevenDay != null ? (FiveHour.Used >= SevenDay.Used ? FiveHour : SevenDay) : FiveHour ?? SevenDay;

        /// <summary>讀 rate_limit_event 的 rate_limit_info；沒提到的窗口沿用上次的值</summary>
        public static ChatLimits From(Dictionary<string, object> info, ChatLimits previous)
        {
            ChatWindowUse five = previous?.FiveHour, seven = previous?.SevenDay;
            var windows = J.Obj(info, "unifiedWindows");
            if (windows != null)
            {
                five = Use(J.Obj(windows, "five_hour")) ?? five;
                seven = Use(J.Obj(windows, "seven_day")) ?? seven;
            }
            else if (Use(info) is ChatWindowUse use)   // 只有這次狀態講的那個窗口
            {
                var type = J.Str(info, "rateLimitType");
                if (type == "five_hour") five = use;
                else if (type == "seven_day") seven = use;
            }
            return new ChatLimits(five, seven, J.Str(info, "status") == "rejected");
        }

        /// <summary>
        /// 讀 get_usage 的 rate_limits：每個窗口一個百分比（有 utilization_precise 用它）和 ISO 時間的重置時刻。
        /// 窗口是 null（方案沒有這個窗口）時沿用上次的值
        /// </summary>
        public static ChatLimits FromUsage(Dictionary<string, object> limits, ChatLimits previous)
        {
            bool locked = false;
            ChatWindowUse Read(string name, ChatWindowUse last)
            {
                var w = J.Obj(limits, name);
                if (w == null) return last;
                var u = J.Num(w, "utilization_precise") ?? J.Num(w, "utilization");
                if (u == null) return last;
                if (J.Str(w, "locked_reason") != null) locked = true;
                DateTimeOffset? resets = DateTimeOffset.TryParse(J.Str(w, "resets_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : (DateTimeOffset?)null;
                return new ChatWindowUse(Math.Max(0, Math.Min(1, u.Value / 100)), resets);
            }
            var five = Read("five_hour", previous?.FiveHour);
            var seven = Read("seven_day", previous?.SevenDay);
            return new ChatLimits(five, seven, locked);
        }

        static ChatWindowUse Use(Dictionary<string, object> w)
        {
            var u = J.Num(w, "utilization");
            if (u == null) return null;
            long at = J.Long(w, "resetsAt");
            return new ChatWindowUse(Math.Max(0, Math.Min(1, u.Value)), at > 0 ? DateTimeOffset.FromUnixTimeSeconds(at) : (DateTimeOffset?)null);
        }
    }
}
