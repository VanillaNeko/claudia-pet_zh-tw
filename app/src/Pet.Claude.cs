using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 接入 Claude（設定頁「接入 Claude」） ----------------
        // Claude Code 外掛：把安裝目錄裡的 plugin 資料夾加進 ~/.claude/settings.json 的 env.CLAUDE_CODE_PLUGIN_DIRS
        // （多個目錄用分號隔開，別人的照留）。Claudia 自己改配置，不跑任何指令碼；改之前先備份（<檔案>.bak-claudia-<時間>）。
        // 新開的 Code 工作階段生效：傳工作狀態和額度，工作階段開始時叫她出來。
        // 桌面端 MCP（claude_desktop_config.json 的 mcpServers 裡的 claudia-pet → claudia-pet.exe --mcp）2026-12-21 拿掉了：
        // 以前接入過的，啟動時撤掉（RemoveMcp）。0.1.0 叫 Claudia：裝在 Programs\Claudia、MCP 配置項叫 claudia，一起清掉
        static string PluginDir => Path.Combine(Store.Install, "plugin");
        static string OldPluginDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Claudia", "plugin");
        const string OldMcpKey = "claudia";
        static string ClaudeSettings => Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is string d && d != "" ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), "settings.json");

        /// <summary>桌面端的配置檔案：商店版在 %LOCALAPPDATA%\Claude-Data\claude_*（或 Packages\Claude_*\LocalCache）下，安裝版在 %APPDATA%\Claude。
        /// 已經有的裡面挑最近改過的；都沒有就按商店版的位置新建</summary>
        static string DesktopConfig
        {
            get
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var found = new List<string>();
                void Add(string dir, string pattern, string sub) { try { if (Directory.Exists(dir)) foreach (var x in Directory.GetDirectories(dir, pattern)) found.Add(Path.Combine(x, sub, "claude_desktop_config.json")); } catch { } }
                Add(Path.Combine(local, "Claude-Data"), "claude_*", "");
                Add(Path.Combine(local, "Packages"), "Claude_*", Path.Combine("LocalCache", "Roaming", "Claude"));
                found.Add(Path.Combine(roaming, "Claude", "claude_desktop_config.json"));
                var existing = found.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if (existing != null) return existing;
                return found.FirstOrDefault(f => Directory.Exists(Path.GetDirectoryName(f))) ?? found.Last();
            }
        }

        static List<string> PluginDirs(Dictionary<string, object> settings) =>
            settings != null && settings.TryGetValue("env", out var e) && e is Dictionary<string, object> env && env.TryGetValue("CLAUDE_CODE_PLUGIN_DIRS", out var v) && v is string s
                ? s.Split(';').Where(x => x.Trim() != "").ToList() : new List<string>();
        static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(Environment.ExpandEnvironmentVariables(a)).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }
        static bool PluginInstalled() => PluginDirs(Store.ReadJson(ClaudeSettings)).Any(d => SamePath(d, PluginDir));
        static bool McpInstalled()
        {
            var cfg = Store.ReadJson(DesktopConfig);
            return cfg != null && cfg.TryGetValue("mcpServers", out var m) && m is Dictionary<string, object> servers
                && (servers.ContainsKey(Store.AppName) || servers.ContainsKey(OldMcpKey));
        }

        static string SeenText()
        {
            try
            {
                var f = Path.Combine(Store.State, "seen-plugin");
                if (!File.Exists(f) || !double.TryParse(File.ReadAllText(f).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ts)) return "還沒收到過訊息：新開一個 Code 工作階段、讓她乾點活試試";
                var ago = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ts;
                return "上次收到訊息：" + (ago < 60 ? "剛剛" : ago < 3600 ? $"{(int)(ago / 60)} 分鐘前" : ago < 86400 ? $"{(int)(ago / 3600)} 小時前" : $"{(int)(ago / 86400)} 天前");
            }
            catch { return null; }
        }

        List<Dictionary<string, object>> ClaudeIntegrations()
        {
            var plugin = PluginInstalled();
            return new List<Dictionary<string, object>>
            {
                new Dictionary<string, object> { ["id"] = "plugin", ["label"] = "Claude Code 外掛", ["installed"] = plugin,
                    ["note"] = "Code 工作階段的工作狀態和額度；工作階段開始時叫她出來。新開的工作階段生效",
                    ["detail"] = plugin ? SeenText() : null },
            };
        }

        void ClaudeIntegrate(string target, bool install)
        {
            string message;
            try
            {
                if (target == "plugin") message = SetPlugin(install);
                else return;
            }
            catch (Exception e) { message = "沒有完成：" + e.Message; Store.Log($"接入 {target} 失敗: {e}"); }
            Store.Log($"接入 {target} {(install ? "install" : "uninstall")}：{message}");
            MessageBox.Show(message, Store.AppName + " · 接入 Claude", MessageBoxButton.OK, MessageBoxImage.Information);
            PushSettings();
        }

        internal static string SetPlugin(bool install)
        {
            if (install && !File.Exists(Path.Combine(PluginDir, ".claude-plugin", "plugin.json")))
                throw new InvalidOperationException("沒找到外掛資料夾：" + PluginDir + "\n請用完整的安裝包重新安裝 " + Store.AppName + "。");
            var file = ClaudeSettings;
            var settings = Store.ReadJson(file);
            if (settings == null && File.Exists(file)) throw new InvalidDataException("讀不懂 " + file + "，這次沒有改。");
            settings = settings ?? new Dictionary<string, object>();
            var dirs = PluginDirs(settings).Where(d => !SamePath(d, PluginDir) && !SamePath(d, OldPluginDir)).ToList();
            if (install) dirs.Add(PluginDir);
            if (!(settings.TryGetValue("env", out var e) && e is Dictionary<string, object> env)) settings["env"] = env = new Dictionary<string, object>();
            if (dirs.Count > 0) env["CLAUDE_CODE_PLUGIN_DIRS"] = string.Join(";", dirs); else env.Remove("CLAUDE_CODE_PLUGIN_DIRS");
            if (env.Count == 0) settings.Remove("env");
            var backup = Backup(file);
            Store.WriteJson(file, settings);
            return (install ? "已接入 Claude Code 外掛。新開的 Code 工作階段生效。" : "已撤銷 Claude Code 外掛。")
                + $"\n\n改了：{file}" + (backup != null ? $"\n備份：{backup}" : "");
        }

        /// <summary>撤掉以前接入的桌面端 MCP（啟動時、解除安裝時）。沒接入過什麼都不改，返回 null</summary>
        internal static string RemoveMcp()
        {
            if (!McpInstalled()) return null;
            var file = DesktopConfig;
            var cfg = Store.ReadJson(file);
            if (!(cfg?.TryGetValue("mcpServers", out var m) == true && m is Dictionary<string, object> servers)) return null;
            servers.Remove(OldMcpKey);
            servers.Remove(Store.AppName);
            if (servers.Count == 0) cfg.Remove("mcpServers");
            var backup = Backup(file);
            Store.WriteJson(file, cfg);
            return $"已撤掉 Claude 桌面端的 MCP 接入（這個功能拿掉了）。改了：{file}" + (backup != null ? $"，備份：{backup}" : "");
        }

        /// <summary>改之前留一份：&lt;檔案&gt;.bak-claudia-時間；只留最近 3 份</summary>
        static string Backup(string file)
        {
            if (!File.Exists(file)) return null;
            var copy = file + ".bak-claudia-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Copy(file, copy, true);
            try
            {
                foreach (var old in Directory.GetFiles(Path.GetDirectoryName(file), Path.GetFileName(file) + ".bak-claudia-*").OrderByDescending(x => x).Skip(3))
                    File.Delete(old);
            }
            catch { }
            return copy;
        }
    }
}
