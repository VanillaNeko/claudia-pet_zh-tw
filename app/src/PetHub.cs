using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Claudia
{
    // 多開協調（2026-11-27 重寫：每隻平級，負責人可以交接。Linux 版是 linux/claudia/pethub.py，兩邊訊息格式一樣）。
    //
    // 每隻桌寵是一個程序，程式碼完全一樣，介面上也沒有區別（選單一樣、都能被送走、「退出」只走自己）。
    // 系統裡只能有一份的東西——系統匣圖示、全域快速鍵、任務通知、指令列入口（再次開啟程式）、多開名單——由「負責人」管：
    // 誰拿到負責人鎖（原來的單執行個體互斥量 Local\Claudia-使用者名稱，外掛 / MCP 看它判斷在不在跑）誰就是負責人，
    // 它開一個命名管道（只有當前使用者能連），別的幾隻連上來、一直連著。
    // - 名單（pets.json）只有負責人寫，順序就是介面上的「第幾只」。加一隻、送走、退出、改名、換地方、藏起來、改共用設定
    //   都是發給負責人的請求（帶編號，負責人一定回一句成沒成）；改的是別的那隻，負責人轉給它，它照做後回話，
    //   再把自己的新名字 / 待在哪報上來。名單變了負責人發給所有連著的，各自的設定頁收到就重新整理。
    // - 負責人走了（退出、被送走）：先把自己從名單去掉、告訴大家下一任是名單上的第一隻、馬上放開負責人鎖再揮手走；
    //   下一任搶到鎖就當負責人，別的重新連上它。負責人突然沒了（崩潰）：大家按名單順序輪流試，排第一的馬上試，
    //   第二的等 2 秒才試，以此類推，所以還是名單上的下一隻接手。
    // - 「退出」只走這一隻；名單裡最後一隻也走了才記下「從選單退出過」。系統匣的「全部退出」大家一起走，名單留著下次一起回來。
    // - 「全部退出」時留一個記號（資料目錄的 pets-stopping），一直留到使用者手動開啟程式（見 Program.ChooseIdentity）：
    //   有它在，退出前就已經在啟動、來晚了的那隻不接手、不叫回別人，直接跟著走；負責人揮手那兩秒裡才來報到的，直接叫它走。
    // - 加一隻：新的那隻報到了才寫進名單、才算成功（2026-11-27 Codex 複審：原來先寫名單，負責人換了、全部退出、
    //   清理失敗都可能留下一條沒加成的，下次開啟又被叫出來）。報到前它只在負責人的記憶體裡（PetAdds，名單上顯示
    //   「還在出來的路上」、佔一個名額）；每次新增有自己的編號，30 秒沒報到只把這一次去掉。起不來就馬上說沒成。
    //   新的那隻啟動時拿到這次新增的標記（--join），報到時帶回來；對不上的（取消前叫出來、來晚了的舊程序）叫它走。
    //   剛取消的編號 30 秒內先不再用（舊程序可能還在啟動、還沒拿到這個編號的鎖）。
    //   剛送走的那隻還在揮手、編號都被佔著時，先不加，叫使用者等它走了再試。
    // - 共用設定只有負責人寫：哪一隻改，就把「哪一項、改成什麼」交給負責人（appSet），它先寫 app.json，寫成了才叫大家重讀。
    // - 各個 Claude Code 工作階段的狀態（state 目錄裡的 claude-session-*.json）只有負責人掃，掃到變化發給大家（sessions）；
    //   新報到、斷線重連的先收到一份完整的（負責人手上留著最近 10 分鐘的），換了負責人新的那隻第一次掃時整份發一遍。
    //   原來每隻每 0.3 秒各掃一遍目錄（2026-11-27 Codex 複審）。
    // - 每隻正常走之前跟負責人說一聲 bye。沒說就斷了的（崩潰、被殺）負責人 3 秒後把它叫回來；新負責人接手時也把名單上
    //   沒在跑的（比如崩潰的上一任）叫回來。同一只 10 分鐘內最多叫回 3 次，免得反覆崩潰一直重開。
    // 一行一條 JSON：
    //   別的 → 負責人：hello {id, name, mode, join}；state {name, mode}；done {rid}；bye {}；req 的 op 還有 checkUpdate（現在檢查更新）
    //                  req {rid, op, id, action, value}，op：add | leave | pet | quitAll | hide | show | appSet（action = 哪一項）
    //   指令列 → 負責人：cli {cmd: show | toggle | quit}
    //   負責人 → 別的：roster {leader, pets: [{id, index, name, mode, online}]}；cmd {rid, action: mode | rename | dismiss, value}；
    //                  signal {what: hide | show | quit}；app {}；handoff {next}；sessions {states}；reply {rid, ok, error}

    /// <summary>桌寵（Pet）給多開協呼叫的幾樣東西。回呼都在 Post 交回來的執行緒（介面執行緒）上調</summary>
    interface IPetHubHost
    {
        Dictionary<string, object> HubInfo();   // {name, mode}
        void HubApply(string action, string value);
        void HubRosterChanged();
        void HubNotice(string text);
        void HubSignal(string what);              // 藏 / 出 / 一起走，負責人自己也走這裡
        void HubAppChanged();                     // 共用設定變了，重讀
        void HubSessions(List<Dictionary<string, object>> states);   // 別的幾隻用：負責人掃到的工作階段狀態
        void HubCheckUpdate();   // 負責人用：別的幾隻在設定裡點了「現在檢查」
        bool HubLaunch(string id, string mode, string join);   // 負責人用：叫出來了沒有；join 是這次新增的標記（重新叫回來的沒有）
        bool HubRunning(string id);               // 負責人用：這一隻在不在跑
        bool HubLeaving();                        // 負責人用：自己是不是正要走
        void HubToggle();                         // 負責人用：隱藏快速鍵
        void HubUserQuit();                       // 負責人用：記下從選單退出過
        void HubLeaveSelf();                      // 負責人用：放開負責人鎖、關掉連線，再揮手走
        bool HubTryLead();                        // 別的幾隻用：搶負責人鎖，搶到就當負責人
        void HubMainLost();                       // 別的幾隻用：沒人負責了，跟著走
        void Post(Action a);                      // 交給介面執行緒
        void Later(int ms, Action a);             // 介面執行緒上的計時
    }

    /// <summary>一條連線：讀執行緒收一行交給 onMsg（經 Post 回介面執行緒），斷了調 onClose。
    /// 兩頭都用 PipeOptions.Asynchronous 開啟：同步方式開啟的管道，讀和寫在系統裡排隊，讀執行緒一直等著讀，介面執行緒就寫不出去</summary>
    sealed class PetLink
    {
        readonly PipeStream pipe;
        readonly StreamWriter writer;
        readonly object writeLock = new object();
        readonly Action<PetLink> onClose;
        public string Id;
        public bool Bye;
        public bool Closed { get; private set; }

        public PetLink(PipeStream pipe, IPetHubHost host, Action<PetLink, Dictionary<string, object>> onMsg, Action<PetLink> onClose)
        {
            this.pipe = pipe; this.onClose = onClose;
            writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            new Thread(() =>
            {
                try
                {
                    using (var reader = new StreamReader(pipe, new UTF8Encoding(false)))
                        for (string line; (line = reader.ReadLine()) != null;)
                        {
                            Dictionary<string, object> msg;
                            try { msg = Store.Json.DeserializeObject(line) as Dictionary<string, object>; } catch { continue; }
                            if (msg != null) host.Post(() => { if (!Closed) onMsg(this, msg); });
                        }
                }
                catch { }
                host.Post(Fail);
            }) { IsBackground = true, Name = "PetLink" }.Start();
        }

        public void Send(Dictionary<string, object> msg)
        {
            if (Closed) return;
            try { lock (writeLock) writer.WriteLine(Store.Json.Serialize(msg)); }
            catch { Fail(); }   // 寫的時候先發現斷了：也要走斷線處理（原來只關掉，讀執行緒隨後看到已關就跳過，客戶端永遠不重連，2026-11-27 Codex 複審）
        }

        /// <summary>斷了：關掉並通知一次（讀執行緒和傳送哪邊先發現都一樣，都在介面執行緒上調）</summary>
        void Fail()
        {
            if (Closed) return;
            Close();
            onClose(this);
        }

        public void Close()
        {
            if (Closed) return;
            Closed = true;
            // 負責人這頭先斷開再關：讀執行緒正等著讀的時候只 Dispose，控制代碼要等那次讀完才真的關，對面就一直不知道斷了
            if (pipe is NamedPipeServerStream server) try { server.Disconnect(); } catch { }
            try { pipe.Dispose(); } catch { }
        }
    }

    static class PetHubNames
    {
        // 同一個使用者、同一個登入工作階段裡才是一家（和 Local\ 下的互斥量一樣，遠端桌面的另一個工作階段是另一家）
        public static string Pipe => "Claudia-Pets-" + Environment.UserName + "-" + Process.GetCurrentProcess().SessionId;
        public static readonly string[] Actions = { "mode", "rename", "dismiss" };
        public static string S(Dictionary<string, object> m, string k) => m != null && m.TryGetValue(k, out var v) ? v as string : null;
        public static int I(Dictionary<string, object> m, string k) => m.TryGetValue(k, out var v) && v is int n ? n : 0;
        public static Dictionary<string, object> Info(string name, string mode) =>
            new Dictionary<string, object> { ["name"] = name ?? "", ["mode"] = mode == "desktop" ? "desktop" : "claude" };
        public static Dictionary<string, object> InfoFromSettings(Dictionary<string, object> s) =>
            Info(s.TryGetValue("names", out var nv) && nv is Dictionary<string, object> names && names.TryGetValue("claude", out var cn) ? cn as string : "",
                S(s, "mode"));

        static string StopPath => Path.Combine(Store.Data, "pets-stopping");
        /// <summary>「全部退出」過、使用者還沒手動開啟（2026-11-27 Codex 複審：原來 30 秒後就放行，來得更晚的又會把大家叫回來）</summary>
        public static bool Stopping()
        {
            try { return File.Exists(StopPath); } catch { return false; }
        }
        public static void MarkStopping() { try { File.WriteAllText(StopPath, ""); } catch { } }
        public static void ClearStopping() { try { File.Delete(StopPath); } catch { } }

        /// <summary>一條工作階段狀態能不能用：工作階段編號是非空字串、時間戳是數字（壞記錄只跳過那一條，不拖累整批）</summary>
        public static bool ValidSession(Dictionary<string, object> s) =>
            s != null && s.TryGetValue("sid", out var sid) && sid is string id && id.Length > 0
            && s.TryGetValue("ts", out var ts)
            && (ts is int || ts is long || ts is decimal || (ts is double d && !double.IsNaN(d) && !double.IsInfinity(d)));

        /// <summary>指令列（再次開啟程式）交給負責人；沒有負責人返回 false</summary>
        public static bool SendCli(string cmd, string pipeName = null, int timeoutMs = 1000)
        {
            try
            {
                using (var p = new NamedPipeClientStream(".", pipeName ?? Pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    p.Connect(timeoutMs);   // 管道不存在時 .NET 會一直試到超時：啟動時找負責人用短一點的
                    var bytes = new UTF8Encoding(false).GetBytes(Store.Json.Serialize(new Dictionary<string, object> { ["type"] = "cli", ["cmd"] = cmd }) + "\n");
                    p.Write(bytes, 0, bytes.Length);
                    p.Flush();
                    return true;
                }
            }
            catch { return false; }
        }
    }

    interface IPetHub
    {
        void Start();
        void Close();
        List<Dictionary<string, object>> Roster(string selfId);
        void Report();
        void Request(string op, string id = null, string action = null, string value = null, Action<bool, string> reply = null);
    }

    /// <summary>工作階段編號 → 最近的狀態，只留 10 分鐘內的。負責人用它給新報到的補一份完整的，每隻桌寵用它在網頁重新載入時重放
    /// （2026-11-27 收攏：原來負責人、桌寵各寫了一份同樣的合併 / 過期）</summary>
    sealed class SessionBook
    {
        public const int KeepS = 600;
        readonly Dictionary<string, Dictionary<string, object>> bySid = new Dictionary<string, Dictionary<string, object>>();
        static double Ts(Dictionary<string, object> s) => Convert.ToDouble(s["ts"]);   // 進來前查過：一定是有限的數字

        /// <summary>收下一批：壞記錄跳過，同一個工作階段留新的，過期的扔掉。返回收下的（原樣順序）</summary>
        public List<Dictionary<string, object>> Merge(IEnumerable<Dictionary<string, object>> states)
        {
            var good = states.Where(PetHubNames.ValidSession).ToList();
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

    /// <summary>新加桌寵的幾種情況都在這一處（2026-11-27 收攏：原來散在 adding / cancelled 兩張表和好幾處判斷裡）。
    /// 一個編號要麼空著，要麼是下面兩種之一：
    ///   等報到：叫出來了，手上有這次新增的暗號和回話。報到、暗號對上 → Confirm 交出回話，負責人這時才寫名單；
    ///           暗號對不上（取消前叫出來、來晚了的舊程序）→ 叫它走，這一次照舊等著
    ///   暫留：叫出來過但沒加成（等不到、取消），舊程序可能還在啟動、還沒拿到這個編號的鎖，hold 毫秒內先不再用，過了自然空出來
    /// 等報到 → 沒成（起不來 / 等不到 / 取消）：End 交出回話；起不來的根本沒有程序，不用暫留。
    /// 每次新增的暗號不同：超時只去掉自己那一次，同一個編號後來又加的一次不受影響</summary>
    sealed class PetAdds
    {
        readonly Dictionary<string, (string token, Action<bool, string> reply)> waiting = new Dictionary<string, (string, Action<bool, string>)>();
        readonly Dictionary<string, int> held = new Dictionary<string, int>();   // 編號 → 什麼時候沒加成（TickCount）
        public bool Contains(string id) => waiting.ContainsKey(id);
        public IEnumerable<string> Ids => waiting.Keys;
        public bool Free(string id, int now, int holdMs) => !waiting.ContainsKey(id) && !(held.TryGetValue(id, out var at) && now - at < holdMs);
        public string Begin(string id, Action<bool, string> reply)
        {
            var token = Guid.NewGuid().ToString("N").Substring(0, 12);   // 隨機的：換了負責人也不會和舊程序手上的撞上
            waiting[id] = (token, reply);
            return token;
        }
        public string Token(string id) => waiting.TryGetValue(id, out var w) ? w.token : null;
        public Action<bool, string> Confirm(string id) { var w = waiting[id]; waiting.Remove(id); return w.reply; }
        /// <summary>這一次沒成：交出回話。token 不是現在這一次的（編號又被加了一次）返回 null，什麼都不動</summary>
        public Action<bool, string> End(string id, string token, bool hold, int now)
        {
            if (!waiting.TryGetValue(id, out var w) || w.token != token) return null;
            waiting.Remove(id);
            if (hold) held[id] = now;
            return w.reply;
        }
    }

    /// <summary>負責人這一頭：名單的唯一主人，轉發指令、廣播名單和訊號</summary>
    sealed class PetHubServer : IPetHub
    {
        public int RelaunchMs = 3000, AddWaitMs = 30000, RosterRetryMs = 1000;   // AddWaitMs：新加的那隻多久沒報到就算沒成；RosterRetryMs：名單讀不到時多久再讀
        const int RelaunchLimit = 3, RelaunchWindowS = 600;
        readonly IPetHubHost host;
        readonly string pipeName, selfId;
        readonly Dictionary<string, PetLink> clients = new Dictionary<string, PetLink>();
        readonly Dictionary<string, Dictionary<string, object>> info = new Dictionary<string, Dictionary<string, object>>();
        readonly Dictionary<int, Action<bool, string>> pending = new Dictionary<int, Action<bool, string>>();
        readonly Dictionary<string, List<int>> relaunched = new Dictionary<string, List<int>>();
        int nextRid;
        volatile bool closed;
        bool stopping;   // 全部退出了：再來報到的叫它走
        readonly PetAdds adds = new PetAdds();   // 新加、還沒報到的；報到了才寫進名單
        readonly SessionBook sessions;           // 桌寵自己那一份（一個程序只留一份）：新報到的先拿到一份完整的
        /// <summary>名單：負責人是它唯一的主人，以記憶體裡這份為準，pets.json 只是存下來下次用的。存成功了才換（2026-11-27 Codex 複審：
        /// 原來一次操作裡讀好幾次檔案，前後讀到的不一定是同一份）</summary>
        List<string> roster = new List<string>();
        bool rosterKnown;   // 讀到過名單了。沒讀到之前不判斷誰該走、不改名單
        bool broadcasting, again;
        NamedPipeServerStream listening;
        public bool Closed => closed;
        public IEnumerable<string> Connected => clients.Keys;

        public PetHubServer(IPetHubHost host, string pipeName = null, string selfId = null, SessionBook sessions = null)
        {
            this.host = host; this.pipeName = pipeName ?? PetHubNames.Pipe; this.selfId = selfId ?? Store.PetId;
            this.sessions = sessions ?? new SessionBook();
            LoadRoster();
        }

        /// <summary>從 pets.json 讀名單：當上負責人時一次（上一任走之前已經存好）；測試裡改了檔案後也用它。
        /// 讀不到（上一任剛好在寫、檔案壞了）不當成空名單：先連著重試幾次，還不行就隔一會兒再讀，讀到之前誰也不叫走、名單也不改</summary>
        public void LoadRoster()
        {
            for (var i = 0; i < 5; i++)
            {
                if (Store.TryRoster(out var ids)) { roster = ids; rosterKnown = true; return; }
                Thread.Sleep(40);
            }
            Store.Log("讀不到多開名單，先不判斷誰該走，過一會兒再讀");
            RetryRoster(1);
        }
        void RetryRoster(int tries)
        {
            host.Later(RosterRetryMs, () =>
            {
                if (closed || rosterKnown) return;
                if (!Store.TryRoster(out var ids))
                {
                    // 一直讀不到就是壞了（只有負責人寫，這時候沒人在寫）：改名移開，按現在連著的幾隻重建一份。
                    // 不然新增、送走、退出都一直被擋著「還沒讀到多開名單」（2026-12-12 review）
                    if (tries < 10 || !Store.SetAsideRoster()) { RetryRoster(tries + 1); return; }
                    ids = new[] { selfId }.Concat(clients.Keys.Where(k => k != selfId)).Distinct().Take(Store.MaxPets).ToList();
                    try { Store.SaveRoster(ids); } catch (Exception e) { Store.Log("重建多開名單沒能儲存: " + e.Message); }
                }
                roster = ids; rosterKnown = true;
                Store.Log("讀到多開名單了");
                // 讀不到時先收下的幾隻：現在能判斷了，不在名單上的叫它走；名單上沒在跑的叫回來
                foreach (var kv in clients.ToList()) if (!roster.Contains(kv.Key)) Cmd(kv.Value, 0, "dismiss", "");
                Adopt();
                BroadcastRoster();
            });
        }

        bool SaveRoster(List<string> next)
        {
            try { Store.SaveRoster(next); }
            catch (Exception e) { Store.Log("儲存多開名單失敗: " + e.Message); return false; }
            roster = next;
            return true;
        }

        public void Start()
        {
            try { File.Delete(Path.Combine(Store.Data, "pets-signal")); } catch { }   // 原來的訊號檔案、指令目錄用不到了
            try { Directory.Delete(Path.Combine(Store.Data, "pets-cmd"), true); } catch { }
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            new Thread(() =>
            {
                while (!closed)
                {
                    NamedPipeServerStream ps;
                    try
                    {
                        ps = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
                        listening = ps;
                        ps.WaitForConnection();
                    }
                    catch (Exception e)
                    {
                        if (closed) return;
                        Store.Log("多開連接出錯: " + e.Message);
                        Thread.Sleep(1000);
                        continue;
                    }
                    if (closed) { ps.Dispose(); return; }
                    // 交給介面執行緒時 hub 可能已經關了（排在關之後）：那就不收這條連線，免得留下一條沒人管的
                    host.Post(() => { if (closed) { try { ps.Disconnect(); } catch { } ps.Dispose(); } else new PetLink(ps, host, OnMsg, OnClose); });
                }
            }) { IsBackground = true, Name = "PetHub" }.Start();
        }

        public void Close()
        {
            if (closed) return;
            closed = true;
            try { listening?.Dispose(); } catch { }
            foreach (var link in clients.Values.ToList()) link.Close();
        }

        // ---- 名單 ----
        static string SettingsFileOf(string id) => id == "main" ? Path.Combine(Store.Data, "settings.json") : Path.Combine(Store.Data, "pets", id, "settings.json");

        public List<Dictionary<string, object>> Roster(string self = null)
        {
            self = self ?? selfId;
            var list = new List<Dictionary<string, object>>();
            var n = 0;
            foreach (var id in Members())
            {
                var i = id == selfId ? host.HubInfo() : info.TryGetValue(id, out var known) ? known
                    : PetHubNames.InfoFromSettings(Store.ReadJson(SettingsFileOf(id)) ?? new Dictionary<string, object>());
                list.Add(new Dictionary<string, object>
                {
                    ["id"] = id, ["index"] = ++n, ["self"] = id == self, ["name"] = i["name"], ["mode"] = i["mode"],
                    ["online"] = id == selfId || clients.ContainsKey(id),
                });
            }
            return list;
        }

        /// <summary>名單上的，加上新加、還沒報到的（排在後面）</summary>
        List<string> Members() => roster.Concat(adds.Ids.Where(i => !roster.Contains(i))).ToList();

        void BroadcastRoster()
        {
            // 發的時候某一隻斷了，會在這一輪裡面又要發一份（標它離線）；外面這一輪接著發的還是舊的（標它線上），
            // 大家最後收到的就是舊名單（2026-11-27 Codex 複審）。所以裡面那次只記一筆，這一輪發完再按最新的補發
            if (broadcasting) { again = true; return; }
            broadcasting = true;
            try
            {
                do
                {
                    again = false;
                    var pets = Roster().Select(p => p.Where(kv => kv.Key != "self").ToDictionary(kv => kv.Key, kv => kv.Value)).ToArray();
                    foreach (var link in clients.Values.ToList()) link.Send(new Dictionary<string, object> { ["type"] = "roster", ["leader"] = selfId, ["pets"] = pets });
                } while (again);
            }
            finally { broadcasting = false; }
            host.HubRosterChanged();
        }

        /// <summary>藏 / 出 / 一起走：發給連著的幾隻，負責人自己也照做</summary>
        public void Signal(string what)
        {
            foreach (var link in clients.Values.ToList()) link.Send(new Dictionary<string, object> { ["type"] = "signal", ["what"] = what });
            host.HubSignal(what);
        }

        public void Report() => BroadcastRoster();   // 負責人自己的名字 / 待在哪變了

        /// <summary>共用的東西變了（app.json、檢查更新的結果）：叫連著的幾隻重讀</summary>
        public void TellAppChanged() { foreach (var link in clients.Values.ToList()) link.Send(new Dictionary<string, object> { ["type"] = "app" }); }

        /// <summary>負責人掃到的工作階段狀態變化：記下來（新報到的先拿到一份完整的），發給連著的幾隻。返回收下的（壞記錄跳過）</summary>
        public List<Dictionary<string, object>> ShareSessions(List<Dictionary<string, object>> changed)
        {
            changed = sessions.Merge(changed);
            if (changed.Count != 0)
                foreach (var link in clients.Values.ToList()) link.Send(new Dictionary<string, object> { ["type"] = "sessions", ["states"] = changed.ToArray() });
            return changed;
        }
        public IEnumerable<string> SessionIds => sessions.Ids;

        /// <summary>剛接手：名單上沒在跑的（比如崩潰的上一任）叫回來</summary>
        public void Adopt() { if (rosterKnown) foreach (var id in roster) if (id != selfId) RelaunchLater(id); }   // 名單還沒讀到：讀到時再叫

        void RelaunchLater(string id)
        {
            host.Later(RelaunchMs, () =>
            {
                if (closed || stopping || PetHubNames.Stopping() || host.HubLeaving() || !roster.Contains(id) || host.HubRunning(id)) return;
                // 按毫秒相減再比：TickCount 開機約 24.9 天後變負，先除以 1000 再減就不能跨過那一刻（2026-12-12 review）
                var now = Environment.TickCount;
                var recent = (relaunched.TryGetValue(id, out var r) ? r : new List<int>()).Where(t => unchecked(now - t) < RelaunchWindowS * 1000).ToList();
                if (recent.Count >= RelaunchLimit) { Store.Log($"{id} 號最近反覆退出，先不叫它回來"); return; }
                recent.Add(now); relaunched[id] = recent;
                host.HubLaunch(id, null, null);
            });
        }

        // ---- 連著的那幾只、指令列發來的 ----
        void OnMsg(PetLink link, Dictionary<string, object> msg)
        {
            if (closed) { link.Close(); return; }   // 關了以後才排到的訊息：不收
            switch (PetHubNames.S(msg, "type"))
            {
                case "cli":
                    Cli(PetHubNames.S(msg, "cmd"));
                    link.Close();
                    break;
                case "hello":
                    var id = PetHubNames.S(msg, "id");
                    if (!Store.ValidPetId(id) || id == selfId) { link.Close(); return; }
                    if (stopping) { link.Send(new Dictionary<string, object> { ["type"] = "signal", ["what"] = "quit" }); return; }   // 大家正在一起走：晚到的也跟著走
                    if (adds.Contains(id))
                    {
                        // 取消前叫出來的舊程序來晚了：不是這一次的，叫它走
                        if (PetHubNames.S(msg, "join") != adds.Token(id)) { Cmd(link, 0, "dismiss", ""); return; }
                        if (!ConfirmAdd(id, link)) return;
                    }
                    if (rosterKnown && !roster.Contains(id)) { Cmd(link, 0, "dismiss", ""); return; }   // 名單還沒讀到：先收下，讀到了再判斷   // 還沒出來時就被送走了：叫它走
                    if (clients.TryGetValue(id, out var old) && old != link) old.Close();
                    link.Id = id; clients[id] = link;
                    info[id] = PetHubNames.Info(PetHubNames.S(msg, "name"), PetHubNames.S(msg, "mode"));
                    BroadcastRoster();
                    if (sessions.Count > 0) link.Send(new Dictionary<string, object> { ["type"] = "sessions", ["states"] = sessions.Values.ToArray() });   // 新報到、斷線重連：先給一份完整的
                    break;
                case "state":
                    if (link.Id == null) return;
                    info[link.Id] = PetHubNames.Info(PetHubNames.S(msg, "name"), PetHubNames.S(msg, "mode"));
                    BroadcastRoster();
                    break;
                case "req":
                    if (link.Id == null) return;
                    var rid = PetHubNames.I(msg, "rid");
                    Request(PetHubNames.S(msg, "op"), PetHubNames.S(msg, "id"), PetHubNames.S(msg, "action"), PetHubNames.S(msg, "value"),
                        (ok, error) => link.Send(new Dictionary<string, object> { ["type"] = "reply", ["rid"] = rid, ["ok"] = ok, ["error"] = error ?? "" }),
                        link.Id);
                    break;
                case "bye":
                    link.Bye = true;
                    break;
                case "done":
                    var done = PetHubNames.I(msg, "rid");
                    if (pending.TryGetValue(done, out var answer)) { pending.Remove(done); answer(true, ""); }
                    break;
            }
        }

        void OnClose(PetLink link)
        {
            if (link.Id == null || !clients.TryGetValue(link.Id, out var known) || known != link) return;
            clients.Remove(link.Id); info.Remove(link.Id);
            if (closed) return;
            BroadcastRoster();
            if (!link.Bye) { Store.Log($"{link.Id} 號沒打招呼就不見了，等一下叫它回來"); RelaunchLater(link.Id); }   // 崩潰、被殺
        }

        void Cli(string cmd)
        {
            if (cmd == "show") Signal("show");   // 再次開啟程式：大家都出來
            else if (cmd == "toggle") host.HubToggle();
            else if (cmd == "quit") QuitAll();
        }

        /// <summary>大家一起走，名單留著下次一起回來；留下記號，正在啟動的那隻別接手再把大家叫回來</summary>
        void QuitAll() { stopping = true; PetHubNames.MarkStopping(); host.HubUserQuit(); Signal("quit"); }

        static void Cmd(PetLink link, int rid, string action, string value) =>
            link.Send(new Dictionary<string, object> { ["type"] = "cmd", ["rid"] = rid, ["action"] = action, ["value"] = value ?? "" });

        // ---- 請求（別的幾隻發來的，和負責人自己介面上的，走同一條路）----
        public void Request(string op, string id = null, string action = null, string value = null, Action<bool, string> reply = null) =>
            Request(op, id, action, value, reply, selfId);

        void Request(string op, string id, string action, string value, Action<bool, string> reply, string sender)
        {
            reply = reply ?? ((ok, error) => { if (!ok && !string.IsNullOrEmpty(error)) host.HubNotice(error); });
            if (!rosterKnown && (op == "add" || op == "leave" || (op == "pet" && action == "dismiss")))
            { reply(false, "還沒讀到多開名單，等一下再試"); return; }   // 這幾樣要改名單：沒讀到就改會把別的幾隻沖掉
            var ids = Members();
            switch (op)
            {
                case "add":
                    if (ids.Count >= Store.MaxPets) { reply(false, $"已經有 {ids.Count} 隻了，家裡住不下啦"); return; }
                    // 剛送走的那隻還在揮手、佔著它的編號：跳過還在跑的編號，不然新程序拿不到鎖、起不來；都被佔著就先不加
                    var now = Environment.TickCount;
                    var fresh = Store.FreePetId(i => !ids.Contains(i) && !host.HubRunning(i) && adds.Free(i, now, AddWaitMs));
                    if (fresh == null) { reply(false, "剛送走的那隻還在揮手，等它走了再試"); return; }
                    // 這個編號以前用過、又送走了：舊設定不留給新來的（main 的設定在最上層，不刪）
                    if (fresh != "main") try { var old = Path.Combine(Store.Data, "pets", fresh, "settings.json"); if (File.Exists(old)) File.Delete(old); } catch { }
                    var token = adds.Begin(fresh, reply);   // 報到了才寫進名單、才回話
                    // 它連上來報到之前名單就先按要它待的地方顯示（不然先顯示成預設的 Claude 視窗裡，報到後才跳成桌面上）
                    info[fresh] = PetHubNames.Info("", value);
                    if (!host.HubLaunch(fresh, value == "desktop" ? "desktop" : "claude", token)) { EndAdd(fresh, token, "沒能叫出新的一隻", reserve: false); return; }
                    BroadcastRoster();
                    // 這一次等不到它報到：只去掉這一次（同一個編號後來又加了一次，那是另一次，不碰）
                    host.Later(AddWaitMs, () => { if (!closed) EndAdd(fresh, token, "新的一隻沒能出來，名額騰出來了"); });
                    return;
                case "leave":   // 選單裡的「退出」：只走發請求的這一隻
                    if (Leave(new List<string> { sender })) reply(true, ""); else reply(false, "沒能記下名單，先沒走");
                    return;
                case "quitAll": reply(true, ""); QuitAll(); return;
                case "hide": case "show": Signal(op); reply(true, ""); return;
                case "appSet":   // 改一項共用設定：只有負責人寫 app.json，寫成了才叫大家重讀
                    if (!Store.SetApp(action, value, out var appError)) { reply(false, appError); return; }
                    TellAppChanged();
                    host.HubAppChanged();
                    reply(true, ""); return;
                case "checkUpdate": host.HubCheckUpdate(); reply(true, ""); return;   // 設定裡「現在檢查」：負責人去問（見 UpdateCheck.cs）
            }
            if (op != "pet" || !PetHubNames.Actions.Contains(action) || !ids.Contains(id)) { reply(false, "這一隻已經不在了"); return; }
            if (adds.Contains(id))   // 還在出來的路上
            {
                if (action != "dismiss") { reply(false, "那一隻還沒出來，等一下再試"); return; }
                EndAdd(id, adds.Token(id), "這次新增取消了");
                reply(true, ""); return;
            }
            // 先回覆再走：送走的是負責人自己時，Leave 會關掉所有連線，之後再回覆就送不出去，對面只看到「和負責人斷開了」（2026-12-12 review）
            if (action == "dismiss") { Leave(new List<string> { id }, ok => reply(ok, ok ? "" : "沒能記下名單，先沒送走")); return; }
            if (id == selfId) { host.HubApply(action, value); reply(true, ""); return; }
            if (!clients.TryGetValue(id, out var target)) { reply(false, "那一隻還沒出來，等一下再試"); return; }
            var rid = ++nextRid;
            pending[rid] = reply;
            host.Later(5000, () => { if (pending.TryGetValue(rid, out var r)) { pending.Remove(rid); r(false, "那一隻沒有回應"); } });
            Cmd(target, rid, action, value);
        }

        /// <summary>這一次新增沒成（起不來、等不到、取消）：去掉、回話；不是這一次（編號又被加了一次）就不碰。沒寫過名單，不用改檔案。
        /// reserve：叫出來過的（取消、等不到）編號先空一陣——那個程序可能還在啟動；根本沒起來的不用留（2026-11-27 Codex 複審）</summary>
        void EndAdd(string id, string token, string error, bool reserve = true)
        {
            var answer = adds.End(id, token, reserve, Environment.TickCount);
            if (answer == null) return;
            if (!clients.ContainsKey(id)) info.Remove(id);
            Store.Log($"{id} 號沒加成：{error}");
            answer(false, error);
            BroadcastRoster();
        }

        /// <summary>新加的那隻報到了：這時才寫進名單、才回成功。寫不進去就說沒成，叫它走</summary>
        bool ConfirmAdd(string id, PetLink link)
        {
            var answer = adds.Confirm(id);
            if (!SaveRoster(roster.Where(i => i != id).Concat(new[] { id }).ToList()))
            {
                Cmd(link, 0, "dismiss", "");
                info.Remove(id);
                answer(false, "沒能記下名單，新的一隻先走了");
                BroadcastRoster();
                return false;
            }
            answer(true, "");
            return true;
        }

        /// <summary>這幾隻從名單裡去掉並揮手走（連著的告訴它，沒連著的等它報到時再叫它走）。負責人自己也在裡面：交給名單上的下一隻</summary>
        bool Leave(List<string> ids, Action<bool> answer = null)
        {
            var keep = roster.Where(i => !ids.Contains(i)).ToList();
            if (!SaveRoster(keep)) { answer?.Invoke(false); return false; }   // 沒記下來就先不走：不然下次開啟又會把它叫回來
            answer?.Invoke(true);
            if (keep.Count == 0) host.HubUserQuit();   // 最後一隻也走了：之後 Claude 先不把她叫出來
            foreach (var id in ids) if (clients.TryGetValue(id, out var link)) Cmd(link, 0, "dismiss", "");
            BroadcastRoster();
            if (ids.Contains(selfId))
            {
                foreach (var link in clients.Values.ToList()) link.Send(new Dictionary<string, object> { ["type"] = "handoff", ["next"] = keep.FirstOrDefault() });
                host.HubLeaveSelf();
            }
            return true;
        }
    }

    /// <summary>不是負責人的那幾只：連著負責人，名單以它發來的為準；負責人沒了按名單順序接手</summary>
    sealed class PetHubClient : IPetHub
    {
        public int RetryMs = 300, StepMs = 2000, StartWaitMs = 15000, LostWaitMs = 6000;
        readonly IPetHubHost host;
        readonly string pipeName, id, join;
        PetLink link;
        List<Dictionary<string, object>> pets = new List<Dictionary<string, object>>();
        string leader, successor;
        readonly Dictionary<int, Action<bool, string>> waiting = new Dictionary<int, Action<bool, string>>();
        int nextRid, lostSince;
        bool leaving, everConnected, searching;

        public PetHubClient(IPetHubHost host, string id = null, string pipeName = null, string join = null)
        {
            this.host = host; this.id = id ?? Store.PetId; this.pipeName = pipeName ?? PetHubNames.Pipe; this.join = join ?? Store.JoinToken;
        }

        public void Start() => Search();
        public bool Connected => link != null && !link.Closed;
        public string DebugState => $"link={(link == null ? "none" : link.Closed ? "closed" : "open")} searching={searching} leaving={leaving} everConnected={everConnected}";

        /// <summary>連負責人；連不上就按名單順序看輪不輪到自己接手</summary>
        void Search()
        {
            if (leaving || searching) return;
            searching = true;
            lostSince = Environment.TickCount;
            host.Later(1, Attempt);
        }

        /// <summary>在背景執行緒上試連一次（Connect 會等一小會兒），結果回介面執行緒處理</summary>
        void Attempt()
        {
            if (leaving) { searching = false; return; }
            new Thread(() =>
            {
                NamedPipeClientStream pipe = null;
                var p = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try { p.Connect(250); pipe = p; } catch { p.Dispose(); }
                host.Post(() => AfterAttempt(pipe));
            }) { IsBackground = true, Name = "PetHubConnect" }.Start();
        }

        /// <summary>我排第幾個接手（0 = 馬上），不在候選裡返回 null</summary>
        int? Rank()
        {
            var order = pets.Count > 0
                ? pets.Where(p => PetHubNames.S(p, "id") != leader && !(p.TryGetValue("online", out var o) && o is bool b && !b)).Select(p => PetHubNames.S(p, "id")).ToList()
                : Store.Roster().Where(i => i != leader).ToList();   // 剛啟動、還沒拿到名單：按名單檔案，負責人多半排在前面
            if (successor != null && order.Remove(successor)) order.Insert(0, successor);
            var i = order.IndexOf(id);
            return i < 0 ? (int?)null : i;
        }

        void AfterAttempt(NamedPipeClientStream pipe)
        {
            if (leaving) { pipe?.Dispose(); searching = false; return; }
            if (pipe != null) { searching = false; Attach(pipe); return; }
            var waited = Environment.TickCount - lostSince;
            if (PetHubNames.Stopping())   // 大家剛一起退出（使用者還沒手動開啟）：不接手、不把大家叫回來，跟著走
            { Store.Log("大家剛一起退出了，跟著走"); leaving = true; searching = false; host.HubMainLost(); return; }
            var rank = Rank();
            if (rank != null && waited >= rank.Value * StepMs && host.HubTryLead())
            {
                Store.Log("接手當負責人");
                leaving = true; searching = false;   // 這一頭不用了，桌寵已經換成負責人那一頭
                return;
            }
            var limit = (everConnected ? LostWaitMs : StartWaitMs) + (rank ?? 0) * StepMs;
            if (waited >= limit) { Store.Log("找不到負責人，跟著退出"); leaving = true; searching = false; host.HubMainLost(); return; }
            host.Later(RetryMs, Attempt);
        }

        void Attach(NamedPipeClientStream pipe)
        {
            link = new PetLink(pipe, host, OnMsg, OnClose);
            everConnected = true;
            var info = host.HubInfo();
            link.Send(new Dictionary<string, object> { ["type"] = "hello", ["id"] = id, ["name"] = info["name"], ["mode"] = info["mode"], ["join"] = join });
        }

        /// <summary>正常走：先跟負責人說再見（沒說就斷的會被叫回來）</summary>
        public void Close()
        {
            leaving = true;
            var l = link;   // 發再見時對面可能已經斷了（斷開處理會把 link 清掉），先拿住
            if (l == null) return;
            l.Send(new Dictionary<string, object> { ["type"] = "bye" });
            l.Close();
        }

        /// <summary>測試用：不說再見就斷開（模擬崩潰）</summary>
        public void Drop() { leaving = true; link?.Close(); }

        void OnClose(PetLink closed)
        {
            if (closed != link) return;
            link = null;
            foreach (var w in waiting.Values.ToList()) w(false, "和負責人斷開了");
            waiting.Clear();
            Search();
        }

        void OnMsg(PetLink from, Dictionary<string, object> msg)
        {
            switch (PetHubNames.S(msg, "type"))
            {
                case "roster":
                    if (msg.TryGetValue("pets", out var p) && p is object[] list)
                    {
                        pets = list.OfType<Dictionary<string, object>>().ToList();
                        leader = PetHubNames.S(msg, "leader");
                        successor = null;
                        host.HubRosterChanged();
                    }
                    break;
                case "cmd":
                    var action = PetHubNames.S(msg, "action");
                    if (!PetHubNames.Actions.Contains(action)) return;
                    if (action == "dismiss") leaving = true;
                    host.HubApply(action, PetHubNames.S(msg, "value"));
                    var rid = PetHubNames.I(msg, "rid");
                    if (rid != 0) from.Send(new Dictionary<string, object> { ["type"] = "done", ["rid"] = rid });
                    break;
                case "signal":
                    var what = PetHubNames.S(msg, "what");
                    if (what != "hide" && what != "show" && what != "quit") return;
                    if (what == "quit") leaving = true;
                    host.HubSignal(what);
                    break;
                case "app":
                    host.HubAppChanged();
                    break;
                case "sessions":
                    if (msg.TryGetValue("states", out var st) && st is object[] states) host.HubSessions(states.OfType<Dictionary<string, object>>().Where(PetHubNames.ValidSession).ToList());
                    break;
                case "handoff":
                    successor = PetHubNames.S(msg, "next");
                    break;
                case "reply":
                    var r = PetHubNames.I(msg, "rid");
                    if (waiting.TryGetValue(r, out var done))
                    {
                        waiting.Remove(r);
                        done(msg.TryGetValue("ok", out var ok) && ok is bool b && b, PetHubNames.S(msg, "error") ?? "");
                    }
                    break;
            }
        }

        public List<Dictionary<string, object>> Roster(string selfId = null)
        {
            selfId = selfId ?? id;
            if (pets.Count == 0)   // 還沒連上：至少列出自己
            {
                var info = host.HubInfo();
                return new List<Dictionary<string, object>> { new Dictionary<string, object>
                    { ["id"] = selfId, ["index"] = 1, ["self"] = true, ["name"] = info["name"], ["mode"] = info["mode"], ["online"] = true } };
            }
            return pets.Select(p => new Dictionary<string, object>(p) { ["self"] = PetHubNames.S(p, "id") == selfId }).ToList();
        }

        /// <summary>自己的名字 / 待在哪變了：報給負責人（它再廣播名單）</summary>
        public void Report()
        {
            if (link == null) return;
            var info = host.HubInfo();
            link.Send(new Dictionary<string, object> { ["type"] = "state", ["name"] = info["name"], ["mode"] = info["mode"] });
        }

        public void Request(string op, string petId = null, string action = null, string value = null, Action<bool, string> reply = null)
        {
            reply = reply ?? ((ok, error) => { if (!ok && !string.IsNullOrEmpty(error)) host.HubNotice(error); });
            if (link == null) { reply(false, "正在換負責人，等一下再試"); return; }
            var rid = ++nextRid;
            waiting[rid] = reply;
            link.Send(new Dictionary<string, object> { ["type"] = "req", ["rid"] = rid, ["op"] = op, ["id"] = petId, ["action"] = action, ["value"] = value ?? "" });
        }
    }
}
