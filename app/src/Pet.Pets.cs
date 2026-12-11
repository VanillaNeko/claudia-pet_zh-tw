using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Claudia
{
    sealed partial class Pet : IPetHubHost
    {
        // ---------------- 待在哪：Claude 視窗裡 / 桌面上 ----------------
        // 照 dsh-pet 的桌面模式：桌面上的那隻始終置頂，活動範圍是所在顯示器的工作區（不進工作列）；「跟著 Claude」時 Claude 關了一樣跟著退出。
        // 每隻各選各的，記在自己的設定裡（mode = "desktop" / 沒有）。具體怎麼擺見 Pet.Follow.cs 的 DesktopPlace
        static bool OnDesktop => Store.Settings.TryGetValue("mode", out var v) && v as string == "desktop";

        void SetMode(bool desktop)
        {
            if (hwnd == IntPtr.Zero || OnDesktop == desktop) return;
            Store.Settings["mode"] = desktop ? "desktop" : "claude"; Store.SaveSettings();
            Store.Log(desktop ? "改成待在桌面上" : "改成待在 Claude 視窗裡");
            SwitchArea(WantDesktop());   // 獨立執行、Claude 又沒開時，選了 Claude 視窗也先待在桌面上
            hub?.Report();
        }

        /// <summary>真正換地方（不改設定）：SetMode 和 CheckRunMode 都走這裡</summary>
        void SwitchArea(bool desktop)
        {
            if (desktopMode == desktop || hwnd == IntPtr.Zero) return;
            StopWalk(null); StopMotion(false);
            desktopMode = desktop;
            shownInClaude = false; lastClaude = null;
            if (!desktop)
            {
                Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
            PlaceHome();
            UpdateFollowMark();   // 切到桌面上就撕掉「跟著 Claude」的標記
            UpdatePageHidden();
        }

        // ---------------- 多開 ----------------
        // 每隻平級，都經過 PetHub（誰是負責人、怎麼交接見 PetHub.cs 開頭）
        /// <summary>預設位置按編號錯開，免得幾隻疊在一起（只是位置，和誰是負責人無關）</summary>
        static int PetIndex => Store.IsMain ? 0 : int.TryParse(Store.PetId, out var n) ? Math.Max(1, n - 1) : 1;
        const int StaggerX = 190;

        public static bool LaunchPet(string id, string mode = null, string join = null)
        {
            try
            {
                var exe = Process.GetCurrentProcess().MainModule.FileName;
                var p = Process.Start(new ProcessStartInfo(exe, "--pet " + id + (mode == null ? "" : " --mode " + mode) + (join == null ? "" : " --join " + join))
                    { UseShellExecute = false, WorkingDirectory = Store.Install });
                if (p == null) return false;
                p.Dispose();
                return true;
            }
            catch (Exception e) { Store.Log($"沒能叫出 {id} 號: " + e.Message); return false; }
        }

        IPetHub hub;
        bool leaving, isLeader;
        /// <summary>負責人鎖：Program 啟動時搶到了就交進來；接手時自己搶。要在介面執行緒上拿、上面放（互斥量歸執行緒所有）</summary>
        public Mutex LeaderLock;

        static string InstanceMutex(string id) => Ensure.MutexName + "-pet-" + id;
        /// <summary>每隻一把鎖：這個編號是不是已經有一隻在跑</summary>
        public static bool PetRunning(string id)
        {
            try { using (Mutex.OpenExisting(InstanceMutex(id))) return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }
        }
        public static Mutex TakeInstanceLock(string id)
        {
            var m = new Mutex(true, InstanceMutex(id), out var mine);
            if (mine) return m;
            m.Dispose(); return null;
        }
        /// <summary>揮手再走（退出、被送走、大家一起走）</summary>
        void Leave()
        {
            if (leaving) return;
            leaving = true;
            Js("farewell(null, 2000)");
            After(2000, Quit);
        }

        /// <summary>claudia-pet --quit 之類請大家一起走（以前的「全部退出」事件），交給負責人</summary>
        public void RequestQuit() => hub?.Request("quitAll");

        /// <summary>設定頁「位置與多開」用：現在有哪幾只、各叫什麼、待在哪</summary>
        List<Dictionary<string, object>> PetList() => hub?.Roster(Store.PetId) ?? new List<Dictionary<string, object>>();

        void RenameSelf(string name)
        {
            const string cid = "claude";
            name = (name ?? "").Trim();
            if (name.Length > 20) name = name.Substring(0, 20);
            if (name == "") Store.Names.Remove(cid); else Store.Names[cid] = name;
            Store.SaveSettings();
            RefreshCharacterName(cid);
            var shown = Characters().FirstOrDefault(x => x.id == cid).name;
            if (shown != null) Js($"setName({Q(cid)}, {Q(shown)})");
            hub?.Report();
        }

        /// <summary>設定頁發來的 {cmd:"pet", id, action, value}：改自己的名字 / 待在哪直接改，別的都交給負責人</summary>
        void HandlePetCommand(Dictionary<string, object> msg)
        {
            var action = msg.TryGetValue("action", out var a) ? a as string : null;
            var value = msg.TryGetValue("value", out var v) ? v as string : null;
            var id = msg.TryGetValue("id", out var i) ? i as string : null;
            if (action == "add") hub?.Request("add", value: value == "desktop" ? "desktop" : "claude");
            else if ((action == "mode" || action == "rename") && id == Store.PetId) HubApply(action, value);
            else if (action == "mode" || action == "rename" || action == "dismiss") hub?.Request("pet", id, action, value);
        }

        // ---- PetHub 回呼 ----
        public Dictionary<string, object> HubInfo() => new Dictionary<string, object>
        {
            ["name"] = Store.Names.TryGetValue("claude", out var n) ? n as string ?? "" : "", ["mode"] = OnDesktop ? "desktop" : "claude",
        };
        public void HubApply(string action, string value)
        {
            if (action == "mode") SetMode(value == "desktop");
            else if (action == "rename") RenameSelf(value);
            else if (action == "dismiss") Leave();
        }
        public void HubRosterChanged() => PushSettings();
        /// <summary>請求沒成：設定頁底部說一聲，再整頁重新整理一次（「再來一隻」之類按了以後變灰的按鈕恢復可點）</summary>
        public void HubNotice(string text) { settings?.Notice(text); PushSettings(); }
        public void HubSignal(string what)
        {
            if (what == "hide") ApplyHidden(true);
            else if (what == "show") { ApplyHidden(false); SetConcealed(false); }
            else if (what == "quit") Leave();
        }
        /// <summary>共用設定（快速鍵、通知、滑鼠穿透）重讀一遍、照著來</summary>
        public void HubAppChanged()
        {
            Store.LoadApp();
            if (Host != null) Host.ForcePassThrough = concealed || ClickThrough;
            UpdateDeskLayer();   // 待在桌面上時的層級
            if (isLeader) RegisterHideHotKey();
            PushWeather();   // 天氣開關變了，或負責人剛問到新的天氣
            PushSettings();
        }
        /// <summary>不是負責人時：負責人發來的工作階段狀態（變化，或者剛連上時的完整一份）</summary>
        public void HubSessions(List<Dictionary<string, object>> states) => ReceiveSessions(states);
        public bool HubLaunch(string id, string mode, string join) => LaunchPet(id, mode, join);
        public bool HubRunning(string id) => PetRunning(id);
        public bool HubLeaving() => leaving;
        public void HubToggle() => SetUserHidden(!userHidden);
        /// <summary>從選單退出過（最後一隻也走了、全部退出）：之後 Claude 先不把她叫出來，見 Ensure.Run</summary>
        public void HubUserQuit() { try { File.WriteAllText(UserQuitFlag, ""); } catch { } }
        /// <summary>負責人自己要走：先交出去，再揮手</summary>
        public void HubLeaveSelf() { GiveUpLeading(); Leave(); }
        public void HubMainLost() { leaving = true; Quit(); }
        public void Post(Action a) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(a);
        public void Later(int ms, Action a) => After(ms, a);
    }
}
