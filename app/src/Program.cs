using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Claudia
{
    static class Program
    {
        const string WebView2Download = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

        /// WPF 渲染執行緒掛了（0x88980406 UCEERR_RENDERTHREADFAILURE）：這之後視窗不會再重畫，當作沒事繼續跑就是畫面凍住
        static bool IsRenderThreadFailure(Exception e)
        {
            for (var x = e; x != null; x = x.InnerException)
                if ((uint)x.HResult == 0x88980406 || (x.Message ?? "").Contains("UCEERR_RENDERTHREADFAILURE")) return true;
            return false;
        }

        /// 還沒選過執行方式（0.4.1 升上來的，或者第一次用）時選一次，之後在設定頁「接入 Claude」裡改：
        /// 第一次用的一律「獨立執行」並待在桌面上（2026-11-27 使用者定：有人只是喜歡這個形象、沒裝 Claude 桌面端，
        /// 或者只用 Claude Code——「跟著 Claude」找不到桌面端視窗 30 秒就退出了）；以前用過的（已有設定）照舊「跟著 Claude」
        static void ChooseRunMode(bool freshInstall, bool byClaude)
        {
            var connected = false;
            try { connected = Pet.ClaudeConnected(); } catch { }
            var standalone = freshInstall;
            Store.SetStandalone(standalone);
            if (standalone && !Store.Settings.ContainsKey("mode")) { Store.Settings["mode"] = "desktop"; Store.SaveSettings(); }
            Store.Log($"執行方式：{(standalone ? "獨立執行" : "跟著 Claude")}（第一次用 = {freshInstall}，Claude 叫出來的 = {byClaude}，已接入 Claude = {connected}）");
        }

        /// <summary>直接開啟（按兩下、Claude 叫出來）的這一隻用哪個編號：已經有負責人在跑（或馬上要有）就請它叫大家出來，返回 null；
        /// 不然搶負責人鎖，用名單上第一個沒在跑的編號（名單是空的就從 main 開始）。在介面執行緒（Main 的執行緒）上調：負責人鎖歸這個執行緒</summary>
        static (string id, Mutex leader)? ChooseIdentity()
        {
            var unreadable = 0;   // 拿著負責人鎖還連著讀不到名單幾次：沒人會在這時候寫它，一直讀不到就是壞了
            for (var i = 0; i < 25; i++)   // 最多等約 5 秒：正在換負責人時鎖會空一下
            {
                if (PetHubNames.SendCli("show", timeoutMs: 300)) return null;
                var lead = Pet.TakeLeaderLock();
                if (lead != null)
                {
                    PetHubNames.ClearStopping();   // 開啟了：「全部退出」的記號作廢
                    // 名單讀不到（正被換上去、壞了）不能當成空的：不然會只用自己的編號蓋掉整份名單（2026-12-09）。放開鎖，等一下再看
                    var readable = Store.TryRoster(out var ids);
                    // 連著 10 次（約 2 秒）都讀不到：改名移開，當成沒有名單。不然每次開啟都等 5 秒放棄，永遠開不起來（2026-12-12 review）
                    if (readable) unreadable = 0;
                    else if (++unreadable >= 10 && Store.SetAsideRoster()) readable = Store.TryRoster(out ids);
                    var free = ids.Where(x => !Pet.PetRunning(x)).ToList();
                    var id = !readable ? null : free.Count > 0 ? free[0] : ids.Count == 0 ? Store.FreePetId(x => !Pet.PetRunning(x)) : null;
                    if (id != null)
                    {
                        if (!ids.Contains(id))
                            try { Store.SaveRoster(ids.Concat(new[] { id })); }
                            catch (Exception e) { Store.Log("沒能記下名單（照樣開啟）: " + e.Message); }
                        return (id, lead);
                    }
                    try { lead.ReleaseMutex(); } catch { }   // 名單上的幾隻都在跑、只是在換負責人：等新負責人
                    lead.Dispose();
                }
                Thread.Sleep(200);
            }
            Store.Log("等不到負責人，這次不開啟");
            return null;
        }

        // [STAThread] 必須緊挨著 Main：WPF 和 WebView2 都要求主執行緒是 STA（中間插了別的函式，Main 就成了 MTA，啟動報 RPC_E_CHANGED_MODE）
        [STAThread]
        static void Main(string[] args)
        {
            // 最先掛上：選編號、寫名單這些在開視窗之前的步驟出錯也要留下記錄（2026-12-09）
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Store.Log("崩潰: " + e.ExceptionObject);
            // 兩個給 Claude 用的入口：不開視窗，做完就走（--mcp 一直到 Claude 關掉連線）
            if (Array.IndexOf(args, "--ensure") >= 0) { Store.Log("--ensure：" + Ensure.Run()); return; }
            if (Array.IndexOf(args, "--mcp") >= 0) { Mcp.Run(); return; }
            if (Array.IndexOf(args, "--whoami") >= 0) { SessionWindow.WhoAmI(); return; }   // 外掛問：這個工作階段開在哪個視窗裡（見 SessionWindow）
            // 接入 / 撤銷（安裝、解除安裝指令碼用；設定頁裡點按鈕走的是同一套）：--connect plugin|mcp|all、--disconnect plugin|mcp|all
            foreach (var (flag, install) in new[] { ("--connect", true), ("--disconnect", false) })
            {
                var i = Array.IndexOf(args, flag);
                if (i < 0) continue;
                var what = i + 1 < args.Length ? args[i + 1] : "all";
                Directory.CreateDirectory(Store.Data);
                foreach (var t in what == "all" ? new[] { "plugin", "mcp" } : new[] { what })
                {
                    string msg;
                    try
                    {
                        if (t == "plugin") msg = Pet.SetPlugin(install);
                        else if (t == "mcp") msg = Pet.SetMcp(install);
                        else throw new ArgumentException("不認識：" + t);
                    }
                    catch (Exception e)
                    {
                        Environment.ExitCode = 1;
                        msg = "沒有完成：" + e.Message;
                    }
                    Store.Log($"{flag} {t}：{msg.Replace("\n", " ")}");
                    Console.WriteLine($"[{t}] {msg}");
                }
                return;
            }
            // 每隻平級（2026-11-27）：--pet <編號> [--mode desktop|claude] 是負責人叫出來的那幾只（見 PetHub.cs）；
            // 直接開啟的那一隻當負責人（見 ChooseIdentity）
            string firstMode = null;
            Mutex leader = null;
            var petArg = Array.IndexOf(args, "--pet");
            if (petArg >= 0)
            {
                var id = petArg + 1 < args.Length ? args[petArg + 1] : null;
                if (!Store.ValidPetId(id)) return;
                Store.PetId = id;
                var modeArg = Array.IndexOf(args, "--mode");
                if (modeArg >= 0 && modeArg + 1 < args.Length && (args[modeArg + 1] == "desktop" || args[modeArg + 1] == "claude")) firstMode = args[modeArg + 1];
                var joinArg = Array.IndexOf(args, "--join");
                if (joinArg >= 0 && joinArg + 1 < args.Length) Store.JoinToken = args[joinArg + 1];
            }
            if (!RenderRecovery.WaitForParent(args)) return;
            if (petArg < 0)
            {
                var picked = ChooseIdentity();
                if (picked == null) return;
                Store.PetId = picked.Value.id; leader = picked.Value.leader;
            }
            var isLeader = leader != null;
            using (var instance = Pet.TakeInstanceLock(Store.PetId))   // 每隻一把鎖：這個編號已經在跑就不開第二個
            {
                if (instance == null) { if (leader != null) { try { leader.ReleaseMutex(); } catch { } leader.Dispose(); } return; }

                Directory.CreateDirectory(Store.PetDir);
                if (isLeader) Store.MigrateOldData();
                RenderRecovery.Started();
                if (isLeader) try { File.Delete(Pet.UserQuitFlag); } catch { }   // 開啟了：恢復跟著 Claude 出現
                Store.Log($"啟動 {Store.Version}，{Environment.OSVersion}，64 位程序 = {Environment.Is64BitProcess}");
                System.Windows.Forms.Application.EnableVisualStyles();

                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (_, e) =>
                {
                    Store.Log("介面異常: " + e.Exception);
                    e.Handled = true;
                    if (IsRenderThreadFailure(e.Exception)) RenderRecovery.Restart();
                };

                // WebView2 執行時：Windows 11 自帶；老的 Windows 10 可能沒有，指引去微軟官網裝
                string version;
                try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
                catch { version = null; }
                if (string.IsNullOrEmpty(version))
                {
                    if (MessageBox.Show(Store.AppName + " 需要系統元件「Microsoft Edge WebView2 執行時」（Windows 11 自帶）。\n\n要現在開啟微軟官網下載嗎？",
                        Store.AppName, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                        Process.Start(new ProcessStartInfo(WebView2Download) { UseShellExecute = true });
                    return;
                }
                Store.Log("WebView2 執行時 " + version);
                var freshInstall = isLeader && !File.Exists(Path.Combine(Store.Data, "settings.json"));
                Store.LoadSettings();
                Store.LoadApp();   // 所有桌寵共用的設定；第一次從原來第一隻的設定裡搬過來
                if (firstMode != null && !Store.Settings.ContainsKey("mode")) { Store.Settings["mode"] = firstMode; Store.SaveSettings(); }
                if (isLeader && !Store.HasRunMode) ChooseRunMode(freshInstall, Array.IndexOf(args, Ensure.ByClaudeArg) >= 0);

                app.Startup += async (_, __) =>
                {
                    try
                    {
                        var env = await CoreWebView2Environment.CreateAsync(null, Store.WebViewDir);
                        var pet = new Pet(env) { LeaderLock = leader };
                        pet.Start();
                        if (isLeader)   // 把名單上別的幾隻也叫出來
                            foreach (var id in Store.Roster()) if (id != Store.PetId && !Pet.PetRunning(id)) Pet.LaunchPet(id);
                    }
                    catch (Exception e)
                    {
                        Store.Log("啟動失敗: " + e);
                        MessageBox.Show(Store.AppName + " 啟動失敗：\n" + e.Message, Store.AppName);
                        app.Shutdown();
                    }
                };
                app.Exit += (_, __) => Store.FlushSettings();   // 還沒寫進檔案的大小、位置（SaveSettingsSoon）
                app.Run();
                // 負責人寫的 pet.pid：還是自己的才刪（交接後是下一任的）
                try { var pidFile = Path.Combine(Store.State, "pet.pid"); if (Store.ReadText(pidFile) == Process.GetCurrentProcess().Id.ToString()) File.Delete(pidFile); } catch { }
            }
        }
    }
}
