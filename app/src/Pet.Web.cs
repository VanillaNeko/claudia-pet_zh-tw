using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 和網頁打交道 ----------------
        public void Js(string code)
        {
            try { web?.CoreWebView2?.ExecuteScriptAsync(code); } catch (Exception e) { Store.Log("JS 出錯: " + e.Message); }
        }
        public async Task<string> Eval(string code)
        {
            try { return web?.CoreWebView2 == null ? "null" : await web.CoreWebView2.ExecuteScriptAsync(code); }
            catch { return "null"; }
        }
        public void Reload() { ready = false; web?.CoreWebView2?.Reload(); }
        public static string Q(string s) => Store.Json.Serialize(s);

        /// <summary>讀取 Claude 外掛寫入 state 目錄的狀態和額度，有變化就交給網頁</summary>
        void Poll()
        {
            LeaderTick();   // 負責人的活不看自己的網頁好沒好：別的幾隻的卡片不能跟著停更（2026-11-27 Codex 複審）
            if (!ready) return;
            // Claudia 只有 Claude 一個角色：外掛寫 claude-state.json（當前動作）、claude-quota.json（額度）、
            // claude-sessions.json 是仍在執行的舊外掛寫的多工作階段狀態。
            const string id = "claude";
            foreach (var kind in new[] { "state", "quota", "sessions" })
            {
                var file = Path.Combine(Store.State, $"{id}-{kind}.json");
                FileInfo fi;
                try { fi = new FileInfo(file); if (!fi.Exists || fi.Length > 1_000_000) continue; } catch { continue; }
                var stamp = fi.LastWriteTimeUtc.Ticks + ":" + fi.Length;
                var key = id + "-" + kind;
                if (stamps.TryGetValue(key, out var old) && old == stamp) continue;
                if (kind == "state" && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalMinutes > 10) { stamps[key] = stamp; continue; }  // 只認 10 分鐘內的
                var value = Store.ReadJson(file);
                if (value == null) continue;   // 可能正被另一邊寫一半，下次再讀
                stamps[key] = stamp;
                var json = Store.Json.Serialize(value);
                if (Paused) continue;
                if (kind == "sessions") { Js($"setSessions({Q(id)}, {json})"); continue; }
                if (kind == "state")
                {
                    NoticeFromState(value);
                    Js($"applyCharState({Q(id)}, {json})");
                }
                else Js($"setQuota({Q(id)}, {json}, {new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds()})");   // 帶上修改時間：網頁據此標「多久前的資料」
            }
            ApplyLayer();
        }
    }
}
