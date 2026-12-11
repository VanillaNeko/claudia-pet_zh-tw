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
        static string OldData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claudia");

        /// <summary>0.1.0 的資料在 %LOCALAPPDATA%\Claudia：新目錄還沒有設定時，把舊設定搬過來（只複製，不刪舊的）</summary>
        public static void MigrateOldData()
        {
            try
            {
                var dst = Path.Combine(Data, "settings.json");
                var src = Path.Combine(OldData, "settings.json");
                if (Env("CLAUDIA_DATA_DIR") != null || File.Exists(dst) || !File.Exists(src)) return;
                Directory.CreateDirectory(Data);
                File.Copy(src, dst);
                Log("從舊位置搬來設定：" + src);
            }
            catch (Exception e) { Log("搬舊設定失敗: " + e.Message); }
        }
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
        /// 另一隻桌寵剛好在讀時換檔會因為共用衝突而失敗（2026-12-09）</summary>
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

        /// <summary>先寫暫存檔再一次 rename 蓋上去（MoveFileEx，見 Native）。暫存檔名每次不同：幾隻桌寵同時寫同一個檔案時，
        /// 固定的 .tmp 會被互相截斷（2026-12-09）。目標檔正被別的程序開著、或另一隻同時在換時可能暫時失敗：退避重試幾次，還不行才拋出</summary>
        public static void WriteJson(string path, object data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            // 先把暫存檔寫到磁碟上再 rename：同一顆磁碟上 rename 不會幫你 flush，斷電、藍屏後換上去的檔案可能是空的，
            // 名單（pets.json）空了以後每次都讀不到、一直開不起來（2026-12-12 review）
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(Json.Serialize(data));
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
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + (IsMain ? "" : "[" + PetId + "] ") + text + "\r\n");
            }
            catch { }
        }

        // ---- 多開（2026-11-27 起每隻平級）----
        // 每隻桌寵是一個獨立程序，編號只用來找它自己的設定和網頁資料（main 的在資料目錄最上層——原來第一隻的，不用搬；
        // 別的在 pets\<編號>\）。介面上的「第幾只」是它在名單裡的位置；誰是負責人見 PetHub.cs
        public static string PetId = "main";
        public static string JoinToken;   // 負責人加這一隻時給的標記（--join），報到時帶回去，好和取消前叫出來的舊程序分開
        public static bool IsMain => PetId == "main";   // 只表示「設定放在最上層」，不再有別的特權
        public const int MaxPets = 5;
        public static string PetDir => IsMain ? Data : Path.Combine(Data, "pets", PetId);
        public static string WebViewDir => Path.Combine(PetDir, "webview2");
        public static bool ValidPetId(string id) => id == "main" || (id != null && id.Length >= 1 && id.Length <= 8 && id.All(c => c >= '0' && c <= '9'));
        static string PetsFile => Path.Combine(Data, "pets.json");
        /// <summary>名單：現在有哪幾只、按什麼順序（第幾只）。舊格式 {ids: [多開的幾隻]} 前面補上原來的第一隻</summary>
        public static List<string> Roster() => TryRoster(out var ids) ? ids : new List<string>();
        /// <summary>讀名單，分清「確實是空的」（沒有這個檔案）和「讀不到」（正被寫、壞了）：讀不到返回 false。
        /// 負責人只在接手時讀一次，讀不到不能當成空名單，不然連上來的幾隻都會被當成已經送走（2026-11-27 Codex 複審）</summary>
        public static bool TryRoster(out List<string> roster)
        {
            roster = new List<string>();
            if (!File.Exists(PetsFile)) return true;
            var d = ReadJson(PetsFile);
            if (d == null) return false;
            var ids = d.TryGetValue("pets", out var p) && p is object[] pets ? pets.OfType<string>()
                : d.TryGetValue("ids", out var v) && v is object[] old ? new[] { "main" }.Concat(old.OfType<string>()) : Enumerable.Empty<string>();
            roster = ids.Where(ValidPetId).Distinct().Take(MaxPets).ToList();
            return true;
        }
        /// <summary>名單一直讀不到（壞了，不是正被換上去）：改名移開，留著備查，之後當成沒有名單重新開始。
        /// 只有拿著負責人鎖的程序調：別人不會在這時候寫它。移不走返回 false</summary>
        public static bool SetAsideRoster()
        {
            try
            {
                if (!File.Exists(PetsFile)) return true;
                var bad = $"{PetsFile}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Move(PetsFile, bad);
                Log("多開名單壞了，改名成 " + Path.GetFileName(bad) + "，重新開始");
                return true;
            }
            catch (Exception e) { Log("多開名單壞了，也移不走: " + e.Message); return false; }
        }
        /// <summary>只有負責人寫</summary>
        public static void SaveRoster(IEnumerable<string> ids) =>
            WriteJson(PetsFile, new Dictionary<string, object> { ["pets"] = ids.ToArray() });
        /// <summary>所有可用的編號，按先用誰排：main（它的設定在最上層），再 2、3……比名額多一個：剛送走的那隻揮手時佔著編號也能再加</summary>
        public static readonly string[] PetIds = new[] { "main" }.Concat(Enumerable.Range(2, MaxPets).Select(n => n.ToString())).ToArray();
        /// <summary>新來的一隻用哪個編號：按 PetIds 的順序第一個 usable 的；都不行返回 null。啟動時和「再來一隻」都走這裡</summary>
        public static string FreePetId(Func<string, bool> usable) => PetIds.FirstOrDefault(usable);

        // ---- 所有桌寵共用的設定（2026-11-27）----
        // 隱藏快速鍵、三項任務通知、滑鼠穿透、待在桌面上時的層級不跟著某一隻走：放在 app.json。第一次從原來第一隻的設定裡搬過來
        static string AppFile => Path.Combine(Data, "app.json");
        static readonly string[] AppKeys = { "hideHotkey", "notifyResults", "notifyWaiting", "notifyBackgroundOnly", "clickThrough", "deskLayer", "checkUpdates", "activityBubble", "activityFull", "weather", "weatherShow", "weatherPlace" };
        public static Dictionary<string, object> App = new Dictionary<string, object>();
        public static void LoadApp()
        {
            var d = ReadJson(AppFile);
            // 檔案在、只是讀不到（正被換上去、被防毒軟體開著）：重試幾次，還不行就沿用記憶體裡的，不寫回。
            // 只有負責人寫 app.json；這裡要是當成「沒有檔案」重建一份寫回去，會把負責人剛存的共用設定蓋掉（2026-12-09）
            for (var i = 0; d == null && i < 3 && File.Exists(AppFile); i++)
            {
                System.Threading.Thread.Sleep(50);
                d = ReadJson(AppFile);
            }
            if (d == null && File.Exists(AppFile))
            {
                Log("讀不到共用設定，先沿用目前的");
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
            try { WriteJson(AppFile, d ?? App); return true; } catch (Exception e) { Log("儲存共用設定失敗: " + e.Message); return false; }
        }
        /// <summary>負責人改一項共用設定（別的幾隻把「哪一項、改成什麼」交給它，只有它寫 app.json，免得互相蓋掉）。
        /// 值按文字傳：開關是 true / false。檔案先寫成功才換記憶體裡的，寫不進去就保留舊設定，error 說原因</summary>
        public static bool SetApp(string key, string text, out string error)
        {
            object value;
            error = "這一項設定沒認出來";
            if (key == "notifyResults" || key == "notifyWaiting" || key == "notifyBackgroundOnly" || key == "clickThrough" || key == "checkUpdates" || key == "activityBubble" || key == "activityFull" || key == "weather" || key == "weatherShow")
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
                    if (d == null || !(d.TryGetValue("lat", out var la) && la != null) || !(d.TryGetValue("lon", out var lo) && lo != null)) { error = "位置沒認出來"; return false; }
                    double lat, lon;
                    try { lat = Convert.ToDouble(d?["lat"], System.Globalization.CultureInfo.InvariantCulture); lon = Convert.ToDouble(d?["lon"], System.Globalization.CultureInfo.InvariantCulture); }
                    catch { error = "位置沒認出來"; return false; }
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
        static string SettingsFile => Path.Combine(PetDir, "settings.json");
        public static void LoadSettings()
        {
            var own = ReadJson(SettingsFile);
            if (own == null && !IsMain)
            {
                // 新來的一隻：先照第一隻的設定（大小、手感這些），位置、待在哪、名字用自己的
                own = ReadJson(Path.Combine(Data, "settings.json")) ?? new Dictionary<string, object>();
                foreach (var k in new[] { "follow", "desk", "mode", "names" }) own.Remove(k);
            }
            Settings = own ?? new Dictionary<string, object>();
            if (!(Settings.TryGetValue("names", out var n) && n is Dictionary<string, object>)) Settings["names"] = new Dictionary<string, object>();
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
        public static Dictionary<string, object> Names => (Dictionary<string, object>)Settings["names"];

        // ---- 執行方式（2026-11-16）----
        // 「跟著 Claude」：Claude 開啟時由外掛 / MCP 叫出來，Claude 關了就走（0.4.1 及以前都是這樣）；
        // 「獨立執行」：按兩下程式就出來，不需要 Claude，只有從選單退出才走。
        // 所有幾隻共用一份，單獨存在 run.json：放進第一隻的 settings.json 的話，別的幾隻改了會被第一隻存設定時蓋掉
        static string RunFile => Path.Combine(Data, "run.json");
        public static bool HasRunMode => File.Exists(RunFile);
        static bool standalone;
        static DateTime runStamp = DateTime.MinValue, runCheckedAt = DateTime.MinValue;
        /// <summary>是不是獨立執行。按 run.json 的修改時間快取，最多一秒看一次檔案：別的那隻改了，這一隻一秒內跟上</summary>
        public static bool Standalone
        {
            get
            {
                var now = DateTime.UtcNow;
                if ((now - runCheckedAt).TotalSeconds < 1) return standalone;
                runCheckedAt = now;
                try
                {
                    var stamp = File.Exists(RunFile) ? File.GetLastWriteTimeUtc(RunFile) : DateTime.MinValue;
                    if (stamp != runStamp)
                    {
                        runStamp = stamp;
                        var d = ReadJson(RunFile);
                        standalone = d != null && d.TryGetValue("mode", out var m) && m as string == "standalone";
                    }
                }
                catch { }
                return standalone;
            }
        }
        public static void SetStandalone(bool on)
        {
            try { WriteJson(RunFile, new Dictionary<string, object> { ["mode"] = on ? "standalone" : "claude" }); }
            catch (Exception e) { Log("儲存執行方式失敗: " + e.Message); }
            standalone = on; runCheckedAt = DateTime.MinValue;
        }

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

        /// <summary>恢復舊同步遺留的備份，退役已逐檔案驗證的內建角色映象。</summary>
        public static void SyncResources(string source = null)
        {
            Directory.CreateDirectory(Characters);
            Directory.CreateDirectory(State);
            var src = source ?? BuiltinCharacters;
            if (!Directory.Exists(src) ||
                string.Equals(Path.GetFullPath(src), Path.GetFullPath(Characters), StringComparison.OrdinalIgnoreCase)) return;
            // 資料目錄可能經由聯接指向安裝目錄。此時只載入素材，不遷移。
            for (var dir = new DirectoryInfo(Characters); dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return;
            var legacy = new Lazy<Dictionary<string, object>>(() => ReadJson(Path.Combine(src, "legacy-mirrors.json")));
            foreach (var dir in Directory.GetDirectories(src))
            {
                var id = Path.GetFileName(dir);
                var old = Path.Combine(Characters, id);
                try
                {
                    var historyRoot = Path.Combine(Data, "builtin-resource-sync");
                    var history = Path.Combine(historyRoot, id);
                    if ((Directory.Exists(historyRoot) && IsLink(historyRoot)) || (Directory.Exists(history) && IsLink(history))) continue;
                    var previous = Path.Combine(history, "previous");
                    // 已遷移的角色使用安裝目錄，舊同步殘留的 previous 不再恢復到角色目錄。
                    if (!Directory.Exists(old) && Directory.Exists(previous) && !IsLink(previous) &&
                        !Directory.EnumerateDirectories(history, "retired-*").Any()) Directory.Move(previous, old);
                    if (!Directory.Exists(old)) continue;
                    using (var hash = SHA256.Create())
                    {
                        if (!SameResources(dir, old, hash))
                        {
                            var version = MatchLegacyMirror(old, id, legacy.Value, hash);
                            if (version == null || ReadCharacter(dir) == null) continue;
                            Directory.CreateDirectory(history);
                            var backup = Path.Combine(history, "retired-" + Guid.NewGuid().ToString("N"));
                            Directory.Move(old, backup);
                            Log($"已備份 {version} 內建角色映象 {id}：{backup}");
                            continue;
                        }
                    }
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

        static string MatchLegacyMirror(string dir, string id, Dictionary<string, object> manifest, HashAlgorithm hash)
        {
            if (manifest == null || !manifest.TryGetValue(id, out var raw) || !(raw is Dictionary<string, object> releases)) return null;
            foreach (var release in releases)
            {
                var files = new List<(string path, string checksum)>();
                if (!(release.Value is Dictionary<string, object> expected) || !MatchMirrorLayout(dir, expected, files)) continue;
                if (files.Count != 0 && files.All(file =>
                {
                    using (var stream = File.OpenRead(file.path))
                        return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "") == file.checksum;
                })) return release.Key;
            }
            return null;
        }

        // The release manifest mirrors the directory tree. A leaf is [byte length, uppercase SHA-256].
        // Reject extra files and directories before hashing any asset contents.
        static bool MatchMirrorLayout(string dir, Dictionary<string, object> expected, List<(string, string)> files)
        {
            if (IsLink(dir)) return false;
            var entries = Directory.GetFileSystemEntries(dir);
            if (entries.Length != expected.Count) return false;
            foreach (var path in entries)
            {
                if (!expected.TryGetValue(Path.GetFileName(path), out var item) || IsLink(path)) return false;
                if (item is Dictionary<string, object> child)
                {
                    if (!Directory.Exists(path) || !MatchMirrorLayout(path, child, files)) return false;
                }
                else
                {
                    if (!(item is object[] leaf) || leaf.Length != 2 || !(leaf[1] is string checksum) ||
                        !(leaf[0] is int || leaf[0] is long) || !File.Exists(path) ||
                        new FileInfo(path).Length != Convert.ToInt64(leaf[0])) return false;
                    files.Add((path, checksum));
                }
            }
            return true;
        }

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
                info["defaultName"] = info.TryGetValue("name", out var dn) && dn is string dns ? dns : id;   // character.json 裡的名字：改名留空時恢復成它
                if (Names.TryGetValue(id, out var custom) && custom is string s && s.Trim() != "") info["name"] = s.Trim();
                chars[id] = info;
                selected[id] = dir;
            }
            characterDirs = selected;
            return new Dictionary<string, object> { ["characters"] = chars };
        }
    }
}
