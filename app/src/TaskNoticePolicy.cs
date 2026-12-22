using System.Collections.Generic;

namespace Claudia
{
    // Pure policy for the plugin's notification events: fresh, enabled, not while the session's window is in front, no duplicates or bursts.
    public sealed class TaskNoticePolicy
    {
        readonly double started;
        readonly HashSet<string> seen = new HashSet<string>();
        readonly Dictionary<string, double> shown = new Dictionary<string, double>();
        public TaskNoticePolicy(double startedAt) { started = startedAt; }
        /// <summary>Event ids are "session:milliseconds:sequence" (plugin writeNotice). Returns the session, or "" for any other shape.</summary>
        public static string SessionOf(string id)
        {
            var end = id?.LastIndexOf(':') ?? -1;
            if (end > 0) end = id.LastIndexOf(':', end - 1);
            return end > 0 ? id.Substring(0, end) : "";
        }
        /// <summary>Title and text of the Windows notification. project may be empty; canJump = clicking it can bring the session's window up.</summary>
        public static (string title, string text) Describe(string kind, string project, bool canJump)
        {
            var what = kind == "waiting" ? "需要你確認" : kind == "error" ? "任務出錯" : "任務已完成";
            var text = kind == "waiting" ? "有授權要求或問題等你處理" : kind == "error" ? "這一輪沒有正常完成" : "這一輪工作已結束";
            return ((string.IsNullOrEmpty(project) ? "Claude " : project + "：") + what, text + (canJump ? "，按這裡切到那個視窗。" : "，回到 Claude 看一下吧。"));
        }
        public bool Accept(string id, string kind, double timestamp, double now, bool enabled, bool foreground)
        {
            if (string.IsNullOrEmpty(id) || !seen.Add(id)) return false;
            if (seen.Count > 2000) { seen.Clear(); shown.Clear(); seen.Add(id); }
            if (kind != "complete" && kind != "error" && kind != "waiting") return false;
            if (double.IsNaN(timestamp) || double.IsInfinity(timestamp) || timestamp < started || timestamp > now + 5 || now - timestamp > 60) return false;
            if (!enabled || foreground) return false;
            // Coalesce bursts and duplicate fallback/queue signals of one session; never postpone them for replay.
            var key = kind + ":" + SessionOf(id);
            if (shown.TryGetValue(key, out var previous) && now - previous < 8) return false;
            shown[key] = now; return true;
        }
    }
}
