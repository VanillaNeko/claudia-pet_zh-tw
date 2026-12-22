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
            // 正看著那個工作階段所在的視窗時不彈：結果就在眼前，氣泡也留著那句話
            if (!taskNotices.Accept(id, kind, timestamp, NoticeNow, Store.AppOn("notify"), SessionInFront(TaskNoticePolicy.SessionOf(id)))) return;
            var title = kind == "waiting" ? "Claude 需要你確認" : kind == "error" ? "Claude 任務出錯" : "Claude 任務已完成";
            var text = kind == "waiting" ? "有授權申請或問題等待你處理，回到 Claude 看一下吧。" :
                kind == "error" ? "這一輪未能正常完成，請回到 Claude 檢視。" : "這一輪工作已結束，可以回到 Claude 檢視結果。";
            tray?.ShowBalloonTip(6000, title, text, kind == "error" ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        }
        /// <summary>前景是不是 sid 這個工作階段所在的視窗（VS Code、終端機、Claude 桌面端……；外掛記下的 host、hostExe、project）。不認得的工作階段算不是</summary>
        bool SessionInFront(string sid)
        {
            var st = sessionBook.Values.FirstOrDefault(s => s["sid"] as string == sid);
            if (st == null) return false;
            string Text(string key) => st.TryGetValue(key, out var v) ? v as string : null;
            var host = 0u;
            try { if (st.TryGetValue("host", out var h) && h != null) host = Convert.ToUInt32(h); } catch { }
            var (pid, title) = BackNative.Front();
            return SessionWindow.IsFront(host, Text("hostExe"), Text("project"), pid, title);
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
