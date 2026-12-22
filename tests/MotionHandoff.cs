using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;

namespace Claudia
{
    // Test-only partial class: calls the real mouse-up handoff against an unshown DirectHost HWND.
    sealed partial class Pet
    {
        public static void TestHandoff()
        {
            var policy = new TaskNoticePolicy(100);
            Check(!policy.Accept("old", "complete", 99, 101, true, false), "Startup replay was not suppressed");
            Check(!policy.Accept("front", "waiting", 101, 101, true, true), "Foreground notification was not suppressed");
            Check(!policy.Accept("front", "waiting", 101, 102, true, false), "Suppressed event replayed later");
            Check(policy.Accept("one", "complete", 102, 102, true, false), "Fresh completion was suppressed");
            Check(!policy.Accept("one", "complete", 102, 112, true, false), "Duplicate event replayed");
            Check(!policy.Accept("burst", "complete", 103, 103, true, false), "Burst was not coalesced");
            Check(!policy.Accept("off", "error", 104, 104, false, false), "Notified while switched off");
            // Bursts are coalesced per session: two sessions finishing together both notify.
            Check(TaskNoticePolicy.SessionOf("s:1:1700000000000:3") == "s:1" && TaskNoticePolicy.SessionOf("one") == "" && TaskNoticePolicy.SessionOf(null) == "", "Session was not read from the event id");
            Check(policy.Accept("a:1:1", "complete", 120, 120, true, false), "First session was suppressed");
            Check(policy.Accept("b:1:1", "complete", 121, 121, true, false), "Second session was swallowed by the first one's burst");
            Check(!policy.Accept("a:2:2", "complete", 122, 122, true, false), "Burst within one session was not coalesced");
            var (noticeTitle, noticeText) = TaskNoticePolicy.Describe("complete", "proj", true);
            Check(noticeTitle == "proj：任務已完成" && noticeText.Contains("按這裡"), "Notification does not name the project");
            (noticeTitle, noticeText) = TaskNoticePolicy.Describe("waiting", null, false);
            Check(noticeTitle == "Claude 需要你確認" && !noticeText.Contains("按這裡"), "Notification promises a jump it cannot make");
            // Only the window of the session itself counts as "in front".
            Check(SessionWindow.IsFront(7, "Code.exe", "proj", 7, "a.cs - proj - Visual Studio Code"), "Own editor window was not recognised");
            Check(!SessionWindow.IsFront(7, "Code.exe", "proj", 7, "a.cs - other - Visual Studio Code"), "Another project's editor window counted as this session's");
            Check(SessionWindow.IsFront(7, "Code.exe", "proj", 7, "Welcome"), "Editor title without a project was rejected");
            Check(SessionWindow.IsFront(8, "WindowsTerminal.exe", "proj", 8, "x - y"), "Terminal window was not recognised");
            Check(!SessionWindow.IsFront(8, "WindowsTerminal.exe", "proj", 7, "proj") && !SessionWindow.IsFront(0, null, null, 0, ""), "Unrelated window counted as the session's");
            Console.WriteLine("PASS: notification freshness, foreground gating, duplicate/burst suppression and the on/off switch");
            Store.Settings = new Dictionary<string, object>(); // Test process only; no user files touched.

            // Hit rectangles arrive in canvas pixels and must reach the window in physical pixels (window width / canvas width).
            var input = new Pet(null) { Host = new DirectHost("test", 380, 362), ready = true };   // 380 = default canvas width (Pet.BaseWidth)
            input.hitRects = new object[] { new object[] { 10, 15, 50, 30 } };
            input.UpdateHitRects();
            var applied = input.Host.HitRects;
            Check(applied.Count == 1 && applied[0] == new Rectangle(10, 15, 50, 30), "Reported hit rectangle was not applied");
            input.UpdateHitRects();
            Check(ReferenceEquals(input.Host.HitRects, applied), "Unchanged hit geometry was rebuilt");
            input.Host.Width = 760;   // twice the 380 canvas
            input.UpdateHitRects();
            Check(input.Host.HitRects.Count == 1 && input.Host.HitRects[0] == new Rectangle(20, 30, 100, 60), "Cached hit rectangle was not rescaled");
            input.Host.Dispose();
            Console.WriteLine("PASS: reported hit geometry is reused and rescaled on resize");

            foreach (var direction in new[] { -1, 1 })
            {
                var pet = new Pet(null);
                pet.Host = new DirectHost("test", 260, 362) { Bounds = new Rectangle(400, 300, 260, 362) };
                var moves = 0;
                pet.Host.MessageHook = (msg, wp) => { if (msg == 0x0046) moves++; return false; };   // WM_WINDOWPOSCHANGING
                pet.hwnd = pet.Host.Handle;   // creates the HWND without showing it
                Native.GetWindowRect(pet.hwnd, out var before);
                pet.motionId = 73;
                pet.dragging = true;
                pet.dragTick0 = Environment.TickCount;
                pet.EndDrag();
                Native.GetWindowRect(pet.hwnd, out var after);
                Check(before.Left == after.Left && before.Top == after.Top, "Mouse-up moved the actual HWND");
                Check(pet.flying && !pet.dragging, "Host failed to enter flight handoff");
                // A delayed pre-release browser frame must never pull the window backwards.
                pet.AcceptMotion(new Dictionary<string, object> { ["id"] = 73, ["phase"] = "drag", ["x"] = before.Left - 50, ["y"] = before.Top });
                Native.GetWindowRect(pet.hwnd, out after);
                Check(after.Left == before.Left, "Late drag frame was accepted after release");
                pet.AcceptMotion(new Dictionary<string, object> { ["id"] = 73, ["phase"] = "flight", ["x"] = before.Left + direction * 10, ["y"] = before.Top });
                Native.GetWindowRect(pet.hwnd, out after);
                Check(after.Left == before.Left + direction * 10, "Flight frame was not applied");
                Check(moves > 0, "The HWND did not report a position change");
                var appliedMoves = moves;
                pet.AcceptMotion(new Dictionary<string, object> { ["id"] = 73, ["phase"] = "flight", ["x"] = after.Left + 0.2, ["y"] = after.Top });
                Check(moves == appliedMoves, "Duplicate rounded flight position moved the HWND again");
                pet.AcceptMotion(new Dictionary<string, object> { ["id"] = 72, ["phase"] = "flight", ["x"] = before.Left - direction * 100, ["y"] = before.Top });
                Native.GetWindowRect(pet.hwnd, out after);
                Check(after.Left == before.Left + direction * 10, "Old gesture frame was accepted");
                pet.StopMotion(false);
                pet.Host.Dispose();
            }
            Console.WriteLine("PASS: real DirectHost handoff preserves position and skips stale and duplicate window moves");
        }
        static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    }
    static class MotionHandoffRunner
    {
        static void TestCharacterMigration(string id)
        {
            Store.LoadSettings();
            var source = Path.Combine(Store.BuiltinCharacters, id);
            var data = Path.Combine(Store.Characters, id);
            try
            {
                Directory.CreateDirectory(source);
                Directory.CreateDirectory(data);
                File.WriteAllText(Path.Combine(source, "character.json"), "{}");
                File.Copy(Path.Combine(source, "character.json"), Path.Combine(data, "character.json"));
                File.WriteAllText(Path.Combine(source, "idle.png"), "original");
                File.Copy(Path.Combine(source, "idle.png"), Path.Combine(data, "idle.png"));
                File.WriteAllText(Path.Combine(data, "idle.png"), "modified");
                File.SetLastWriteTimeUtc(Path.Combine(data, "idle.png"), File.GetLastWriteTimeUtc(Path.Combine(source, "idle.png")));
                Store.SyncResources();
                Store.Manifest();
                if (Store.CharacterDir(id) != data ||
                    Store.CharactersRootFor("/characters/" + id + "/idle.png") != Store.Characters)
                    throw new Exception("A same-size local edit was removed or hidden");

                File.Delete(Path.Combine(data, "idle.png"));
                Store.Manifest();
                if (Store.CharacterDir(id) != source) throw new Exception("An incomplete local role hid the built-in");
                File.Copy(Path.Combine(source, "idle.png"), Path.Combine(data, "idle.png"));
                Store.SyncResources();
                Store.SyncResources();
                Store.Manifest();
                if (Directory.Exists(data) || Store.CharacterDir(id) != source ||
                    Store.CharactersRootFor("/characters/" + id + "/idle.png") != Store.BuiltinCharacters)
                    throw new Exception("The verified mirror was not retired or the built-in route failed");
                Console.WriteLine("PASS: built-in asset routing, exact mirror cleanup and preservation of local edits");
            }
            finally { if (Directory.Exists(source)) Directory.Delete(source, true); }
        }

