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

        /// <summary>拿掉的功能留下的東西（2026-12-21）：以前接入的桌面端 MCP 撤掉（不然 Claude 桌面端每次開啟都來叫一次）；
        /// 多開名單、執行方式這兩個小檔案刪掉。多開的其他幾隻的資料（資料目錄的 pets\）不動，要清自己刪</summary>
        static void DropRemovedFeatures()
        {
            try { var msg = Pet.RemoveMcp(); if (msg != null) Store.Log(msg); }
            catch (Exception e) { Store.Log("撤掉桌面端 MCP 沒成: " + e.Message); }
            foreach (var f in new[] { "pets.json", "run.json" })
                try { File.Delete(Path.Combine(Store.Data, f)); } catch { }
        }

        // [STAThread] 必須緊挨著 Main：WPF 和 WebView2 都要求主執行緒是 STA（中間插了別的函式，Main 就成了 MTA，啟動報 RPC_E_CHANGED_MODE）
        [STAThread]
        static void Main(string[] args)
        {
            // 最先掛上：開視窗之前的步驟出錯也要留下記錄（2026-12-09）
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Store.Log("崩潰: " + e.ExceptionObject);
            // 給 Claude Code 外掛用的入口：不開視窗，做完就走
            if (Array.IndexOf(args, "--ensure") >= 0) { Store.Log("--ensure：" + Ensure.Run()); return; }
            if (Array.IndexOf(args, "--whoami") >= 0) { SessionWindow.WhoAmI(); return; }   // 外掛問：這個工作階段開在哪個視窗裡（見 SessionWindow）
            // 桌面端 MCP 拿掉了（2026-12-21）：還沒撤掉接入的桌面端來叫時什麼都不做（啟動時會撤掉，見下面）
            if (Array.IndexOf(args, "--mcp") >= 0) return;
            // 接入 / 撤銷（安裝、解除安裝指令碼用；設定頁裡點按鈕走的是同一套）：--connect plugin|all、--disconnect plugin|mcp|all。
            // 撤銷 all 時順便撤掉以前接入的桌面端 MCP
            foreach (var (flag, install) in new[] { ("--connect", true), ("--disconnect", false) })
            {
                var i = Array.IndexOf(args, flag);
                if (i < 0) continue;
                var what = i + 1 < args.Length ? args[i + 1] : "all";
                Directory.CreateDirectory(Store.Data);
                foreach (var t in what == "all" ? (install ? new[] { "plugin" } : new[] { "plugin", "mcp" }) : new[] { what })
                {
                    string msg;
                    try
                    {
                        if (t == "plugin") msg = Pet.SetPlugin(install);
                        else if (t == "mcp" && !install) msg = Pet.RemoveMcp() ?? "桌面端 MCP 沒有接入，不用撤銷。";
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
            if (!RenderRecovery.WaitForParent(args)) return;
            using (var instance = Pet.TakeInstanceLock())   // 單執行個體：已經在跑就請那一隻出來（藏著的話），這次不開
            {
                if (instance == null) { Pet.SignalShow(); return; }

                Directory.CreateDirectory(Store.Data);
                Store.MigrateOldData();
                RenderRecovery.Started();
                try { File.Delete(Pet.UserQuitFlag); } catch { }   // 開啟了：外掛又可以叫她出來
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
                Store.LoadSettings();
                Store.LoadApp();   // 程式層級的設定（app.json）；第一次從 settings.json 裡搬過來
                DropRemovedFeatures();

                app.Startup += async (_, __) =>
                {
                    try
                    {
                        var env = await CoreWebView2Environment.CreateAsync(null, Store.WebViewDir);
                        var pet = new Pet(env);
                        pet.Start();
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
                try { File.Delete(Path.Combine(Store.State, "pet.pid")); } catch { }
            }
        }
    }
}
