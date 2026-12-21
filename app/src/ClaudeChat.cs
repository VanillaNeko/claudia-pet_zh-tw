using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Claudia
{
    /// <summary>聊天視窗裡的一條：使用者說的、Claude 回的、它做的一步、權限請求、錯誤、提示</summary>
    sealed class ChatEntry
    {
        public int Id;
        public ChatKind Kind;
        public string Text = "";
        public bool Dirty = true;   // 上次畫完以後改過
        // 權限請求：回答給哪個請求、原本的工具輸入、答了什麼（null = 還沒答）
        public string RequestId;
        public object Input;
        public string Answer;
    }

    enum ChatKind { User, Assistant, Step, Permission, Error, Info }

    /// <summary>指令列 initialize 回的一個模型</summary>
    sealed class ChatModel
    {
        public string Value, Resolved, Name, Description;
        public bool Overflow;
        /// <summary>這個模型能設的 effort 等級（由低到高）；不能調 effort 的是空的</summary>
        public string[] Efforts = new string[0];
    }

    /// <summary>
    /// 和 Claude 聊天：底下跑 Claude Code 指令列（stream-json 模式，和 VS Code 擴充功能一樣的跑法），
    /// 讀使用者自己的設定、CLAUDE.md、記憶、技能、MCP，工作目錄是資料目錄下的 chat 資料夾。
    /// 移植自 DeskShardling 的 ClaudeChat.cs（作者同意），JSON 改用 .NET Framework 自帶的 JavaScriptSerializer。
    /// 程序只在用的時候活著：開聊天視窗時先啟動（拿 / 指令清單，第一句也回得快），閒 5 分鐘自己退，下一句再 --resume 接上。
    /// 輸出在背景執行緒讀，交回介面執行緒的 Pump 處理；每次啟動有編號，已經停掉的那次還沒說完的話丟掉
    /// </summary>
    sealed class ClaudeChat : IDisposable
    {
        const double IdleQuit = 300;            // 沒有回合在跑多少秒後讓指令列退出
        const double BackgroundQuit = 3600;     // 還有背景工作在跑時改等這麼久：指令列一退，背景的指令和 agent 也跟著斷（DeskShardling 13da93c）
        const string InitRequest = "cp-init";   // 我們的 initialize 請求：回覆裡有指令清單
        const string UsageRequest = "cp-usage"; // 我們的 get_usage 請求：方案的額度，不用送訊息
        const double UsageReask = 60;           // 至少隔多少秒才再問一次額度
        const string ModelRequest = "cp-model"; // 我們的 set_model 請求：回覆裡是換上的模型
        const string EffortRequest = "cp-effort";     // 我們的 apply_flag_settings 請求（只改這個工作階段，不寫設定檔）
        const string SettingsRequest = "cp-settings"; // 我們的 get_settings 請求：applied 裡是實際在用的模型和 effort
        /// <summary>指令列認得的 effort 等級；apply_flag_settings 給不認得的也回成功（只是不理），所以先自己擋</summary>
        static readonly string[] EffortLevels = { "low", "medium", "high", "xhigh", "max" };

        public static string Folder => Path.Combine(Store.Data, "chat");
        /// <summary>選的模型存在這裡：所有桌寵共用（同時只有一隻在聊，不會互相蓋掉）</summary>
        static string ModelFile => Path.Combine(Store.Data, "chat.json");

        readonly Action wake;
        readonly ConcurrentQueue<(int run, string line)> lines = new ConcurrentQueue<(int, string)>();   // line == null：那次的程序結束了
        Process process;
        StreamWriter stdin;
        int run;                                // 目前程序的編號（只在介面執行緒用）
        readonly StringBuilder stderr = new StringBuilder();
        double quietSince = double.NegativeInfinity;
        bool backgroundWork;                    // 回合結束後還在跑的背景指令或 agent
        bool cliTurn;                           // 有回合在跑，包括指令列被背景工作叫醒、自己開始的那種（不算在 turns 裡）
        ChatEntry streaming;                    // 正在串流進來的回覆
        int nextId;
        int turns;                              // 送出了、回合還沒結束的訊息數
        Process login;
        volatile bool loginEnded;

        public List<ChatEntry> Entries { get; } = new List<ChatEntry>();
        public string SessionId { get; private set; }
        public bool Busy => turns > 0;
        /// <summary>有回合在跑，或有背景工作還沒完：這時讓指令列退出，背景的指令和 agent 會一起斷</summary>
        public bool Working => Busy || backgroundWork || cliTurn;
        public bool Waiting => Entries.Exists(e => e.Kind == ChatKind.Permission && e.Answer == null);
        /// <summary>指令列的 / 指令（含技能）：名字、說明、參數提示</summary>
        public List<(string name, string description, string hint)> Commands { get; } = new List<(string, string, string)>();
        public bool Changed, SessionChanged, CommandsChanged;
        /// <summary>指令列上次報的方案額度（額度變了它會報）；報之前是 null</summary>
        public ChatLimits Limits { get; private set; }
        /// <summary>這段對話佔了模型上下文多少 token（以上一次回覆為準）；0 = 不知道</summary>
        public long ContextUsed { get; private set; }
        public long ContextWindow { get; private set; }
        /// <summary>額度或上下文用量變了：要推給視窗</summary>
        public bool UsageChanged;
        /// <summary>指令列猜的下一句（一輪結束後給，對話剛開始的幾輪不給）；"" = 沒有</summary>
        public string Suggestion { get; private set; } = "";
        public bool SuggestionChanged;
        double usageAskedAt = double.NegativeInfinity;

        /// <summary>指令列能用的模型（initialize 回的）：value 是給 --model / set_model 的名字，overflow = 收在「其他版本」的舊模型</summary>
        public List<ChatModel> Models { get; } = new List<ChatModel>();
        /// <summary>
        /// 使用者選的模型（Models 的 value）；null = 不指定，跟著 Claude Code 自己的設定（settings.json 的 model、環境變數）。
        /// 指令列的 set_model "default" 是帳號預設、不是設定檔的，所以「跟著設定」要不帶 --model 重新啟動
        /// </summary>
        public string Model { get; private set; }
        /// <summary>實際在用的模型 id（init、回覆、set_model 報的）；還不知道 = null</summary>
        public string ActiveModel { get; private set; }
        public bool ModelsChanged;
        string modelAsked;                       // set_model 送出去還沒回的那個（出錯時退回 Model）
        string modelBefore;
        bool restartWhenIdle;                    // 換回「跟著設定」：這一輪結束、沒人在等時讓指令列退出，下一句不帶 --model 接上
        /// <summary>
        /// 使用者選的 effort（low … max）；null = 跟著 Claude Code 設定（settings.json 的 effortLevel、模型的預設）。
        /// 在跑時用 apply_flag_settings 換、給 null 就拿掉這一層，回到設定的
        /// </summary>
        public string Effort { get; private set; }
        /// <summary>實際在用的 effort（get_settings 報的；模型不支援選的那級時指令列會往下調）；還不知道 = null</summary>
        public string ActiveEffort { get; private set; }

        public ClaudeChat(Action wake, string sessionId)
        {
            this.wake = wake;
            SessionId = sessionId;
            try
            {
                var saved = Store.ReadJson(ModelFile);
                Model = J.Str(saved, "model");
                Effort = J.Str(saved, "effort");
            }
            catch { }
            if (string.IsNullOrWhiteSpace(Model)) Model = null;
            if (Array.IndexOf(EffortLevels, Effort) < 0) Effort = null;
        }

        /// <summary>換 effort：指令列在跑就當場換（下一次呼叫模型起生效），沒在跑就下次啟動時帶 --effort。null / "" = 跟著設定</summary>
        public void SetEffort(string effort)
        {
            if (string.IsNullOrWhiteSpace(effort)) effort = null;
            if (effort != null && Array.IndexOf(EffortLevels, effort) < 0) return;
            if (effort == Effort) return;
            Effort = effort;
            SaveModel();
            ModelsChanged = true;
            if (process == null) { ActiveEffort = null; return; }
            Write(new Dictionary<string, object>
            {
                ["type"] = "control_request",
                ["request_id"] = EffortRequest,
                ["request"] = new Dictionary<string, object>
                {
                    ["subtype"] = "apply_flag_settings",
                    ["settings"] = new Dictionary<string, object> { ["effortLevel"] = effort },
                },
            });
            AskSettings();
        }

        /// <summary>問指令列現在實際用的模型和 effort（換了之後、剛啟動時）</summary>
        void AskSettings() => Write(new Dictionary<string, object>
        {
            ["type"] = "control_request",
            ["request_id"] = SettingsRequest,
            ["request"] = new Dictionary<string, object> { ["subtype"] = "get_settings" },
        });

        /// <summary>目前這個模型能設的 effort 等級：選了的就看它，跟著設定就看實際在用的那個；不知道是哪個 = 空的</summary>
        public string[] Efforts
        {
            get
            {
                var m = Model != null ? Models.Find(x => x.Value == Model)
                    : ActiveModel != null ? Models.Find(x => x.Value != "default" && x.Resolved == ActiveModel) ?? Models.Find(x => x.Resolved == ActiveModel)
                    : null;
                return m?.Efforts ?? new string[0];
            }
        }

        /// <summary>
        /// 換模型：指令列在跑就用 set_model 當場換（這一輪還在跑的話從下一輪起），沒在跑就下次啟動時帶 --model。
        /// model 是 null / "" = 跟著 Claude Code 設定
        /// </summary>
        public void SetModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) model = null;
            if (model == Model) return;
            var before = Model;
            Model = model;
            SaveModel();
            ModelsChanged = true;
            if (model == null)
            {
                restartWhenIdle = process != null;
                ActiveModel = null; ActiveEffort = null;   // 重新啟動後才知道設定給的是哪個
                Add(ChatKind.Info, "改回跟著 Claude Code 的設定" + (restartWhenIdle ? "：下一句起生效" : ""));
                return;
            }
            restartWhenIdle = false;
            if (process == null) { Add(ChatKind.Info, "改用 " + ModelName(model)); return; }
            modelAsked = model; modelBefore = before;
            Write(new Dictionary<string, object>
            {
                ["type"] = "control_request",
                ["request_id"] = ModelRequest,
                ["request"] = new Dictionary<string, object> { ["subtype"] = "set_model", ["model"] = model },
            });
        }

        void SaveModel()
        {
            try { Store.WriteJson(ModelFile, new Dictionary<string, object> { ["model"] = Model, ["effort"] = Effort }); }
            catch (Exception e) { Store.Log("聊天：儲存模型選擇失敗: " + e.Message); }
        }

        /// <summary>選單上的名字：Models 裡有就用它的，不然原樣</summary>
        public string ModelName(string value)
        {
            if (value == "default") return "帳號預設";
            var m = Models.Find(x => x.Value == value) ?? Models.Find(x => x.Resolved == value && x.Value != "default");
            return m?.Name ?? value;
        }

        void Active(string model)
        {
            if (string.IsNullOrEmpty(model) || model == ActiveModel) return;
            ActiveModel = model;
            ModelsChanged = true;
        }

        // ---------------- 找指令列 ----------------
        static string cliPath; static bool cliSearched;
        /// <summary>claude.exe（原生安裝，PATH 或 %USERPROFILE%\.local\bin）或 npm 裝的 claude.cmd；找不到 = null</summary>
        public static string CliPath
        {
            get
            {
                if (cliSearched && cliPath != null && File.Exists(cliPath)) return cliPath;
                cliSearched = true;
                cliPath = FindCli();
                return cliPath;
            }
        }
        static string FindCli()
        {
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries).ToList();
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            dirs.Add(Path.Combine(home, ".local", "bin"));
            dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
            foreach (var name in new[] { "claude.exe", "claude.cmd" })
                foreach (var dir in dirs)
                {
                    try { var p = Path.Combine(dir.Trim('"'), name); if (File.Exists(p)) return p; } catch { }
                }
            return null;
        }

        /// <summary>還沒送訊息就先啟動（拿 / 指令清單和額度）；已經在跑就重問一次額度。t：秒</summary>
        public void Warm(double t)
        {
            if (process != null) { RefreshUsage(t); return; }
            if (Start()) usageAskedAt = t;
        }

        /// <summary>
        /// 問正在跑的指令列方案額度，最多一分鐘一次。是查詢不是呼叫模型：不花額度，別處用掉的也算得到。
        /// 不值得為它啟動指令列，所以只在它在跑時問
        /// </summary>
        public void RefreshUsage(double t)
        {
            if (process == null || t - usageAskedAt < UsageReask) return;
            usageAskedAt = t;
            AskUsage();
        }

        void AskUsage() => Write(new Dictionary<string, object>
        {
            ["type"] = "control_request",
            ["request_id"] = UsageRequest,
            ["request"] = new Dictionary<string, object> { ["subtype"] = "get_usage" },
        });

        void Suggest(string text)
        {
            text = (text ?? "").Trim();
            if (text == Suggestion) return;
            Suggestion = text;
            SuggestionChanged = true;
        }

        /// <summary>送一句話；指令列沒在跑就先啟動（或接上這個工作階段）</summary>
        public void Send(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return;
            if (text.Equals("/login", StringComparison.OrdinalIgnoreCase))
            {
                // 列印模式沒有 /login（那是終端機裡的互動登入）：改跑指令列自己的 claude auth login
                Add(ChatKind.User, text);
                Login();
                return;
            }
            if (process == null && !Start()) return;
            Add(ChatKind.User, text);
            Suggest("");
            Write(new Dictionary<string, object>
            {
                ["type"] = "user",
                ["message"] = new Dictionary<string, object> { ["role"] = "user", ["content"] = text },
            });
            turns++;
            Changed = true;
        }

        void Login()
        {
            if (login != null) { Add(ChatKind.Info, "已經在登入了：在跳出來的視窗裡完成。"); return; }
            var cli = CliPath;
            if (cli == null) { Add(ChatKind.Error, "找不到 Claude Code 指令列（claude）。"); return; }
            var psi = Launch(cli, "auth login");
            psi.UseShellExecute = false; psi.CreateNoWindow = false;
            try
            {
                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                p.Exited += (_, __) => { loginEnded = true; wake(); };
                p.Start();
                login = p;
                Add(ChatKind.Info, "登入中：照跳出來的視窗裡的步驟做。");
            }
            catch (Exception e) { Add(ChatKind.Error, "沒能開始登入：" + e.Message); }
        }

        void LoginEnded()
        {
            loginEnded = false;
            var p = login;
            if (p == null) return;
            login = null;
            int code;
            try { code = p.ExitCode; } catch { code = -1; }
            p.Dispose();
            if (code == 0)
            {
                if (!Busy) Stop();   // 下一句重新啟動，帶上新的登入
                Add(ChatKind.Info, "登入好了。");
            }
            else Add(ChatKind.Error, "登入沒完成。再打 /login 重試。");
        }

        /// <summary>停掉正在跑的回合（和終端機裡按 Esc 一樣）</summary>
        public void Interrupt()
        {
            if (process == null || !Busy) return;
            Write(new Dictionary<string, object>
            {
                ["type"] = "control_request",
                ["request_id"] = Guid.NewGuid().ToString("N"),
                ["request"] = new Dictionary<string, object> { ["subtype"] = "interrupt" },
            });
        }

        /// <summary>回答視窗裡的權限請求</summary>
        public void Answer(int entryId, bool allow)
        {
            var e = Entries.Find(x => x.Id == entryId);
            if (e == null || e.Kind != ChatKind.Permission || e.Answer != null || e.RequestId == null || process == null) return;
            e.Answer = allow ? "已允許" : "已拒絕";
            e.Dirty = Changed = true;
            var response = allow
                ? new Dictionary<string, object> { ["behavior"] = "allow", ["updatedInput"] = e.Input ?? new Dictionary<string, object>() }
                : new Dictionary<string, object> { ["behavior"] = "deny", ["message"] = "The user declined this action." };
            Write(new Dictionary<string, object>
            {
                ["type"] = "control_response",
                ["response"] = new Dictionary<string, object> { ["subtype"] = "success", ["request_id"] = e.RequestId, ["response"] = response },
            });
        }

        /// <summary>忘掉這段對話：下一句開新的工作階段</summary>
        public void NewChat() => Reset(null);

        /// <summary>從歷史裡換到之前的對話：顯示它的內容，下一句接著它說</summary>
        public void Open(string sessionId)
        {
            if (sessionId == SessionId && Entries.Count > 0) return;
            Reset(sessionId);
            LoadTranscript();
        }

        void Reset(string sessionId)
        {
            Stop();
            Entries.Clear();
            ContextUsed = 0;
            UsageChanged = true;
            Suggest("");
            SessionId = sessionId;
            SessionChanged = Changed = true;
        }

        /// <summary>還沒顯示過的話，從 Claude Code 存的記錄讀回這個工作階段的對話</summary>
        public void LoadTranscript()
        {
            if (Entries.Count > 0 || SessionId == null) return;
            foreach (var (kind, text) in ChatTranscript.Read(Folder, SessionId)) Add(kind, text);
            if (Entries.Count > 0) Add(ChatKind.Info, "以上是之前的對話，接著說就會接下去。");
            Changed = true;
        }

        /// <summary>介面執行緒：處理指令列寫出來的東西，閒夠久了讓它退出。t：秒</summary>
        public void Pump(double t)
        {
            if (loginEnded) LoginEnded();
            while (lines.TryDequeue(out var item))
            {
                if (item.run != run) continue;   // 已經停掉的那次
                if (item.line == null) { Ended(); continue; }
                try { Handle(item.line); } catch (Exception e) { Store.Log("聊天：處理輸出出錯: " + e.Message); }
            }
            if (restartWhenIdle && process != null && !Working && !Waiting) Stop();
            if (Busy || Waiting || double.IsPositiveInfinity(quietSince)) quietSince = t;
            else if (process != null && t - quietSince > (backgroundWork || cliTurn ? BackgroundQuit : IdleQuit)) Stop();
        }

        /// <summary>程式路徑和參數：.cmd 要經 cmd.exe 跑</summary>
        static ProcessStartInfo Launch(string cli, string args) =>
            cli.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /s /c \"\"{cli}\" {args}\"")
                : new ProcessStartInfo(cli, args);

        bool Start()
        {
            var cli = CliPath;
            if (cli == null) { Add(ChatKind.Error, "找不到 Claude Code 指令列（claude）。先安裝 Claude Code，或確認 claude 在 PATH 上。"); return false; }
            Directory.CreateDirectory(Folder);
            var args = new List<string>
            {
                "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                "--include-partial-messages", "--setting-sources", "user,project,local",
                "--permission-prompt-tool", "stdio",
                "--permission-mode", "auto",              // 和 VS Code 一樣：auto 模式放不過的才來問
                "--prompt-suggestions",                   // 每輪結束後給一句建議的下一句
                "--disallowedTools", "AskUserQuestion",   // 還沒有回答問題的介面：讓 Claude 用文字問
            };
            if (SessionId != null) { args.Add("--resume"); args.Add(SessionId); }
            if (Model != null) { args.Add("--model"); args.Add(Model); }
            if (Effort != null) { args.Add("--effort"); args.Add(Effort); }
            restartWhenIdle = false;
            var psi = Launch(cli, string.Join(" ", args.Select(a => a.IndexOf(' ') >= 0 ? "\"" + a + "\"" : a)));
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = psi.StandardErrorEncoding = new UTF8Encoding(false);
            psi.WorkingDirectory = Folder;
            // 告訴 claudia 外掛這是桌寵自己的聊天：不寫「回到 Claude 看結果」的通知，不然每回答一輪系統匣就跳一次（2026-12-12 review）
            psi.EnvironmentVariables["CLAUDIA_CHAT"] = "1";
            try
            {
                var p = Process.Start(psi) ?? throw new InvalidOperationException("no process");
                // .NET Framework 的標準輸入照系統代碼頁（繁中是 950）編碼：自己包一層 UTF-8，中文才不會變亂碼
                stdin = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                process = p;
                int r = ++run;
                lock (stderr) stderr.Clear();
                quietSince = double.PositiveInfinity;   // 從第一次 Pump 開始算閒置
                backgroundWork = cliTurn = false;
                new Thread(() => ReadOut(p, r)) { IsBackground = true, Name = "chat stdout" }.Start();
                new Thread(() => ReadErr(p)) { IsBackground = true, Name = "chat stderr" }.Start();
                Write(new Dictionary<string, object>
                {
                    ["type"] = "control_request",
                    ["request_id"] = InitRequest,
                    ["request"] = new Dictionary<string, object> { ["subtype"] = "initialize" },
                });
                AskUsage();
                AskSettings();
                return true;
            }
            catch (Exception e)
            {
                Add(ChatKind.Error, "沒能啟動 Claude Code：" + e.Message);
                return false;
            }
        }

        void ReadOut(Process p, int r)
        {
            try
            {
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null) { lines.Enqueue((r, line)); wake(); }
            }
            catch { }
            lines.Enqueue((r, null));
            wake();
        }

        void ReadErr(Process p)
        {
            try
            {
                string line;
                while ((line = p.StandardError.ReadLine()) != null)
                    lock (stderr)
                    {
                        stderr.AppendLine(line);
                        if (stderr.Length > 4000) stderr.Remove(0, stderr.Length - 4000);
                    }
            }
            catch { }
        }

        void Write(Dictionary<string, object> message)
        {
            if (process == null || stdin == null) return;
            try { stdin.WriteLine(Store.Json.Serialize(message)); } catch (Exception e) { Store.Log("聊天：寫入指令列出錯: " + e.Message); }
        }

        /// <summary>程序自己結束了：回合還在跑的話多半是出錯</summary>
        void Ended()
        {
            if (process == null) return;
            bool unexpected = Busy;
            try { process.Dispose(); } catch { }
            process = null; stdin = null;
            run++;
            Settle();
            if (unexpected)
            {
                string err;
                lock (stderr) err = stderr.ToString().Trim();
                Add(ChatKind.Error, err.Length > 0 ? "Claude Code 停了：" + err : "Claude Code 停了。");
            }
        }

        /// <summary>沒有回合在跑了：沒回答的權限請求作廢</summary>
        void Settle()
        {
            turns = 0;
            streaming = null;
            CancelWaiting();
            Changed = true;
        }

        void CancelWaiting(string requestId = null)
        {
            foreach (var e in Entries)
                if (e.Kind == ChatKind.Permission && e.Answer == null && (requestId == null || e.RequestId == requestId))
                {
                    e.Answer = "已取消";
                    e.Dirty = Changed = true;
                }
        }

        /// <summary>讓指令列退出，不卡介面執行緒：閒著的關掉標準輸入就會退，還在工作的（或幾秒內沒退的）連子程序一起砍</summary>
        void Stop(bool wait = false)
        {
            var p = process;
            if (p == null) return;
            bool busy = Busy;
            process = null;
            var input = stdin; stdin = null;
            run++;
            try { input?.Close(); } catch { }
            void Finish()
            {
                try { if (busy || !p.WaitForExit(3000)) KillTree(p.Id); }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            if (wait) Finish(); else Task.Run(Finish);
            Settle();
        }

        /// <summary>.NET Framework 沒有 Kill(entireProcessTree)：用 taskkill /T 連它跑的指令一起結束</summary>
        static void KillTree(int pid)
        {
            try
            {
                using (var k = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), $"/T /F /PID {pid}")
                       { UseShellExecute = false, CreateNoWindow = true }))
                    k?.WaitForExit(5000);
            }
            catch { }
        }

        void Handle(string line)
        {
            if (!(Store.Json.DeserializeObject(line) is Dictionary<string, object> e)) return;
            switch (J.Str(e, "type"))
            {
                case "system":
                    if (J.Str(e, "subtype") == "background_tasks_changed" && J.Arr(e, "tasks") is object[] tasks)
                    {
                        backgroundWork = tasks.Length > 0;   // 每次有背景工作開始或結束都送一次，列的是還在跑的全部
                        quietSince = double.PositiveInfinity;
                        break;
                    }
                    if (J.Str(e, "subtype") != "init") break;
                    if (J.Str(e, "session_id") is string id && id != SessionId)
                    {
                        SessionId = id;
                        SessionChanged = true;
                    }
                    Active(J.Str(e, "model"));
                    cliTurn = true;                       // 每一輪開始時都送一次 init
                    quietSince = double.PositiveInfinity;   // 閒置重新算
                    break;

                case "stream_event":
                {
                    if (e.TryGetValue("parent_tool_use_id", out var sp) && sp != null) break;   // 子代理的串流文字不是對你說的，也不能接進主回答裡
                    var ev = J.Obj(e, "event");
                    var d = J.Obj(ev, "delta");
                    if (J.Str(ev, "type") == "content_block_delta" && J.Str(d, "type") == "text_delta" && J.Str(d, "text") is string chunk)
                    {
                        if (streaming == null) streaming = Add(ChatKind.Assistant, "");
                        streaming.Text += chunk;
                        streaming.Dirty = Changed = true;
                    }
                    break;
                }

                case "assistant":
                {
                    var message = J.Obj(e, "message");
                    var use = J.Obj(message, "usage");
                    var sub = e.TryGetValue("parent_tool_use_id", out var parent) && parent != null;
                    if (!sub)   // 子代理的不算
                    {
                        if (J.Str(message, "model") is string replied && replied.StartsWith("claude", StringComparison.Ordinal)) Active(replied);
                        if (use != null)
                        {
                            long used = J.Long(use, "input_tokens") + J.Long(use, "cache_creation_input_tokens") + J.Long(use, "cache_read_input_tokens");
                            if (used > 0 && used != ContextUsed) { ContextUsed = used; UsageChanged = true; }
                        }
                    }
                    var content = J.Arr(message, "content");
                    if (content == null) break;
                    foreach (var b in content.OfType<Dictionary<string, object>>())
                    {
                        switch (J.Str(b, "type"))
                        {
                            case "text":
                                // 子代理說的話（它的進度、交回來的報告）不當成 Claude 回你的：歷史紀錄裡也看不到這些（2026-12-12 review）
                                if (sub) break;
                                // 整段文字（和串流的一樣）：以它為準，這一條就結束了
                                var entry = streaming ?? Add(ChatKind.Assistant, "");
                                entry.Text = J.Str(b, "text") ?? entry.Text;
                                entry.Dirty = Changed = true;
                                streaming = null;
                                break;
                            case "tool_use":
                                if (!sub) streaming = null;   // 子代理用工具不打斷主回答正在串流的那一段
                                var step = StepLine(J.Str(b, "name") ?? "", J.Obj(b, "input"));
                                if (step != null) Add(ChatKind.Step, step);
                                break;
                        }
                    }
                    break;
                }

                case "control_request":
                {
                    var req = J.Obj(e, "request");
                    var requestId = J.Str(e, "request_id");
                    if (req == null || requestId == null) break;
                    if (J.Str(req, "subtype") == "can_use_tool")
                    {
                        string tool = J.Str(req, "display_name") ?? J.Str(req, "tool_name") ?? "工具";
                        var input = J.Obj(req, "input");
                        string what = J.Str(req, "description") ?? StepLine(J.Str(req, "tool_name") ?? "", input) ?? "";
                        string detail = J.Str(input, "command") ?? "";
                        var p = Add(ChatKind.Permission, $"{tool}\n{what}\n{detail}".TrimEnd());
                        p.RequestId = requestId;
                        p.Input = input;
                    }
                    else Write(new Dictionary<string, object>
                    {
                        ["type"] = "control_response",
                        ["response"] = new Dictionary<string, object> { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = new Dictionary<string, object>() },
                    });
                    break;
                }

                case "control_cancel_request":   // 指令列收回了問題（例如被中斷）
                    if (J.Str(e, "request_id") is string cancelled) CancelWaiting(cancelled);
                    break;

                case "control_response":
                {
                    var resp = J.Obj(e, "response");
                    if (J.Str(resp, "request_id") == UsageRequest)
                    {
                        var limits = J.Obj(J.Obj(resp, "response"), "rate_limits");
                        if (limits != null) { Limits = ChatLimits.FromUsage(limits, Limits); UsageChanged = true; }
                        break;
                    }
                    if (J.Str(resp, "request_id") == ModelRequest)
                    {
                        if (J.Str(resp, "subtype") == "success")
                        {
                            Active(J.Str(J.Obj(resp, "response"), "model"));
                            AskSettings();   // 新模型不支援原本的 effort 時，指令列會往下調
                            if (modelAsked != null) Add(ChatKind.Info, "改用 " + ModelName(modelAsked) + (Busy ? "：下一輪起生效" : ""));
                        }
                        else if (modelAsked != null && modelAsked == Model)
                        {
                            Add(ChatKind.Error, "沒能換成 " + ModelName(modelAsked) + "：" + (J.Str(resp, "error") ?? "指令列不接受"));
                            Model = modelBefore;
                            SaveModel();
                            ModelsChanged = true;
                        }
                        modelAsked = null;
                        break;
                    }
                    if (J.Str(resp, "request_id") == SettingsRequest)
                    {
                        var applied = J.Obj(J.Obj(resp, "response"), "applied");
                        if (applied == null) break;
                        Active(J.Str(applied, "model"));
                        var effort = J.Str(applied, "effort");
                        if (effort != ActiveEffort) { ActiveEffort = effort; ModelsChanged = true; }
                        break;
                    }
                    if (J.Str(resp, "request_id") == EffortRequest)
                    {
                        if (J.Str(resp, "subtype") != "success")
                            Add(ChatKind.Error, "沒能換 effort：" + (J.Str(resp, "error") ?? "指令列不接受"));
                        break;
                    }
                    if (J.Str(resp, "request_id") != InitRequest) break;
                    var init = J.Obj(resp, "response");
                    var models = J.Arr(init, "models");
                    if (models != null)
                    {
                        Models.Clear();
                        foreach (var m in models.OfType<Dictionary<string, object>>())
                            if (J.Str(m, "value") is string value && value.Length > 0)
                                Models.Add(new ChatModel
                                {
                                    Value = value,
                                    Resolved = J.Str(m, "resolvedModel") ?? value,
                                    Name = J.Str(m, "displayName") ?? value,
                                    Description = J.Str(m, "description") ?? "",
                                    Overflow = m.TryGetValue("overflow", out var o) && o is bool ob && ob,
                                    Efforts = m.TryGetValue("supportsEffort", out var se) && se is bool sb && sb
                                        ? (J.Arr(m, "supportedEffortLevels") ?? new object[0]).OfType<string>().Where(l => Array.IndexOf(EffortLevels, l) >= 0).ToArray()
                                        : new string[0],
                                });
                        ModelsChanged = true;
                    }
                    var cmds = J.Arr(init, "commands");
                    if (cmds == null) break;
                    Commands.Clear();
                    foreach (var c in cmds.OfType<Dictionary<string, object>>())
                        if (J.Str(c, "name") is string name && name.Length > 0)
                            Commands.Add((name, J.Str(c, "description") ?? "", J.Str(c, "argumentHint") ?? ""));
                    if (!Commands.Exists(c => c.name == "login"))   // 列印模式不列它；Send 自己跑
                        Commands.Add(("login", "登入 Anthropic 帳號（在另一個視窗）", ""));
                    CommandsChanged = true;
                    break;
                }

                case "prompt_suggestion":
                    if (turns == 0) Suggest(J.Str(e, "suggestion"));   // 新訊息送出後才到的已經過時
                    break;

                case "rate_limit_event":
                {
                    var info = J.Obj(e, "rate_limit_info");
                    if (info != null) { Limits = ChatLimits.From(info, Limits); UsageChanged = true; }
                    break;
                }

                case "result":
                {
                    var models = J.Obj(e, "modelUsage");
                    if (models != null)
                        foreach (var model in models.Values.OfType<Dictionary<string, object>>())
                        {
                            long window = J.Long(model, "contextWindow");
                            if (window > 0 && window != ContextWindow) { ContextWindow = window; UsageChanged = true; }
                        }
                }
                    cliTurn = false;
                    quietSince = double.PositiveInfinity;
                    turns = Math.Max(0, turns - 1);
                    streaming = null;
                    if (turns == 0) CancelWaiting();   // 沒有東西在跑了，問題沒人回答
                    if (e.TryGetValue("is_error", out var isErr) && isErr is bool err && err)
                        Add(ChatKind.Error, J.Str(e, "result") ?? J.Str(e, "subtype") ?? "這一輪出錯結束了。");
                    Changed = true;
                    break;
            }
        }

        /// <summary>工具呼叫說成一句短話（和外掛 register.ts 給氣泡的說法一致）；不值得說的傳回 null</summary>
        internal static string StepLine(string tool, Dictionary<string, object> input)
        {
            string Arg(string name) { var s = J.Str(input, name)?.Trim(); return string.IsNullOrEmpty(s) ? null : s; }
            string File() { var p = Arg("file_path") ?? Arg("notebook_path"); try { return p == null ? null : Path.GetFileName(p); } catch { return p; } }
            switch (tool)
            {
                case "TodoWrite": case "ToolSearch": case "AskUserQuestion": return null;
                case "Bash": case "PowerShell":
                    return Arg("description") ?? Arg("command")?.Split('\n')[0];
                case "Read": return "讀 " + File();
                case "Edit": case "NotebookEdit": return "改 " + File();
                case "Write": return "寫 " + File();
                case "Grep": return Arg("pattern") is string pat ? $"搜尋「{pat}」" : "搜尋檔案內容";
                case "Glob": return "找 " + Arg("pattern");
                case "WebSearch": return Arg("query") is string q ? $"查「{q}」" : "上網查資料";
                case "WebFetch": return Uri.TryCreate(Arg("url"), UriKind.Absolute, out var u) ? "看 " + u.Host : "看網頁";
                case "Agent": case "Task": return "派 " + string.Join("：", new[] { Arg("subagent_type"), Arg("description") }.Where(s => s != null));
                case "Skill": return "用技能 " + Arg("skill");
            }
            if (tool.StartsWith("mcp__", StringComparison.Ordinal))
                return string.Join(": ", tool.Split(new[] { "__" }, StringSplitOptions.None).Skip(1));
            return tool;
        }

        ChatEntry Add(ChatKind kind, string text)
        {
            var e = new ChatEntry { Id = ++nextId, Kind = kind, Text = text };
            Entries.Add(e);
            Changed = true;
            return e;
        }

        /// <summary>不聊了：指令列在背景退出</summary>
        public void Close()
        {
            Stop();
            try { login?.Dispose(); } catch { }
        }

        /// <summary>程式要結束了：現在就讓指令列退出，別留在背景</summary>
        public void Dispose()
        {
            Stop(wait: true);
            try { login?.Dispose(); } catch { }
        }
    }

    /// <summary>JavaScriptSerializer 解出來的 Dictionary / object[] 取值小工具</summary>
    static class J
    {
        public static string Str(Dictionary<string, object> d, string name) =>
            d != null && d.TryGetValue(name, out var v) ? v as string : null;
        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string name) =>
            d != null && d.TryGetValue(name, out var v) ? v as Dictionary<string, object> : null;
        /// <summary>數字（JavaScriptSerializer 給 int / long / decimal / double）；不是數字 = null</summary>
        public static double? Num(Dictionary<string, object> d, string name)
        {
            if (d == null || !d.TryGetValue(name, out var v) || v == null || v is string || v is bool) return null;
            try { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return null; }
        }
        public static long Long(Dictionary<string, object> d, string name) =>
            Num(d, name) is double n ? (long)n : 0;
        public static object[] Arr(Dictionary<string, object> d, string name) =>
            d != null && d.TryGetValue(name, out var v) ? v as object[] ?? (v as System.Collections.ArrayList)?.ToArray() : null;
    }
}