        /// <summary>工作階段記錄：只留每個工作階段最新的、10 分鐘內的、格式對的</summary>
        static void TestSessionBook()
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Dictionary<string, object> S(object sid, object ts, string pose = "") => new Dictionary<string, object> { ["sid"] = sid, ["ts"] = ts, ["pose"] = pose };
            var book = new SessionBook();
            var got = book.Merge(new[] { S("a", now - 5, "old"), S("a", now, "new"), S("b", now - 900), S("c", double.NaN), S("", now) });
            if (string.Join(",", got.Select(x => x["sid"])) != "a,a,b") throw new Exception("Session book kept bad records: " + string.Join(",", got.Select(x => x["sid"])));
            if (book.Count != 1 || (string)book.Values[0]["sid"] != "a") throw new Exception("Session book kept an expired session");
            book.Merge(new[] { S("a", now - 1, "late") });
            if ((string)book.Values[0]["pose"] != "new") throw new Exception("An older session state arriving late won");

            Console.WriteLine("PASS: session book keeps the newest valid state per session for 10 minutes");
        }

        /// <summary>檢查更新的兩條規則：版本號怎麼比、GitHub 的回答怎麼認（不連網）</summary>
        static void TestUpdateCheck()
        {
            var newer = new[] { ("v0.5.2", "0.5.1", true), ("0.10.0", "0.9.9", true), ("1.0", "0.9.9", true), ("0.5.1", "0.5.1", false),
                ("0.5.1-beta", "0.5.1", false), ("0.4.2", "0.5.1", false), ("latest", "0.5.1", false), ("0.5.2", "dev", false) };
            foreach (var (a, b, want) in newer) if (UpdateCheck.Newer(a, b) != want) throw new Exception($"Newer({a}, {b}) should be {want}");
            var ok = UpdateCheck.Parse("{\"tag_name\": \"v1.1.0\", \"html_url\": \"https://github.com/VanillaNeko/claudia-pet_zh-tw/releases/tag/v1.1.0\"}");
            if (ok?.version != "1.1.0" || ok?.url != "https://github.com/VanillaNeko/claudia-pet_zh-tw/releases/tag/v1.1.0") throw new Exception("Release not parsed");
            if (UpdateCheck.Parse("{\"tag_name\": \"1.1.0\", \"html_url\": \"https://evil.example/x\"}")?.url != UpdateCheck.ReleasesPage) throw new Exception("A non-GitHub page was kept");
            if (UpdateCheck.Parse("{\"tag_name\": \"1.1.0\", \"html_url\": \"https://github.com/kirito1207/claudia-pet/releases/tag/v1.1.0\"}")?.url != UpdateCheck.ReleasesPage) throw new Exception("An upstream page was kept");
            if (!UpdateCheck.Api.Contains("/repos/VanillaNeko/claudia-pet_zh-tw/") || !UpdateCheck.Ours(UpdateCheck.ReleasesPage) || !UpdateCheck.Enabled) throw new Exception("Update check does not ask this repo");
            if (UpdateCheck.Parse("{\"message\": \"Not Found\"}") != null || UpdateCheck.Parse("not json") != null || UpdateCheck.Parse("{\"tag_name\": \"nightly\"}") != null)
                throw new Exception("An unreadable answer was taken as a release");
            Console.WriteLine("PASS: update check asks this repo, compares version numbers and only takes its release pages");
        }

