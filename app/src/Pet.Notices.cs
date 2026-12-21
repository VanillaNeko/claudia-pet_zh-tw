using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Forms = System.Windows.Forms;

namespace Claudia
{
    sealed partial class Pet
    {
        static double NoticeNow => (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
        readonly TaskNoticePolicy taskNotices = new TaskNoticePolicy(NoticeNow);
        void TaskNotice(string id, string kind, double timestamp)
        {
            var enabled = Store.AppOn(kind == "waiting" ? "notifyWaiting" : "notifyResults");
            if (!taskNotices.Accept(id, kind, timestamp, NoticeNow, enabled,
                SessionHostInFront(), Store.AppOn("notifyBackgroundOnly"))) return;
            var title = kind == "waiting" ? "Claude 需要你確認" : kind == "error" ? "Claude 任務出錯" : "Claude 任務已完成";
            var text = kind == "waiting" ? "有授權申請或問題等待你處理，回到 Claude 看一下吧。" :
                kind == "error" ? "這一輪未能正常完成，請回到 Claude 檢視。" : "這一輪工作已結束，可以回到 Claude 檢視結果。";
            tray?.ShowBalloonTip(6000, title, text, kind == "error" ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        }
        /// <summary>前景是不是哪個 Claude Code 工作階段所在的視窗（VS Code、終端機、Claude 桌面端……；外掛記下的 host 程序編號）</summary>
        bool SessionHostInFront()
        {
            var front = Native.ForegroundPid();
            if (front == 0) return false;
            foreach (var s in sessionBook.Values)
                try { if (s.TryGetValue("host", out var h) && h != null && Convert.ToUInt32(h) == front) return true; } catch { }
            return false;
        }
        void NoticeFromState(Dictionary<string, object> state)
        {
            // New plugin versions use per-session event files; fallback supports already-open old sessions.
            if (state.ContainsKey("noticeV") || !state.TryGetValue("ts", out var ts)) return;
            var pose = state.TryGetValue("pose", out var p) ? p as string : null;
            var ev = state.TryGetValue("event", out var e) ? e as string : null;
            var kind = pose == "asking" ? "waiting" : ev == "Stop" && (pose == "happy" || pose == "proud") ? "complete" :
                ev == "Stop" && pose == "oops" ? "error" : null;
            if (kind != null) TaskNotice("state:" + ts + ":" + kind, kind, Convert.ToDouble(ts));
        }
        void PollTaskNotices()
        {
            try {
                foreach (var file in Directory.EnumerateFiles(Store.State, "claude-notify-*.json")) {
                    var fi = new FileInfo(file);
                    if (fi.Length > 100000 || (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalMinutes > 2) continue;
                    var key = "notice:" + file; var stamp = fi.LastWriteTimeUtc.Ticks + ":" + fi.Length;
                    if (scanStamps.TryGetValue(key, out var previous) && previous == stamp) continue;
                    var data = Store.ReadJson(file);
                    if (data == null || !data.TryGetValue("events", out var raw) || !(raw is object[] events)) continue;
                    scanStamps[key] = stamp;
                    foreach (var value in events.OfType<Dictionary<string, object>>()) {
                        if (value.TryGetValue("id", out var id) && value.TryGetValue("kind", out var kind) && value.TryGetValue("ts", out var ts))
                            TaskNotice(id as string, kind as string, Convert.ToDouble(ts));
                    }
                }
            } catch (Exception e) { Store.Log("讀取任務通知失敗: " + e.Message); }
        }
    }
}
