using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 跟著 Claude 視窗 ----------------
        // 她待在 Claude 桌面端的視窗裡：緊貼在它上方一層、但不置頂，別的程式蓋住 Claude 時也蓋住她；
        // Claude 最小化 / 收進系統匣時移到螢幕外；Claude 關了就退出（由 Claude Code 外掛或桌面端 MCP 拉起，下次開啟 Claude 會再出來）。
        // 「獨立執行」（Store.Standalone）時不退出：看不到 Claude 視窗就先待在桌面上，Claude 視窗出來了再回去（CheckRunMode）。
        // 位置按「離 Claude 視窗右下角多遠」記：Claude 視窗挪動、改大小，她跟著走；拖到視窗外鬆手會被推回視窗裡。
        // 找 Claude 主視窗時只認有標題的 Chrome_WidgetWin_1：Process.MainWindowHandle 有時會拿到 Claude 留下的空白陰影視窗（SysShadow）。
        const int DefaultOffRight = 40, DefaultOffBottom = 100;
        static int HomeOffRight => DefaultOffRight + PetIndex * StaggerX;   // 多開的幾隻預設往左錯開
        int offRight = HomeOffRight, offBottom = DefaultOffBottom;
        Native.RECT? lastClaude;
        bool shownInClaude, dragging;
        IntPtr claudeHwnd = IntPtr.Zero;
        HashSet<uint> claudePids = new HashSet<uint>();
        DateTime pidsAt = DateTime.MinValue, claudeSeenAt = DateTime.MinValue;
        DateTime followSince = DateTime.UtcNow;
        bool wasStandalone;

        /// <summary>現在看不到 Claude 視窗：沒開，或者開著但收進了系統匣（最小化不算：最小化時她照舊跟著藏起來）</summary>
        bool ClaudeAway() => claudePids.Count == 0 || claudeHwnd == IntPtr.Zero
            || !Native.IsWindowVisible(claudeHwnd) && !FollowNative.IsIconic(claudeHwnd);

        /// <summary>該待在哪：選了桌面就桌面；獨立執行時，選了 Claude 視窗但現在看不到 Claude，先待在桌面上（不改存著的設定）</summary>
        bool WantDesktop() => OnDesktop || Store.Standalone && ClaudeAway();

        /// <summary>每秒一次：執行方式被別的那隻或設定頁改了、Claude 開了或關了，就換地方</summary>
        void CheckRunMode()
        {
            var standalone = Store.Standalone;
            if (standalone != wasStandalone)
            {
                wasStandalone = standalone;
                // 改回「跟著 Claude」時從現在起重新計時：Claude 沒開的話 30 秒後再走，不是馬上就走
                if (!standalone) { followSince = DateTime.UtcNow; claudeSeenAt = DateTime.MinValue; }
                Store.Log(standalone ? "執行方式：獨立執行" : "執行方式：跟著 Claude");
                PushSettings();
            }
            var desk = WantDesktop();
            if (desk != desktopMode) SwitchArea(desk);
        }

        void StartFollow()
        {
            Every(TimeSpan.FromMilliseconds(100), FollowTick);
            // 切換視窗時 Claude 被啟用，系統會把它提到最上面、壓住桌寵，等下一次 FollowTick（最多 0.1 秒）才擺回來：
            // 別的視窗蓋過又移開、點回 Claude 時她會消失一下再出現（2026-11-07 使用者說「視窗覆蓋的時候會閃」，實測壓在下面約 60 ms）。
            // 前景換了不一定馬上提：Claude 是在啟用之後才把自己提到最上面的（實測前景事件到時它還沒動）。
            // 所以前景一換，接下來 0.5 秒由背景執行緒每 1 毫秒查一次，被壓住就擺回去：按介面執行緒每幀查（16 毫秒一次）實測仍壓住 10–30 毫秒。
            // 背景執行緒只調 Windows 的視窗函式，擺位置用 SWP_ASYNCWINDOWPOS（不等介面執行緒處理完）；平時不跑，只在切換視窗後跑 0.5 秒
            foregroundHook = FollowNative.OnForeground(() =>
            {
                // 桌面模式：前景換了就重擺層級（被別的置頂視窗擠下去時釘回來、不置頂時讓到新前景視窗後面、剛進獨佔全螢幕時讓開）。
                // 回呼在介面執行緒上（WINEVENT_OUTOFCONTEXT）；新視窗有時啟用後才把自己提上來，0.3 秒後再擺一次
                if (desktopMode) { UpdateDeskLayer(); After(300, UpdateDeskLayer); }
                guardUntil = Environment.TickCount + 500;
                if (System.Threading.Interlocked.Exchange(ref guarding, 1) == 1) return;   // 已經在查了，延長時間就行
                new System.Threading.Thread(GuardLayer) { IsBackground = true, Name = "layer-guard" }.Start();
            });
        }
        IntPtr foregroundHook;
        volatile int guardUntil;
        int guarding;
        void GuardLayer()
        {
            FollowNative.timeBeginPeriod(1);   // Sleep(1) 真的睡 1 毫秒左右（預設可能 15 毫秒）
            try
            {
                while (unchecked(Environment.TickCount - guardUntil) <= 0)
                {
                    IntPtr pet = hwnd, claude = claudeHwnd;
                    if (shownInClaude && !concealed && !desktopMode && pet != IntPtr.Zero && claude != IntPtr.Zero) FollowNative.PlaceAbove(pet, claude, true);
                    System.Threading.Thread.Sleep(1);
                }
            }
            catch (Exception e) { Store.Log("層級守護出錯: " + e.Message); }
            finally { FollowNative.timeEndPeriod(1); System.Threading.Interlocked.Exchange(ref guarding, 0); }
        }

        /// <summary>讀上次拖到的位置（離 Claude 右下角多遠）。視窗第一次擺進 Claude（PlaceInClaude）之前就要讀，不然啟動時按預設位置擺</summary>
        bool offsetsLoaded;
        void LoadFollowOffsets()
        {
            if (offsetsLoaded) return;
            offsetsLoaded = true;
            if (Store.Settings.TryGetValue("follow", out var f) && f is Dictionary<string, object> d)
            {
                if (d.TryGetValue("right", out var r)) offRight = Convert.ToInt32(r);
                if (d.TryGetValue("bottom", out var b)) offBottom = Convert.ToInt32(b);
            }
        }

        void FollowTick()
        {
            if (hwnd == IntPtr.Zero) return;
            var now = DateTime.UtcNow;
            // 拖著、飛著的時候先不找 Claude 程序：要列一遍所有程序，介面執行緒會卡一下，拖曳時就是忽快忽慢、鬆手判斷晚（2026-11-27）。
            // 放下後馬上補上；Claude 關了要退出的判斷最多晚這麼一會兒
            if ((now - pidsAt).TotalSeconds >= 1 && !dragging && !flying)
            {
                pidsAt = now;
                claudePids = FollowNative.ClaudeAppPids();
                claudeHwnd = claudePids.Count > 0 ? FollowNative.FindClaudeMain(claudePids) : IntPtr.Zero;
                CheckRunMode();
            }
            if (claudePids.Count > 0) claudeSeenAt = now;
            else if (!Store.Standalone)   // 獨立執行：Claude 關了也不走
            {
                // 開著時看不到 Claude 了：等 2 秒確認是真的關了（更新重啟也算關），再退出；從一開始就沒看到 Claude，等 30 秒
                var never = claudeSeenAt == DateTime.MinValue;
                if ((now - (never ? followSince : claudeSeenAt)).TotalSeconds > (never ? 30 : 2))
                {
                    Store.Log(never ? "沒找到 Claude 桌面端，" + Store.AppName + " 退出" : "Claude 關了，" + Store.AppName + " 跟著退出");
                    Quit();
                    return;
                }
            }

            WatchClaudeMoves();
            FollowPlace();
            UpdateFollowMark();
        }

        /// <summary>視窗上貼「我跟著哪個 Claude 視窗」：跟同一個 Claude 的桌寵認得彼此，排成一組（見 ZOrderRule.InClaudeStack）。
        /// 藏起來、不在 Claude 裡（挪到螢幕外、切到桌面上）就撕掉，換了 Claude 視窗就換。只在變了的時候動</summary>
        IntPtr markedFor;
        void UpdateFollowMark()
        {
            if (hwnd == IntPtr.Zero) return;
            var want = shownInClaude && !concealed && !desktopMode ? claudeHwnd : IntPtr.Zero;
            if (want == markedFor) return;
            markedFor = want;
            FollowNative.Mark(hwnd, want);
        }

        // Claude 視窗被拖曳、改大小時，系統每挪一下就發一次「位置變了」。原來只靠每 0.1 秒查一次，
        // 她是一格一格跳著跟的（2026-11-10 使用者說視窗跟隨「一卡一卡」）。現在一收到通知就擺。
        // 只掛在 Claude 主視窗所在的程序上：掛全系統的話連滑鼠移動都會報。0.1 秒一次的檢查照舊，兜住漏掉的情況
        IntPtr moveHook;
        uint moveHookPid;
        void WatchClaudeMoves()
        {
            uint pid = 0;
            if (claudeHwnd != IntPtr.Zero) Native.GetWindowThreadProcessId(claudeHwnd, out pid);
            if (pid == moveHookPid) return;
            if (moveHook != IntPtr.Zero) { FollowNative.Unhook(moveHook); moveHook = IntPtr.Zero; }
            moveHookPid = pid;
            if (pid == 0) return;
            moveHook = FollowNative.OnLocation(pid, h => { if (h == claudeHwnd && !desktopMode) FollowPlace(); });
            if (moveHook == IntPtr.Zero) Store.Log("沒能掛上 Claude 視窗的移動通知，仍按 0.1 秒一次跟隨");
        }

        /// <summary>按 Claude 視窗現在的位置把她擺好：定時檢查和 Claude 視窗挪動時都走這裡</summary>
        void FollowPlace()
        {
            if (hwnd == IntPtr.Zero) return;
            if (desktopMode) { DesktopPlace(); return; }
            Native.GetWindowRect(hwnd, out var pr);
            int w = pr.Right - pr.Left, h = pr.Bottom - pr.Top;
            if (!ClaudeRect(out var c))
            {
                StopMotion(false);
                if (shownInClaude || pr.Left > -5000) { Native.MoveTo(hwnd, -10000, -10000); shownInClaude = false; UpdatePageHidden(); }
                return;
            }
            if (dragging || flying) { UpdateMotionGeometry(); return; }   // 你在拖：隨你

            var changed = lastClaude == null || !Same(lastClaude.Value, c);
            int x, y;
            if (!shownInClaude || changed) { x = c.Right - w - offRight; y = c.Bottom - h - offBottom; }
            else { x = pr.Left; y = pr.Top; }
            ClampToArea(c, w, h, ref x, ref y);
            if (x != pr.Left || y != pr.Top) Native.MoveTo(hwnd, x, y);
            lastClaude = c;
            var wasShown = shownInClaude;
            shownInClaude = true;
            if (!wasShown) UpdatePageHidden();
            // 藏起來時不排層級：視窗只是全透明，系統仍當它看得見，幾隻一起藏著時會互相當成「別的視窗」來回插隊
            // （2026-11-27 Codex 複審）。藏著時看不見也點不到，不用排；出來後下一次照常排
            if (!concealed) FollowNative.PlaceAbove(hwnd, claudeHwnd);
        }

        static bool Same(Native.RECT a, Native.RECT b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

        /// <summary>Claude 主視窗在螢幕上、沒最小化時給出它的範圍（不含系統畫的陰影）</summary>
        bool ClaudeRect(out Native.RECT r)
        {
            r = default;
            if (claudeHwnd == IntPtr.Zero || !Native.IsWindowVisible(claudeHwnd) || FollowNative.IsIconic(claudeHwnd)) return false;
            if (FollowNative.DwmGetWindowAttribute(claudeHwnd, 9, out r, Marshal.SizeOf(typeof(Native.RECT))) == 0) return r.Right > r.Left;
            return Native.GetWindowRect(claudeHwnd, out r) && r.Right > r.Left;
        }

        /// <summary>啟動時 / 回到預設位置：視窗一出來就直接擺進 Claude 視窗（找不到 Claude 就先放螢幕外），不先在別處閃一下</summary>
        void PlaceInClaude()
        {
            LoadFollowOffsets();
            pidsAt = DateTime.UtcNow;
            claudePids = FollowNative.ClaudeAppPids();
            claudeHwnd = claudePids.Count > 0 ? FollowNative.FindClaudeMain(claudePids) : IntPtr.Zero;
            Native.GetWindowRect(hwnd, out var pr);
            int w = pr.Right - pr.Left, h = pr.Bottom - pr.Top;
            if (!ClaudeRect(out var c)) { Native.MoveTo(hwnd, -10000, -10000); shownInClaude = false; return; }
            int x = c.Right - w - offRight, y = c.Bottom - h - offBottom;
            ClampToArea(c, w, h, ref x, ref y);
            Native.MoveTo(hwnd, x, y);
            lastClaude = c; shownInClaude = true;
            if (!concealed) FollowNative.PlaceAbove(hwnd, claudeHwnd);
        }

        /// <summary>拖完鬆手：拖出 Claude 視窗就推回來，並記下離右下角多遠（下次啟動、Claude 視窗挪了都按這個位置）</summary>
        void SaveFollowOffsets()
        {
            if (!ClaudeRect(out var c)) return;
            Native.GetWindowRect(hwnd, out var pr);
            int w = pr.Right - pr.Left, h = pr.Bottom - pr.Top;
            int x = pr.Left, y = pr.Top;
            ClampToArea(c, w, h, ref x, ref y);
            if (x != pr.Left || y != pr.Top) Native.MoveTo(hwnd, x, y);
            offRight = c.Right - (x + w); offBottom = c.Bottom - (y + h);
            lastClaude = c;
            Store.Settings["follow"] = new Dictionary<string, object> { ["right"] = offRight, ["bottom"] = offBottom };
            Store.SaveSettingsSoon();   // 縮放動畫每一幀都會來，停下再寫
        }

        void ResetFollowOffsets()
        {
            if (desktopMode) { Store.Settings.Remove("desk"); Store.SaveSettings(); PlaceOnDesktop(); return; }
            offRight = HomeOffRight; offBottom = DefaultOffBottom;
            Store.Settings.Remove("follow"); Store.SaveSettings();
            PlaceInClaude();
        }

        // ---------------- 待在桌面上 ----------------
        // 照 dsh-pet 的桌面模式：始終置頂；活動範圍是她所在那塊顯示器的工作區（不含工作列），拖著她時按滑鼠所在的顯示器算，
        // 這樣能拖到另一塊螢幕上，鬆手後就在那塊螢幕裡飛和落地。位置按螢幕上的絕對畫素記（settings 的 desk）。
        // 置頂會被別的置頂視窗擠掉（dsh-pet 的 topmost-watchdog.js 記過這個現場），所以每 5 秒重新釘一次：不挪、不搶焦點
        volatile bool desktopMode;
        DateTime deskLayerAt = DateTime.MinValue;
        int deskLayerChecks;
        string lastCoveredBy;

        /// <summary>她能活動的範圍：視窗模式是 Claude 視窗，桌面模式是顯示器工作區</summary>
        bool AreaRect(out Native.RECT r) => desktopMode ? FollowNative.WorkArea(hwnd, dragging, out r) : ClaudeRect(out r);

        // 視窗比人物大（頭頂留著氣泡，左右給動作留空：派任務的小布偶會跑到人物兩邊，2026-11-24 視窗從 260 加寬到 330，11-26 再加到 380）。
        // 碰邊、走到邊、夾回看得見的地方都按人物本體算，不按視窗邊，不然人離螢幕邊還空著一截就被彈回來（同 Linux 版 body_margins）。
        // 本體 = 網頁報來的能點到的區域裡最大的那塊；拖曳、飛行時用開始那一刻的，免得邊界跟著氣泡變來變去
        (int l, int t, int r)? motionMargins;
        (int l, int t, int r) BodyMargins()
        {
            if ((dragging || flying) && motionMargins.HasValue) return motionMargins.Value;
            if (Host == null || hitRects == null || pageW <= 0) return (0, 0, 0);
            double[] best = null;
            foreach (var o in hitRects)
            {
                if (!(o is object[] a) || a.Length != 4) continue;
                double[] v;
                try { v = new[] { Convert.ToDouble(a[0]), Convert.ToDouble(a[1]), Convert.ToDouble(a[2]), Convert.ToDouble(a[3]) }; } catch { continue; }
                if (best == null || v[2] * v[3] > best[2] * best[3]) best = v;
            }
            if (best == null) return (0, 0, 0);
            var z = Host.Width / pageW;   // 畫布畫素 → 視窗物理畫素（同 UpdateHitRects）
            return (Math.Max(0, (int)Math.Round(best[0] * z)), Math.Max(0, (int)Math.Round(best[1] * z)),
                    Math.Max(0, (int)Math.Round(Host.Width - (best[0] + best[2]) * z)));
        }
        /// <summary>把視窗左上角夾進 a：人物本體不出 a 的左、上、右邊；腳底站在 a 的底邊上（名牌、額度要看得見）</summary>
        void ClampToArea(Native.RECT a, int w, int h, ref int x, ref int y)
        {
            var (ml, mt, mr) = BodyMargins();
            x = Math.Max(a.Left - ml, Math.Min(x, Math.Max(a.Left - ml, a.Right - w + mr)));
            y = Math.Max(a.Top - mt, Math.Min(y, Math.Max(a.Top - mt, a.Bottom - h)));
        }

        void PlaceHome() { if (desktopMode) PlaceOnDesktop(); else PlaceInClaude(); }

        void DesktopPlace()
        {
            if (dragging || flying) { UpdateMotionGeometry(); return; }
            if (!shownInClaude) { PlaceOnDesktop(); UpdatePageHidden(); }
            else if (!walking && AreaRect(out var a) && Native.GetWindowRect(hwnd, out var pr))
            {
                // 解析度、工作列位置變了，或者那塊螢幕拔掉了：夾回看得見的地方
                int w = pr.Right - pr.Left, h = pr.Bottom - pr.Top, x = pr.Left, y = pr.Top;
                ClampToArea(a, w, h, ref x, ref y);
                if (x != pr.Left || y != pr.Top) Native.MoveTo(hwnd, x, y);
            }
            // 層級由全螢幕通知和前景切換來擺（Pet.Fullscreen）；另外每秒看一眼該不該讓開：網頁裡點影片全螢幕、F11 時前景視窗沒換，
            // 系統工作列不在（MyDockFinder 之類）時全螢幕通知也不一定來。只量一下前景視窗，變了才動層級
            // 拖著、飛著時先不查（要從她往上翻一遍視窗，介面執行緒會頓一下，拖曳就忽快忽慢；放下後馬上補上，2026-11-27）
            if ((DateTime.UtcNow - deskLayerAt).TotalSeconds >= 1 && !dragging && !flying)
            {
                deskLayerAt = DateTime.UtcNow;
                if (ShouldYield() != yielding || !appBarOn && ++deskLayerChecks % 5 == 0) UpdateDeskLayer();   // 全螢幕通知登記失敗：每 5 秒再釘一次置頂
                else if (!yielding && !concealed && DeskLayer != "normal" && (Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) & 0x8 /* WS_EX_TOPMOST */) == 0)
                {
                    // 該在最上面卻不是置頂了（11-26 使用者：退出 PPT 放映後她被蓋住）：記下當時前景是誰，再釘回去
                    Store.Log($"該置頂卻沒置頂（前景 {FullscreenNative.Describe(FullscreenNative.GetForegroundWindow())}），重新置頂");
                    UpdateDeskLayer();
                }
                // 排查（11-26 退出放映後被蓋住）：該在最上面時，有別人的視窗壓在她上面就記一筆，換了視窗才再記
                var over = !yielding && !concealed && DeskLayer != "normal" ? FullscreenNative.CoveredBy(hwnd) : null;
                if (over != lastCoveredBy) { lastCoveredBy = over; if (over != null) Store.Log("她被蓋住了：" + over); }
            }
        }

        /// <summary>啟動時 / 回到預設位置 / 剛改成桌面模式：擺到上次的位置；沒記過就放主螢幕右下角，站在工作列上面</summary>
        void PlaceOnDesktop()
        {
            if (hwnd == IntPtr.Zero) return;
            Native.GetWindowRect(hwnd, out var pr);
            int w = pr.Right - pr.Left, h = pr.Bottom - pr.Top, x, y;
            Native.RECT a;
            if (Store.Settings.TryGetValue("desk", out var dv) && dv is Dictionary<string, object> d && d.ContainsKey("x") && d.ContainsKey("y"))
            {
                x = Convert.ToInt32(d["x"]); y = Convert.ToInt32(d["y"]);
                if (!FollowNative.WorkAreaAt(x + w / 2, y + h / 2, out a)) return;
            }
            else
            {
                if (!FollowNative.WorkAreaAt(0, 0, out a, primary: true)) return;
                x = a.Right - w - HomeOffRight; y = a.Bottom - h;
            }
            ClampToArea(a, w, h, ref x, ref y);
            Native.MoveTo(hwnd, x, y);
            shownInClaude = true;
            UpdateDeskLayer();
        }

        /// <summary>拖完鬆手、走完路、改完大小：夾回工作區裡，記下位置</summary>
        void SaveDeskPosition()
        {
            if (!AreaRect(out var a) || !Native.GetWindowRect(hwnd, out var pr)) return;
            int w = pr.Right - pr.Left, h = pr.Bottom - pr.Top, x = pr.Left, y = pr.Top;
            ClampToArea(a, w, h, ref x, ref y);
            if (x != pr.Left || y != pr.Top) Native.MoveTo(hwnd, x, y);
            Store.Settings["desk"] = new Dictionary<string, object> { ["x"] = x, ["y"] = y };
            Store.SaveSettingsSoon();   // 縮放動畫每一幀都會來，停下再寫
        }

        static class FollowNative
        {
            [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
            delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
            [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
            static WinEventProc foregroundProc;   // 留著引用：委託被回收後系統再回調會崩
            /// <summary>前景視窗換了就調 a（EVENT_SYSTEM_FOREGROUND；WINEVENT_OUTOFCONTEXT，自己程序的不算）</summary>
            public static IntPtr OnForeground(Action a)
            {
                foregroundProc = (_, __, ___, ____, _____, ______, _______) => { try { a(); } catch (Exception e) { Store.Log("前景切換處理出錯: " + e.Message); } };
                return SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, foregroundProc, 0, 0, 0x0000 | 0x0002);
            }
            static WinEventProc locationProc;     // 同上，留著引用；同一時間只掛一個
            /// <summary>程序 pid 裡有視窗挪動 / 改大小就調 a（EVENT_OBJECT_LOCATIONCHANGE，只要視窗本身的：游標、捲軸這些子物件不算）</summary>
            public static IntPtr OnLocation(uint pid, Action<IntPtr> a)
            {
                locationProc = (_, __, h, obj, child, ______, _______) =>
                {
                    if (obj != 0 || child != 0) return;   // OBJID_WINDOW、CHILDID_SELF
                    try { a(h); } catch (Exception e) { Store.Log("跟隨 Claude 視窗移動出錯: " + e.Message); }
                };
                return SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, locationProc, pid, 0, 0x0000 | 0x0002);
            }
            [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
            public static void Unhook(IntPtr hook) { try { UnhookWinEvent(hook); } catch { } }
            [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
            // 視窗標記：貼在自己視窗上的「我跟著哪個 Claude 視窗」，別的程序（同組的桌寵）也讀得到
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetProp(IntPtr h, string name, IntPtr data);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetProp(IntPtr h, string name);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr h, string name);
            const string FollowMark = "ClaudiaFollowing";
            public static void Mark(IntPtr pet, IntPtr claude) { if (claude == IntPtr.Zero) RemoveProp(pet, FollowMark); else SetProp(pet, FollowMark, claude); }

            /// <summary>從緊挨 Claude 的那個視窗往上，依次給出 (視窗, 看不看得見, 標記)；最多看 64 個，夠用了</summary>
            static IEnumerable<(IntPtr, bool, IntPtr)> Above(IntPtr claude)
            {
                var h = GetWindow(claude, 3);   // GW_HWNDPREV：緊挨在上面的那個
                for (var n = 0; h != IntPtr.Zero && n < 64; n++, h = GetWindow(h, 3))
                    yield return (h, Native.IsWindowVisible(h), GetProp(h, FollowMark));
            }
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
            [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Native.RECT r, int size);
            [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
            [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
            const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

            static string PathOf(uint pid)
            {
                var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) return null;
                try { var sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
                finally { CloseHandle(h); }
            }

            /// <summary>Claude 桌面端的程序（WindowsApps\Claude_*\app\Claude.exe）；名字同樣叫 claude.exe 的 Claude Code 指令列不算。
            /// 每秒調一次（每一隻都調）：原來用 Process.GetProcessesByName，.NET Framework 每次都把全系統每個程序、每個執行緒
            /// 建成物件再篩名字；改用 Toolhelp 快照只讀程序名。是不是桌面端按（程序編號, 父程序編號）記住，
            /// 同一個程序不用每秒重新開控制代碼查路徑；快照裡沒有了就忘掉，編號被別的程序重用時父程序多半也不同（2026-12-09）</summary>
            public static HashSet<uint> ClaudeAppPids()
            {
                var set = new HashSet<uint>();
                var seen = new HashSet<(uint, uint)>();
                var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
                if (snap == INVALID_HANDLE_VALUE) return set;
                try
                {
                    var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                    for (var ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                    {
                        if (!string.Equals(e.szExeFile, "claude.exe", StringComparison.OrdinalIgnoreCase)) continue;
                        var key = (e.th32ProcessID, e.th32ParentProcessID);
                        seen.Add(key);
                        if (!appCache.TryGetValue(key, out var isApp))
                        {
                            string path = null;
                            try { path = PathOf(e.th32ProcessID); } catch { }
                            isApp = path != null && path.IndexOf(@"\WindowsApps\Claude_", StringComparison.OrdinalIgnoreCase) >= 0
                                && path.EndsWith(@"\app\claude.exe", StringComparison.OrdinalIgnoreCase);
                            if (path != null) appCache[key] = isApp;   // 沒查到路徑（剛啟動、沒權限）不記，下次再查
                        }
                        if (isApp) set.Add(e.th32ProcessID);
                    }
                }
                finally { CloseHandle(snap); }
                if (appCache.Count > seen.Count) foreach (var k in appCache.Keys.Where(k => !seen.Contains(k)).ToList()) appCache.Remove(k);
                return set;
            }
            static readonly Dictionary<(uint pid, uint parent), bool> appCache = new Dictionary<(uint, uint), bool>();

            const uint TH32CS_SNAPPROCESS = 0x2;
            static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            struct PROCESSENTRY32W
            {
                public uint dwSize, cntUsage, th32ProcessID;
                public IntPtr th32DefaultHeapID;
                public uint th32ModuleID, cntThreads, th32ParentProcessID;
                public int pcPriClassBase;
                public uint dwFlags;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
            }
            [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);

            /// <summary>Claude 的主視窗：Chrome_WidgetWin_1、有標題、不是工具視窗，挑最大的</summary>
            public static IntPtr FindClaudeMain(HashSet<uint> pids)
            {
                IntPtr best = IntPtr.Zero; long bestArea = 0;
                Native.EnumWindows((h, _) =>
                {
                    Native.GetWindowThreadProcessId(h, out var pid);
                    if (!pids.Contains(pid) || !Native.IsWindowVisible(h)) return true;
                    var sb = new StringBuilder(64); GetClassName(h, sb, 64);
                    if (sb.ToString() != "Chrome_WidgetWin_1" || GetWindowTextLength(h) == 0) return true;
                    if ((Native.GetWindowLong(h, -20) & 0x80) != 0) return true;   // WS_EX_TOOLWINDOW
                    if (!Native.GetWindowRect(h, out var r)) return true;
                    long a = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                    if (a > bestArea) { bestArea = a; best = h; }
                    return true;
                }, IntPtr.Zero);
                return best;
            }

            /// <summary>把她放在 Claude 視窗上方（不置頂）：已經在 Claude 上面連著的那一段裡（中間只隔著看不見的視窗、同組的桌寵）就不動，
            /// 免得每 0.1 秒都重排一次；掉出隊伍了才插回 Claude 正上方。規則見 ZOrderRule.InClaudeStack</summary>
            /// <param name="async">從背景執行緒調時用 SWP_ASYNCWINDOWPOS：交給視窗所線上程去處理，不在這裡等</param>
            public static void PlaceAbove(IntPtr pet, IntPtr claude, bool async = false)
            {
                if (claude == IntPtr.Zero) return;
                // 看不見的視窗不算：WPF 給她配的隱形屬主視窗總夾在她和 Claude 之間，只比緊挨著的那個就永遠不成立，
                // 右鍵選單（同一個介面執行緒）的三級蓋住一級時會一閃一閃露出一級。同組的另一隻也不算：不然兩隻來回插隊
                if (ZOrderRule.InClaudeStack(Above(claude), pet, claude)) return;
                var prev = GetWindow(claude, 3);   // GW_HWNDPREV：緊挨在 Claude 上面的那個視窗
                var after = IntPtr.Zero;           // HWND_TOP：普通視窗裡的最上面
                if (prev != IntPtr.Zero && (Native.GetWindowLong(prev, -20) & 0x8) == 0) after = prev;   // 0x8 = WS_EX_TOPMOST
                Native.SetWindowPos(pet, after, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | (async ? 0x4000u : 0));   // NOSIZE | NOMOVE | NOACTIVATE (| ASYNCWINDOWPOS)
            }
            // ---- 顯示器工作區（桌面模式用）：按物理畫素，和視窗位置同一套座標 ----
            [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
            [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public Native.RECT rcMonitor, rcWork; public uint dwFlags; }
            [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
            [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
            [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
            [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
            static bool WorkOf(IntPtr monitor, out Native.RECT r)
            {
                r = default;
                if (monitor == IntPtr.Zero) return false;
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (!GetMonitorInfo(monitor, ref mi)) return false;
                r = mi.rcWork;
                return r.Right > r.Left && r.Bottom > r.Top;
            }
            /// <summary>視窗所在顯示器的工作區；atCursor = 按滑鼠所在的顯示器（拖著她的時候）</summary>
            public static bool WorkArea(IntPtr hwnd, bool atCursor, out Native.RECT r)
            {
                if (atCursor && GetCursorPos(out var p)) return WorkOf(MonitorFromPoint(p, 2), out r);   // MONITOR_DEFAULTTONEAREST
                return WorkOf(MonitorFromWindow(hwnd, 2), out r);
            }
            /// <summary>某個點所在（最近）的顯示器的工作區；primary = 主顯示器</summary>
            public static bool WorkAreaAt(int x, int y, out Native.RECT r, bool primary = false) =>
                WorkOf(MonitorFromPoint(new POINT { x = x, y = y }, primary ? 1u : 2u), out r);   // 1 = MONITOR_DEFAULTTOPRIMARY

            [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
            [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);
        }
    }
}
