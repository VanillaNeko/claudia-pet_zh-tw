using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace Claudia
{
    /// <summary>目錄、設定、記錄檔、內建資源同步、角色清單。</summary>
    static class Store
    {
        public static readonly string Install = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        // 資料放 %USERPROFILE%\.claudia，不放 AppData：Claude 商店版（MSIX）拉起的程式往 AppData 新建的東西
        // 會被重定向到 Packages\Claude_*\LocalCache，資源管理器看不到，換個方式啟動的 Claudia 也讀不到同一份
        public static readonly string Data = Env("CLAUDIA_DATA_DIR") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claudia");
        public static readonly string State = Env("CLAUDIA_STATE_DIR") ?? Path.Combine(Data, "state");   // Claude Code 外掛往這裡寫狀態
        public static string Characters => Path.Combine(Data, "characters");
        public static string Version => ReadText(Path.Combine(Install, "VERSION"))?.Trim() ?? "0";

        // 網頁從兩個虛擬域名讀檔案：程式自帶的網頁 https://claudia.app/（安裝目錄\web，資料夾對映）
        // 和角色立繪 https://claudia.data/characters/…（安裝目錄或資料目錄，見 SpriteResources）
        public const string AppHost = "claudia.app", DataHost = "claudia.data";

        /// <summary>軟體名（程式、安裝目錄、外掛、MCP 配置項、視窗標題）。桌寵角色本身叫 claudia，見 characters\claude\character.json</summary>
        public const string AppName = "claudia-pet";
        public static string PageUrl(string page) => $"https://{AppHost}/{page}";

        public static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        static string Env(string name) { var v = Environment.GetEnvironmentVariable(name); return string.IsNullOrWhiteSpace(v) ? null : v; }
        /// <summary>讀檔時允許別的程序同時寫、Replace 或刪掉這個檔案：File.ReadAllText 只給 FileShare.Read，
        /// 外掛剛好在寫、我們在讀時會因為共用衝突而失敗（2026-12-09）</summary>
        public static string ReadText(string path)
        {
            try
            {
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(s, System.Text.Encoding.UTF8, true))
                    return r.ReadToEnd();
            }
            catch { return null; }
        }

        public static Dictionary<string, object> ReadJson(string path)
        {
            var text = ReadText(path);
            if (text == null) return null;
            try { return Json.DeserializeObject(text.TrimStart('﻿')) as Dictionary<string, object>; } catch { return null; }
        }

        /// <summary>先寫暫存檔再一次 rename 蓋上去（MoveFileEx，見 Native）。暫存檔名每次不同：兩邊同時寫同一個檔案時，
        /// 固定的 .tmp 會被互相截斷（2026-12-09）。目標檔正被別的程序開著、或另一隻同時在換時可能暫時失敗：退避重試幾次，還不行才拋出</summary>
        public static void WriteJson(string path, object data) => WriteText(path, Json.Serialize(data));

        /// <summary>改別人的設定檔（~/.claude/settings.json 等）用：WriteJson 會壓成一行、&amp;&amp; 變成 \u0026，之後很難手改。
        /// 這裡和 JSON.stringify(x, null, 2) 同樣排版，縮排、換行、檔尾換行照原來的檔案</summary>
        public static void WriteJsonPretty(string path, object data)
        {
            var old = ReadText(path) ?? "";
            var indent = System.Text.RegularExpressions.Regex.Match(old, @"\n([ \t]+)\S").Groups[1].Value;
            var text = new System.Text.StringBuilder();
            Pretty(text, data, "\n", indent == "" ? "  " : indent);
            if (old == "" || old.EndsWith("\n")) text.Append('\n');
            WriteText(path, old.Contains("\r\n") ? text.Replace("\n", "\r\n").ToString() : text.ToString());
        }
        static void Pretty(System.Text.StringBuilder o, object v, string line, string indent)
        {
            void Items<T>(char open, char close, IEnumerable<T> items, Action<T> write)
            {
                o.Append(open);
                var any = false;
                foreach (var x in items) { o.Append(any ? "," : "").Append(line).Append(indent); write(x); any = true; }
                o.Append(any ? line : "").Append(close);
            }
            if (v is string s) Quote(o, s);
            else if (v is Dictionary<string, object> d)
                Items('{', '}', d, kv => { Quote(o, kv.Key); o.Append(": "); Pretty(o, kv.Value, line + indent, indent); });
            else if (v is System.Collections.IEnumerable list)
                Items('[', ']', list.Cast<object>(), x => Pretty(o, x, line + indent, indent));
            else o.Append(Json.Serialize(v));   // 數字、true / false、null
        }
        static void Quote(System.Text.StringBuilder o, string s)
        {
            o.Append('"');
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if (i + 1 < s.Length && char.IsSurrogatePair(c, s[i + 1])) { o.Append(c).Append(s[++i]); continue; }   // emoji 照原樣
                switch (c)
                {
                    case '"': o.Append("\\\""); break;
                    case '\\': o.Append("\\\\"); break;
                    case '\n': o.Append("\\n"); break;
                    case '\r': o.Append("\\r"); break;
                    case '\t': o.Append("\\t"); break;
                    default: if (c < ' ' || char.IsSurrogate(c)) o.Append("\\u").Append(((int)c).ToString("x4")); else o.Append(c); break;
                }
            }
            o.Append('"');
        }

        static void WriteText(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            // 先把暫存檔寫到磁碟上再 rename：同一顆磁碟上 rename 不會幫你 flush，斷電、藍屏後換上去的檔案可能是空的，
            // 名單（pets.json）空了以後每次都讀不到、一直開不起來（2026-12-12 review）
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(text);
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (!Native.MoveFileEx(tmp, path, Native.MOVEFILE_REPLACE_EXISTING | Native.MOVEFILE_WRITE_THROUGH))
                    {
                        var err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                        throw new IOException(new System.ComponentModel.Win32Exception(err).Message, err);
                    }
                    return;
                }
                catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && attempt < 4)
                {
                    System.Threading.Thread.Sleep(20 << attempt);   // 20、40、80、160 ms
                }
                catch
                {
                    try { File.Delete(tmp); } catch { }
                    throw;
                }
            }
        }

        public static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Data);
                var file = Path.Combine(Data, "windows.log");
                if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file);
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + text + "\r\n");
            }
            catch { }
        }

        public static string WebViewDir => Path.Combine(Data, "webview2");

        // ---- 程式層級的設定（app.json）----
        // 隱藏快速鍵、任務通知、滑鼠穿透、桌面上的層級、檢查更新、氣泡說明、天氣。多開拿掉前是所有桌寵共用的，照舊單獨放在 app.json
        static string AppFile => Path.Combine(Data, "app.json");
        static readonly string[] AppKeys = { "hideHotkey", "notify", "clickThrough", "deskLayer", "checkUpdates", "activityBubble", "activityFull", "weather", "weatherShow", "weatherPlace" };
        public static Dictionary<string, object> App = new Dictionary<string, object>();
        public static void LoadApp()
        {
            var d = ReadJson(AppFile);
            // 檔案在、只是讀不到（被防毒軟體開著）：重試幾次，還不行就沿用記憶體裡的，不寫回，免得把存著的設定蓋掉
            for (var i = 0; d == null && i < 3 && File.Exists(AppFile); i++)
            {
                System.Threading.Thread.Sleep(50);
                d = ReadJson(AppFile);
            }
            if (d == null && File.Exists(AppFile))
            {
                Log("讀不到 app.json，先沿用目前的設定");
                SyncActivityFlag();
                return;
            }
            if (d == null)
            {
                var old = ReadJson(Path.Combine(Data, "settings.json")) ?? new Dictionary<string, object>();
                d = AppKeys.Where(old.ContainsKey).ToDictionary(k => k, k => old[k]);
                SaveApp(d);
            }
            App = d;
            // 系統通知以前三個開關（完成或出錯、等你回答、只在不在前景時），2026-12-21 起一個（notify）：前兩項有一項開著就算開；
            // 「只在不在前景時」固定生效（見 Pet.TaskNotice）。這兩項沒寫過時預設是開的
            if (!App.ContainsKey("notify") && (App.ContainsKey("notifyResults") || App.ContainsKey("notifyWaiting") || App.ContainsKey("notifyBackgroundOnly")))
            {
                bool Was(string k) => !(App.TryGetValue(k, out var v) && v is bool b && !b);
                App["notify"] = Was("notifyResults") || Was("notifyWaiting");
                foreach (var k in new[] { "notifyResults", "notifyWaiting", "notifyBackgroundOnly" }) App.Remove(k);
                SaveApp();
            }
            SyncActivityFlag();
        }
        /// <summary>氣泡顯示 Claude 正在做什麼（activityBubble，預設開）：開著時在狀態目錄放 activity-detail，
        /// Claude Code 外掛看到它才把「讀 xxx.cs」這類一句話說明寫進狀態檔案；關掉就刪掉，外掛只寫工具名。
        /// 顯示完整內容（activityFull，預設關，2026-12-09）：兩個都開著時再放 activity-full，外掛連指令參數、搜尋關鍵字、
        /// Claude 說的話也寫（先遮掉像密碼、token 的字串）</summary>
        static void SyncActivityFlag()
        {
            SyncFlag("activity-detail", AppOn("activityBubble"));
            SyncFlag("activity-full", AppOn("activityBubble") && AppOn("activityFull"));
        }
        static void SyncFlag(string name, bool on)
        {
            var flag = Path.Combine(State, name);
            try
            {
                if (on) { Directory.CreateDirectory(State); if (!File.Exists(flag)) File.WriteAllText(flag, ""); }
                else if (File.Exists(flag)) File.Delete(flag);
            }
            catch (Exception e) { Log($"更新 {name} 失敗: " + e.Message); }
        }
        public static bool SaveApp(Dictionary<string, object> d = null)
        {
            try { WriteJson(AppFile, d ?? App); return true; } catch (Exception e) { Log("儲存 app.json 失敗: " + e.Message); return false; }
        }
        /// <summary>改一項程式層級的設定。值按文字傳：開關是 true / false。檔案先寫成功才換記憶體裡的，寫不進去就保留舊設定，error 說原因</summary>
        public static bool SetApp(string key, string text, out string error)
        {
            object value;
            error = "無法辨識這項設定";
            if (key == "notify" || key == "clickThrough" || key == "checkUpdates" || key == "activityBubble" || key == "activityFull" || key == "weather" || key == "weatherShow")
            {
                if (text != "true" && text != "false") return false;
                value = text == "true";
            }
            else if (key == "hideHotkey" && (text == "p" || text == "h" || text == "off")) value = text;
            else if (key == "deskLayer" && (text == "top" || text == "yield" || text == "normal")) value = text;
            else if (key == "weatherPlace")
            {
                // 天氣的位置（Weather.cs）：空字串 = 改回按 IP 判斷；否則 {"name","lat","lon"} 的 JSON
                if (text == "") value = null;
                else
                {
                    Dictionary<string, object> d;
                    try { d = Json.DeserializeObject(text) as Dictionary<string, object>; } catch { d = null; }
                    if (d == null || !(d.TryGetValue("lat", out var la) && la != null) || !(d.TryGetValue("lon", out var lo) && lo != null)) { error = "無法辨識這個位置"; return false; }
                    double lat, lon;
                    try { lat = Convert.ToDouble(d?["lat"], System.Globalization.CultureInfo.InvariantCulture); lon = Convert.ToDouble(d?["lon"], System.Globalization.CultureInfo.InvariantCulture); }
                    catch { error = "無法辨識這個位置"; return false; }
                    if (double.IsNaN(lat) || double.IsNaN(lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) { error = "座標超出範圍"; return false; }
                    var name = (d.TryGetValue("name", out var n) ? n as string ?? "" : "").Trim();
                    value = new Dictionary<string, object> { ["name"] = name.Length > 60 ? name.Substring(0, 60) : name, ["lat"] = Math.Round(lat, 4), ["lon"] = Math.Round(lon, 4) };
                }
            }
            else return false;
            var next = new Dictionary<string, object>(App) { [key] = value };
            if (value == null) next.Remove(key);
            if (!SaveApp(next)) { error = "設定沒能儲存，還是原來的樣子"; return false; }
            App = next; error = "";
            return true;
        }
        /// <summary>沒寫過的開關：通知、檢查更新預設開，滑鼠穿透、氣泡顯示完整內容、跟著天氣、頭上顯示天氣（會連網，見 Weather.cs）預設關</summary>
        public static bool AppOn(string key) => App.TryGetValue(key, out var v) && v is bool b ? b : key != "clickThrough" && key != "activityFull" && key != "weather" && key != "weatherShow";

        // ---- 設定 ----
        public static Dictionary<string, object> Settings = new Dictionary<string, object>();
        static string SettingsFile => Path.Combine(Data, "settings.json");
        public static void LoadSettings()
        {
            Settings = ReadJson(SettingsFile) ?? new Dictionary<string, object>();
            // 拿掉的功能留下的設定（2026-12-21）：跟著 Claude 視窗的位置、待在哪、自訂名字、「新功能」小紅點和上次的版本、單獨的文字大小
            foreach (var k in new[] { "follow", "mode", "names", "whatsNewSeen", "lastVersion", "textSize", "textLinked" }) Settings.Remove(k);
            // 背景光暈以前三檔（auraMode：自動 / 始終顯示 / 關閉），2026-12-21 起一個開關（aura）。
            // 「自動」是深色模式下不顯示：照換算當下的深淺色定開或關，畫面不變
            if (Settings.TryGetValue("auraMode", out var am))
            {
                var mode = am as string;
                Settings["aura"] = mode == "on" || mode != "off" && !SystemDark();
                Settings.Remove("auraMode");
                SaveSettings();
            }
        }
        /// <summary>Windows 的 App 是不是用深色模式（個人化 → 色彩）</summary>
        static bool SystemDark()
        {
            try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v == 0; }
            catch { return false; }
        }
        public static void SaveSettings()
        {
            saveTimer?.Stop();
            try { WriteJson(SettingsFile, Settings); } catch (Exception e) { Log("儲存設定失敗: " + e.Message); }
        }
        // 拖大小滑塊、縮放動畫每一幀都會改設定（大小、相對位置）：記憶體裡馬上改，檔案等停下 0.4 秒再寫一次（2026-11-27）。
        // 計時器在介面執行緒上跑，和改設定的程式碼同一個執行緒，不會寫到一半被改；退出前 FlushSettings 補寫
        static System.Windows.Threading.DispatcherTimer saveTimer;
        public static void SaveSettingsSoon()
        {
            if (saveTimer == null)
            {
                saveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                saveTimer.Tick += (_, __) => SaveSettings();
            }
            saveTimer.Stop(); saveTimer.Start();
        }
        public static void FlushSettings() { if (saveTimer?.IsEnabled == true) SaveSettings(); }
        public static bool Flag(string key) => Settings.TryGetValue(key, out var v) && v is bool b && b;


        /// <summary>內建角色直接從安裝目錄讀取；資料目錄裡有效的同名角色仍可覆蓋。</summary>
        public static string BuiltinCharacters => Path.Combine(Install, "characters");
        static Dictionary<string, string> characterDirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public static string CharacterDir(string id) =>
            characterDirs.TryGetValue(id, out var dir) ? dir : Path.Combine(Characters, id);
        /// <summary>立繪地址 /characters/&lt;角色&gt;/… 該到哪個 characters 目錄下找（路徑本身的校驗在 SpritePath.TryResolve）</summary>
        public static string CharactersRootFor(string absolutePath)
        {
            var parts = (absolutePath ?? "").Split('/');
            string id = null;
            try { if (parts.Length > 2) id = Uri.UnescapeDataString(parts[2]); } catch { }
            return id != null && characterDirs.TryGetValue(id, out var dir) ? Path.GetDirectoryName(dir) : Characters;
        }

        /// <summary>資料目錄裡與內建角色逐檔案一致的映象自動清掉，改過的保留。</summary>
        public static void SyncResources(string source = null)
        {
            Directory.CreateDirectory(Characters);
            Directory.CreateDirectory(State);
            var src = source ?? BuiltinCharacters;
            if (!Directory.Exists(src) ||
                string.Equals(Path.GetFullPath(src), Path.GetFullPath(Characters), StringComparison.OrdinalIgnoreCase)) return;
            // 資料目錄可能經由聯接指向安裝目錄。此時只載入素材，不清理。
            for (var dir = new DirectoryInfo(Characters); dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return;
            foreach (var dir in Directory.GetDirectories(src))
            {
                var id = Path.GetFileName(dir);
                var old = Path.Combine(Characters, id);
                try
                {
                    if (!Directory.Exists(old)) continue;
                    using (var hash = SHA256.Create())
                        if (!SameResources(dir, old, hash)) continue;
                    // 先完整移出角色目錄。即使個別檔案被鎖導致清理失敗，也不會載入半刪的角色。
                    var duplicate = Path.Combine(Data, "builtin-duplicate-" + Guid.NewGuid().ToString("N"));
                    Directory.Move(old, duplicate);
                    try { Directory.Delete(duplicate, true); }
                    catch (Exception e) { Log("清理已驗證映象失敗 " + duplicate + ": " + e.Message); }
                }
                catch (Exception e) { Log("清理角色映象失敗 " + old + ": " + e.Message); }
            }
            // 下面這些複製失敗（檔案被別的程式佔著）只記一筆：舊的那份還能用，不能因為一個說明檔案把桌寵攔在啟動前
            // （更新失敗回退後重開舊版本，characters\LICENSE.md 還被佔著，整個啟動就失敗了）
            foreach (var md in Directory.GetFiles(src, "*.md"))
                try
                {
                    var dst = Path.Combine(Characters, Path.GetFileName(md));
                    if (!SameFile(md, dst)) File.Copy(md, dst, true);
                }
                catch (Exception e) { Log("同步說明檔案失敗 " + md + ": " + e.Message); }
        }

        static bool SameFile(string src, string dst)
        {
            var source = new FileInfo(src);
            var copy = new FileInfo(dst);
            return copy.Exists && copy.Length == source.Length && copy.LastWriteTimeUtc == source.LastWriteTimeUtc;
        }

        static bool SameResources(string src, string dst, HashAlgorithm hash)
        {
            if (!Directory.Exists(dst) || IsLink(src) || IsLink(dst)) return false;
            var source = Directory.GetFileSystemEntries(src)
                .Where(entry => !Directory.Exists(entry) || !string.Equals(Path.GetFileName(entry), "raw", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(entry => Path.GetFileName(entry), StringComparer.Ordinal);
            var copies = Directory.GetFileSystemEntries(dst);
            if (source.Count != copies.Length) return false;
            // 先對比整個樹的名字、型別和長度。舊版本通常在這一步就能排除。
            foreach (var copy in copies)
            {
                if (!source.TryGetValue(Path.GetFileName(copy), out var original) || IsLink(original) || IsLink(copy)) return false;
                if (Directory.Exists(original) != Directory.Exists(copy)) return false;
                if (File.Exists(original) && new FileInfo(original).Length != new FileInfo(copy).Length) return false;
            }
            foreach (var copy in copies)
            {
                var original = source[Path.GetFileName(copy)];
                if (Directory.Exists(copy))
                {
                    if (!SameResources(original, copy, hash)) return false;
                }
                else
                {
                    using (var a = File.OpenRead(original))
                    using (var b = File.OpenRead(copy))
                        if (!hash.ComputeHash(a).SequenceEqual(hash.ComputeHash(b))) return false;
                }
            }
            return true;
        }

        static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        /// <summary>掃描 characters/&lt;id&gt;/：character.json + 立繪</summary>
        // 立繪：<檔名去掉 -2、-3> 是姿態名，idle-blink 是眨眼幀（照著 idle 本身畫的）
        static (Dictionary<string, List<string>> poses, string blink, string blinkBase) Sprites(string dir)
        {
            var id = Path.GetFileName(dir);
            var poses = new Dictionary<string, List<string>>();
            string blink = null, blinkBase = null;
            foreach (var f in Directory.GetFiles(dir).Where(f => f.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                                                      .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal))
            {
                var stem = Path.GetFileNameWithoutExtension(f);
                if (!SpritePath.IsSprite(stem)) continue;   // 頭像與展示圖不作為動作幀
                var url = $"https://{DataHost}/characters/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(Path.GetFileName(f))}";
                if (stem == "idle-blink") { blink = url; continue; }
                if (stem == "idle") blinkBase = url;
                var pose = stem.Split('-')[0];
                if (!poses.ContainsKey(pose)) poses[pose] = new List<string>();
                poses[pose].Add(url);
            }
            return (poses, blink, blinkBase);
        }

        /// <summary>characters/&lt;id&gt;/anim/：動畫精靈圖（檔名 → 地址），character.json 的 animations 按檔名引用。
        /// 2026-11-27 起 Claude 角色的精靈圖全部刪掉、只留同名 .webm（見 Videos），這裡只剩別的角色自帶精靈圖時才有東西</summary>
        static Dictionary<string, object> Sheets(string dir)
        {
            var sheets = new Dictionary<string, object>();
            var anim = Path.Combine(dir, SpritePath.AnimDir);
            if (!Directory.Exists(anim)) return sheets;
            var id = Path.GetFileName(dir);
            foreach (var f in Directory.GetFiles(anim, "*.webp").OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal))
                sheets[Path.GetFileNameWithoutExtension(f)] =
                    $"https://{DataHost}/characters/{Uri.EscapeDataString(id)}/{SpritePath.AnimDir}/{Uri.EscapeDataString(Path.GetFileName(f))}";
            return sheets;
        }

        /// <summary>characters/&lt;id&gt;/anim/ 裡的 .webm（VP9 + 透明通道）：character.json 的 animations 按檔名引用，有就播影片；
        /// 同名精靈圖可以沒有（2026-11-27 起 Claude 角色只留影片），沒有影片才播精靈圖</summary>
        static Dictionary<string, object> Videos(string dir)
        {
            var videos = new Dictionary<string, object>();
            var anim = Path.Combine(dir, SpritePath.AnimDir);
            if (!Directory.Exists(anim)) return videos;
            var id = Path.GetFileName(dir);
            foreach (var f in Directory.GetFiles(anim, "*.webm").OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal))
                videos[Path.GetFileNameWithoutExtension(f)] =
                    $"https://{DataHost}/characters/{Uri.EscapeDataString(id)}/{SpritePath.AnimDir}/{Uri.EscapeDataString(Path.GetFileName(f))}";
            return videos;
        }

        /// <summary>character.json 的 animations.idle 用到的動畫裡，至少有一段真的在 anim\ 裡（精靈圖或影片都算）</summary>
        static bool HasIdleSheet(Dictionary<string, object> info, Dictionary<string, object> sheets, Dictionary<string, object> videos) =>
            info.TryGetValue("animations", out var a) && a is Dictionary<string, object> anims &&
            anims.TryGetValue("idle", out var i) && i is Dictionary<string, object> idle &&
            idle.TryGetValue("sheets", out var n) && n is object[] names && names.OfType<string>().Any(k => sheets.ContainsKey(k) || videos.ContainsKey(k));

        static Dictionary<string, object> ReadCharacter(string dir)
        {
            var info = ReadJson(Path.Combine(dir, "character.json"));
            if (info == null) return null;
            var (poses, blink, blinkBase) = Sprites(dir);
            var sheets = Sheets(dir);
            var videos = Videos(dir);
            // 有待機立繪或待機動畫才算是可用的角色。
            if (!(poses.ContainsKey("idle") || poses.ContainsKey("default") || HasIdleSheet(info, sheets, videos))) return null;
            info["poses"] = poses; info["blink"] = blink; info["blinkBase"] = blinkBase;
            info["sheets"] = sheets;
            info["videos"] = videos;
            return info;
        }

        public static Dictionary<string, object> Manifest()
        {
            var chars = new Dictionary<string, object>();
            var selected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var builtin = Directory.Exists(BuiltinCharacters) ? Directory.GetDirectories(BuiltinCharacters) : new string[0];
            var user = Directory.Exists(Characters) ? Directory.GetDirectories(Characters) : new string[0];
            // 同名角色先嚐試資料目錄；無有效待機素材時回退到內建。
            var dirs = user.Concat(builtin).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);
            foreach (var dir in dirs)
            {
                var id = Path.GetFileName(dir);
                if (selected.ContainsKey(id)) continue;
                var info = ReadCharacter(dir);
                if (info == null) continue;
                chars[id] = info;
                selected[id] = dir;
            }
            characterDirs = selected;
            return new Dictionary<string, object> { ["characters"] = chars };
        }
    }
}
