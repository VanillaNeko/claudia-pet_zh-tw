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
            notices.Enqueue((kind, StateOf(TaskNoticePolicy.SessionOf(id))));
            ShowNextNotice();
        }

        // 按通知切到那個工作階段的視窗。系統只說「通知被按了」、不說是哪一則，所以一次只放一則：
        // 前一則關掉、被按、或過了 7 秒才放下一則，按到的就是 shownNotice 這一則。
        // 記的是當時的狀態（不是編號）：通知放很久才按，sessionBook 裡 10 分鐘前的早就清掉了
        readonly Queue<(string kind, Dictionary<string, object> state)> notices = new Queue<(string, Dictionary<string, object>)>();
        Dictionary<string, object> shownNotice;
        bool noticeUp;
        int noticeTurn;
        void SetupNotices()
        {
            tray.BalloonTipClicked += (_, __) => { var st = shownNotice; NoticeGone(); if (st != null) FocusSession(st); };
            tray.BalloonTipClosed += (_, __) => NoticeGone();
        }
        void NoticeGone() { if (!noticeUp) return; noticeUp = false; ShowNextNotice(); }
        void ShowNextNotice()
        {
            if (noticeUp || tray == null || notices.Count == 0) return;
            var (kind, st) = notices.Dequeue();
            shownNotice = st; noticeUp = true;
            var (title, text) = TaskNoticePolicy.Describe(kind, Text(st, "project"), HostOf(st) > 0);
            tray.ShowBalloonTip(6000, title, text, kind == "error" ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
            var turn = ++noticeTurn;
            After(7000, () => { if (turn == noticeTurn) NoticeGone(); });   // 勿擾時系統不一定說「關掉了」
        }

        Dictionary<string, object> StateOf(string sid) => sessionBook.Values.FirstOrDefault(s => s["sid"] as string == sid);
        static string Text(Dictionary<string, object> st, string key) => st != null && st.TryGetValue(key, out var v) ? v as string : null;
        /// <summary>工作階段所在視窗的程序編號（外掛記下的 host），不知道是 0</summary>
        static int HostOf(Dictionary<string, object> st)
        {
            try { return st != null && st.TryGetValue("host", out var h) && h != null ? Convert.ToInt32(h) : 0; } catch { return 0; }
        }
        /// <summary>前景是不是 sid 這個工作階段所在的視窗（VS Code、終端機、Claude 桌面端……；外掛記下的 host、hostExe、project）。不認得的工作階段算不是</summary>
        bool SessionInFront(string sid)
        {
            var st = StateOf(sid);
            if (st == null) return false;
            var (pid, title) = BackNative.Front();
            return SessionWindow.IsFront((uint)Math.Max(0, HostOf(st)), Text(st, "hostExe"), Text(st, "project"), pid, title);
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
