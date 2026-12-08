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
        // ---------------- 快速鍵隱藏 ----------------
        // 全域快速鍵（預設 Ctrl+Alt+P）：按一下藏起來，再按一下出來；按兩下系統匣圖示也能叫出來。藏著時 AI 工作也不出來，重開恢復顯示
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        const int HotKeyId = 0x4350;
        static readonly (string id, string label, uint vk)[] HotkeyChoices = { ("p", "Ctrl+Alt+P", 0x50), ("h", "Ctrl+Alt+H", 0x48) };
        static string HideHotkey => Store.App.TryGetValue("hideHotkey", out var v) && v is string s ? s : "p";   // 所有桌寵共用
        static string HotkeyLabel => HotkeyChoices.FirstOrDefault(h => h.id == HideHotkey).label;
        bool userHidden, hotkeyFailed;
        void RegisterHideHotKey()
        {
            if (hwnd == IntPtr.Zero || !isLeader) return;   // 只有負責人註冊：按了經 PetHub 叫大家一起藏 / 出來
            UnregisterHotKey(hwnd, HotKeyId);
            hotkeyFailed = false;
            var choice = HotkeyChoices.FirstOrDefault(h => h.id == HideHotkey);
            if (choice.id == null) return;
            hotkeyFailed = !RegisterHotKey(hwnd, HotKeyId, 0x0001 | 0x0002 | 0x4000, choice.vk);   // Alt | Ctrl | 不連發
            if (hotkeyFailed) Store.Log($"快速鍵 {choice.label} 註冊失敗（被別的程式佔用了）");
        }
        /// <summary>視窗訊息先過這裡（DirectHost.MessageHook）：返回 true = 處理掉了</summary>
        bool HotKeyHook(int msg, IntPtr wParam)
        {
            if (msg != 0x0312 || wParam.ToInt32() != HotKeyId) return false;   // WM_HOTKEY
            HubToggle();
            return true;
        }
        /// <summary>藏起來 / 叫出來是大家一起的：請負責人發給每一隻（負責人自己也收到，見 HubSignal）</summary>
        void SetUserHidden(bool hidden)
        {
            if (hub != null) hub.Request(hidden ? "hide" : "show");
            else ApplyHidden(hidden);
        }
        void ApplyHidden(bool hidden)
        {
            userHidden = hidden;
            SetConcealed(hidden);
        }

        /// <summary>按兩下系統匣：藏著就叫出來，位置不動</summary>
        void ShowAgain()
        {
            SetUserHidden(false);   // 多開的幾隻也一起叫出來
        }

        public void Recenter()
        {
            StopMotion(false);
            ResetFollowOffsets();   // 回到 Claude 視窗右下角的預設位置
            if (userHidden) SetUserHidden(false);   // 快速鍵藏起來的：一起恢復（包括動畫）
            SetConcealed(false);
        }
    }
}
