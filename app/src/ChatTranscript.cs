using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Claudia
{
    /// <summary>從 Claude Code 自己存的記錄（~/.claude/projects/）讀回聊天：歷史清單、某段對話的內容、丟到資源回收筒。
    /// 移植自 DeskShardling 的 ChatTranscript.cs</summary>
    static class ChatTranscript
    {
        static string ProjectsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

        // Claude Code 給工作階段取的標題（按工作階段編號）：不會再變，每個記錄只找一次
        static readonly Dictionary<string, string> Titles = new Dictionary<string, string>();

        /// <summary>聊天資料夾的工作階段，新的在前；標題用 Claude Code 取的，沒有就用第一句話</summary>
        public static List<(string id, string title, DateTime when)> List(string folder, int max = 60)
        {
            var result = new List<(string, string, DateTime)>();
            FileInfo[] files;
            try { files = new DirectoryInfo(DirectoryFor(folder)).GetFiles("*.jsonl"); }
            catch { return result; }
            foreach (var f in files.OrderByDescending(f => f.LastWriteTime).Take(max))
            {
                string id = Path.GetFileNameWithoutExtension(f.Name);
                string title;
                lock (Titles) Titles.TryGetValue(id, out title);
                title = title ?? Title(f.FullName, id);
                if (title != null) result.Add((id, title, f.LastWriteTime));
            }
            return result;
        }

        /// <summary>使用者改過的標題 &gt; Claude Code 第一輪後取的標題 &gt; 使用者第一句話（一行）；什麼都沒說過 = null</summary>
        static string Title(string file, string id)
        {
            string first = null, ai = null, custom = null;
            try
            {
                using (var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                {
                    string line;
                    for (int n = 0; n < 400 && custom == null && (line = reader.ReadLine()) != null; n++)
                    {
                        if (line.Contains("\"type\":\"custom-title\"")) custom = TitleIn(line, "customTitle");
                        else if (ai == null && line.Contains("\"type\":\"ai-title\"")) ai = TitleIn(line, "aiTitle");
                        else if (first == null && line.Contains("\"type\":\"user\""))
                            foreach (var (kind, text) in Parse(line))
                                if (kind == ChatKind.User) { first = text; break; }
                        if (ai != null && first != null) break;
                    }
                }
            }
            catch { }
            var given = custom ?? ai;
            if (given != null)
            {
                lock (Titles) Titles[id] = OneLine(given);
                return OneLine(given);
            }
            return first == null ? null : OneLine(first);
        }

        static string OneLine(string text)
        {
            var one = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return one.Length > 80 ? one.Substring(0, 79) + "…" : one;
        }

        static string TitleIn(string line, string name)
        {
            try { return Store.Json.DeserializeObject(line) is Dictionary<string, object> d && J.Str(d, name) is string s && s.Length > 0 ? s : null; }
            catch { return null; }
        }

        /// <summary>把一段對話的記錄（和它的子代理資料夾）丟到資源回收筒，不另外問</summary>
        public static void Delete(string folder, string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId) || sessionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || sessionId.Contains("..")) return;
            var dir = DirectoryFor(folder);
            var paths = new[] { Path.Combine(dir, sessionId + ".jsonl"), Path.Combine(dir, sessionId) }
                .Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            if (paths.Count == 0) return;
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = string.Join("\0", paths) + "\0",   // 封送時會再補最後一個 \0，湊成雙 \0 結尾
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
            };
            SHFileOperation(ref op);
        }

        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
            public int fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        /// <summary>Claude Code 放某個資料夾記錄的地方：路徑裡英數字以外的字元都換成 -</summary>
        static string DirectoryFor(string folder) =>
            Path.Combine(ProjectsRoot, new string(folder.Select(c => (c < 128 && char.IsLetterOrDigit(c)) ? c : '-').ToArray()));

        public static List<(ChatKind kind, string text)> Read(string folder, string sessionId)
        {
            var result = new List<(ChatKind, string)>();
            var file = Path.Combine(DirectoryFor(folder), sessionId + ".jsonl");
            if (!File.Exists(file)) return result;
            string[] lines;
            try { lines = File.ReadAllLines(file); } catch { return result; }
            foreach (var line in lines) result.AddRange(Parse(line));
            return result;
        }

        /// <summary>記錄裡的一行對聊天有用的部分：使用者打的字、Claude 的文字、它做的步驟</summary>
        static List<(ChatKind kind, string text)> Parse(string line)
        {
            var result = new List<(ChatKind, string)>();
            try
            {
                if (!(Store.Json.DeserializeObject(line) is Dictionary<string, object> e)) return result;
                var type = J.Str(e, "type");
                if (type != "user" && type != "assistant") return result;
                if (e.TryGetValue("isMeta", out var meta) && meta is bool m && m) return result;
                var msg = J.Obj(e, "message");
                if (msg == null || !msg.TryGetValue("content", out var c)) return result;
                var blocks = c as object[] ?? (c as System.Collections.ArrayList)?.ToArray();
                if (type == "user")
                {
                    // 使用者打的：字串或 text 區塊（工具結果是指令列的，不是使用者的）
                    string text = c is string s ? s
                        : blocks != null ? string.Join("\n", blocks.OfType<Dictionary<string, object>>().Where(b => J.Str(b, "type") == "text").Select(b => J.Str(b, "text")))
                        : "";
                    if (text.Length > 0 && !text.StartsWith("<")) result.Add((ChatKind.User, text));
                }
                else if (blocks != null)
                    foreach (var b in blocks.OfType<Dictionary<string, object>>())
                    {
                        var bt = J.Str(b, "type");
                        if (bt == "text" && J.Str(b, "text") is string text && text.Length > 0) result.Add((ChatKind.Assistant, text));
                        else if (bt == "tool_use" && ClaudeChat.StepLine(J.Str(b, "name") ?? "", J.Obj(b, "input")) is string step)
                            result.Add((ChatKind.Step, step));
                    }
            }
            catch { }
            return result;
        }
    }
}