        /// <summary>今天的成績：只加今天的，改過的檔案跨工作階段去重，說法按有沒有那一項增減</summary>
        static void TestDayStats()
        {
            Dictionary<string, object> R(string day, int turns, int tools, int work, int longest, int commits, int pass, int fail, params string[] files) =>
                new Dictionary<string, object> { ["day"] = day, ["turns"] = turns, ["tools"] = tools, ["work"] = work, ["longest"] = longest,
                    ["commits"] = commits, ["testPass"] = pass, ["testFail"] = fail, ["files"] = new System.Collections.ArrayList(files) };
            var said = DayStats.Summary(new[] { R("2026-12-09", 3, 40, 1500, 900, 1, 2, 1, "a", "b"), R("2026-12-09", 2, 10, 3300, 600, 0, 0, 0, "b", "c"),
                R("2026-12-08", 99, 99, 99, 99, 99, 99, 99, "z") }, "2026-12-09");
            var want = new[] { "今天陪你跑了 5 輪、共 1 小時 20 分，用了 50 次工具", "改了 3 個檔案，commit 1 次", "測試綠了 2 次、紅了 1 次，最長一輪 15 分鐘" };
            if (string.Join("|", said) != string.Join("|", want)) throw new Exception("Day stats: " + string.Join("|", said));
            said = DayStats.Summary(new[] { R("2026-12-09", 1, 4, 50, 50, 0, 3, 0) }, "2026-12-09");
            if (string.Join("|", said) != "今天陪你跑了 1 輪、共 不到 1 分鐘，用了 4 次工具|測試跑了 3 次，全都綠燈") throw new Exception("Day stats (small): " + string.Join("|", said));
            said = DayStats.Summary(new[] { R("2026-12-08", 1, 1, 1, 1, 0, 0, 0) }, "2026-12-09");
            if (said.Length != 1 || said[0] != "今天還沒一起工作過喔") throw new Exception("Day stats counted another day");
            // 最近 7 天：12-03～12-09；同一個檔案跨天只算一個，範圍外的不算
            said = DayStats.Summary(new[] { R("2026-12-09", 1, 5, 600, 600, 1, 1, 0, "a"), R("2026-12-07", 2, 6, 3000, 1800, 0, 0, 0, "a", "b"), R("2026-12-07", 1, 1, 600, 600, 0, 0, 0),
                R("2026-12-03", 1, 1, 60, 60, 0, 0, 0), R("2026-12-02", 99, 99, 99999, 99999, 9, 9, 9, "z"), R("2026-12-10", 99, 99, 99999, 99999, 9, 9, 9, "y") }, "2026-12-09", "2026-12-03");
            want = new[] { "最近 7 天陪你跑了 5 輪、共 1 小時 11 分，用了 13 次工具", "改了 2 個檔案，commit 1 次", "測試跑了 1 次，全都綠燈，最長一輪 30 分鐘", "有 3 天一起工作，最忙的是 12/7（一），共 1 小時" };
            if (string.Join("|", said) != string.Join("|", want)) throw new Exception("Week stats: " + string.Join("|", said));
            said = DayStats.Summary(new[] { R("2026-12-09", 1, 1, 60, 60, 0, 0, 0) }, "2026-12-09", "2026-12-03");
            if (said.Length != 2) throw new Exception("Week stats named a busiest day out of one: " + string.Join("|", said));
            if (DayStats.Duration(3600) != "1 小時" || DayStats.Duration(89) != "1 分鐘") throw new Exception("Day stats duration");
            Console.WriteLine("PASS: day stats add up the asked days only, dedupe edited files and name the busiest day");
        }

        /// <summary>按工作階段卡片時挑哪個視窗：標題裡有專案資料夾名的優先，否則最上面那個沒被別的工作階段認走的</summary>
        static void TestSessionWindowPick()
        {
            SessionWindow.Win W(int h, string title) => new SessionWindow.Win { Handle = (IntPtr)h, Pid = 1, Title = title };
            var wins = new List<SessionWindow.Win> { W(1, "Pet.cs - other-repo - Visual Studio Code"), W(2, "README.md - Claudia-Pet_zh-TW - Visual Studio Code") };
            if (SessionWindow.Pick(wins, "claudia-pet_zh-tw") != (IntPtr)2) throw new Exception("Window with the project name not picked");
            if (SessionWindow.Pick(wins, "nowhere") != (IntPtr)1 || SessionWindow.Pick(wins, null) != (IntPtr)1) throw new Exception("Topmost window not picked");
            if (SessionWindow.Pick(new List<SessionWindow.Win>(), "x") != IntPtr.Zero) throw new Exception("Picked a window from nothing");
            // 多根工作區：標題寫的是工作區名，不是專案名。跳過寫著別的工作階段專案名的視窗
            var multiRoot = new List<SessionWindow.Win> { W(1, "Pet.cs - other-repo - Visual Studio Code"), W(2, "Pet.cs - work (Workspace) - Visual Studio Code") };
            if (SessionWindow.Pick(multiRoot, "claudia-pet_zh-tw", new[] { "other-repo", "claudia-pet_zh-tw", null }) != (IntPtr)2) throw new Exception("Window of another session picked");
            if (SessionWindow.Pick(wins, "nowhere", new[] { "other-repo", "claudia-pet_zh-tw" }) != (IntPtr)1) throw new Exception("No fallback when every window is claimed");
            Console.WriteLine("PASS: session card picks the window titled with its project, else the topmost one no other session claims");
        }

        /// <summary>監看 state 目錄：寫檔、改名蓋上去都會通知；別的檔案不會；目錄被刪掉重建後 Ensure 接著盯</summary>
        static void TestStateWatch(string dir)
        {
            using (var hit = new AutoResetEvent(false))
            using (var watch = new StateWatch(dir, () => hit.Set()))
            {
                if (!watch.Ok) throw new Exception("State folder is not watched");
                File.WriteAllText(Path.Combine(dir, "seen-plugin"), "1");
                if (hit.WaitOne(500)) throw new Exception("Unrelated file raised a state change");
                var file = Path.Combine(dir, "claude-state.json");
                File.WriteAllText(file, "{}");
                if (!hit.WaitOne(3000)) throw new Exception("New state file was not noticed");
                Thread.Sleep(200); hit.Reset();
                File.WriteAllText(file, "{\"pose\":\"idle\"}");
                if (!hit.WaitOne(3000)) throw new Exception("Changed state file was not noticed");
                Directory.Delete(dir, true);
                for (var i = 0; i < 30 && Directory.Exists(dir); i++) Thread.Sleep(100);
                Thread.Sleep(200);
                watch.Ensure();
                Thread.Sleep(200); hit.Reset();
                if (!watch.Ok) throw new Exception("State folder is not watched after it was recreated");
                File.WriteAllText(file, "{}");
                if (!hit.WaitOne(3000)) throw new Exception("State change was missed after the folder was recreated");
            }
            Console.WriteLine("PASS: state folder watch reports state files only and recovers when the folder is recreated");
        }

        /// <summary>接入 / 撤銷外掛只動自己那一項：其餘排版、字元、順序照舊（用暫存資料夾裡的 settings.json，不碰真的）</summary>
        static void TestPluginSettings(string dir)
        {
            Directory.CreateDirectory(dir);
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", dir);
            var file = Path.Combine(dir, "settings.json");
            foreach (var original in new[]
            {
                "{\n  \"env\": {\n    \"A\": \"1\"\n  },\n  \"hooks\": [\n    {\n      \"cmd\": \"a && b > \\\"c\\\" 'x' \\\\ \\t 中文 😀\"\n    }\n  ],\n  \"n\": 1.50,\n  \"on\": true,\n  \"none\": null,\n  \"e\": [],\n  \"o\": {}\n}\n",
                "{\r\n\t\"env\": {\r\n\t\t\"A\": \"1\"\r\n\t}\r\n}",
            })
            {
                File.WriteAllText(file, original);
                Pet.SetPlugin(true);
                var text = File.ReadAllText(file);
                var env = (Dictionary<string, object>)Store.ReadJson(file)["env"];
                if (!((string)env["CLAUDE_CODE_PLUGIN_DIRS"]).EndsWith("plugin") || (string)env["A"] != "1") throw new Exception("Plugin was not added: " + text);
                Pet.SetPlugin(false);
                text = File.ReadAllText(file);
                if (text != original) throw new Exception("settings.json was reformatted:\n" + text);
            }
            File.Delete(file);
            Pet.SetPlugin(true);
            if (!File.ReadAllText(file).StartsWith("{\n  \"env\": {\n    \"CLAUDE_CODE_PLUGIN_DIRS\": ")) throw new Exception("New settings.json is not indented");
            Console.WriteLine("PASS: connecting and disconnecting the plugin leaves the rest of settings.json exactly as it was");
        }

        [STAThread]
        static int Main()
        {
            var id = "test-" + Guid.NewGuid().ToString("N");
            var data = Path.Combine(Path.GetTempPath(), "claudia-" + id);
            Environment.SetEnvironmentVariable("CLAUDIA_DATA_DIR", data);
            Environment.SetEnvironmentVariable("CLAUDIA_STATE_DIR", Path.Combine(data, "state"));
            try { Pet.TestHandoff(); TestCharacterMigration(id); TestSessionBook(); TestUpdateCheck(); TestDayStats(); TestSessionWindowPick(); TestPluginSettings(Path.Combine(data, "claude")); TestStateWatch(Path.Combine(data, "watch")); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally { if (Directory.Exists(data)) Directory.Delete(data, true); }
        }
    }
}
