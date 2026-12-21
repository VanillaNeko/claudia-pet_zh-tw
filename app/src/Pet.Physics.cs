using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Claudia
{
    sealed partial class Pet
    {
        static string QuotaStyle => Store.Settings.TryGetValue("quotaStyle", out var v) && v as string == "bars" ? "bars" : "text";
        static void After(int ms, Action a)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (_, __) => { t.Stop(); a(); }; t.Start();
        }

        // 物理引數的範圍、預設值、步長：外殼和設定頁共用 web/physics.json（2026-11-27 Codex 複審：原來各寫一份）。
        // 每項 [最小, 最大, 預設, 步長]；設定頁的滑塊範圍也從這裡發過去（physicsRanges）
        static Dictionary<string, double[]> physicsRanges;
        static Dictionary<string, double[]> PhysicsRanges => physicsRanges ?? (physicsRanges = LoadPhysicsRanges());
        static Dictionary<string, double[]> LoadPhysicsRanges()
        {
            var table = new Dictionary<string, double[]>();
            foreach (var kv in Store.ReadJson(System.IO.Path.Combine(Store.Install, "web", "physics.json")) ?? new Dictionary<string, object>())
            {
                try
                {
                    var r = (Dictionary<string, object>)kv.Value;
                    table[kv.Key] = new[] { Convert.ToDouble(r["min"]), Convert.ToDouble(r["max"]), Convert.ToDouble(r["default"]), Convert.ToDouble(r["step"]) };
                }
                catch { Store.Log($"web/physics.json 裡 {kv.Key} 這一項不對，跳過"); }
            }
            if (!PhysicsReady(table)) Store.Log("web/physics.json 讀不到或不全：拖曳直接跟手、不扔不彈（安裝不完整？）");
            return table;
        }
        /// <summary>拋擲要的幾項都在：不全時（只會是安裝不完整）拖曳直接跟手、不扔，免得按 0 的重力、力度亂飛</summary>
        static bool PhysicsReady(Dictionary<string, double[]> table)
        {
            foreach (var k in new[] { "throwPower", "gravity", "restitution", "groundFriction" }) if (!table.ContainsKey(k)) return false;
            return true;
        }
        /// <summary>Q 彈幅度在表裡的一項（1 = 上限，2 = 預設值）；表裡沒有就是 0（網頁不壓）</summary>
        static double ElasticityRange(int i) => PhysicsRanges.TryGetValue("elasticity", out var r) ? r[i] : 0;
        static Dictionary<string, object> PhysicsRangesForPage()
        {
            var page = new Dictionary<string, object>();
            foreach (var kv in PhysicsRanges)
                page[kv.Key] = new Dictionary<string, object> { ["min"] = kv.Value[0], ["max"] = kv.Value[1], ["default"] = kv.Value[2], ["step"] = kv.Value[3] };
            return page;
        }
        static bool PhysicsEnabled => !Store.Settings.TryGetValue("physicsEnabled", out var v) || !(v is bool b) || b;
        static bool CeilingBounce => !Store.Settings.TryGetValue("ceilingBounce", out var v) || !(v is bool b) || b;
        static double PhysicsValue(string key)
        {
            if (!PhysicsRanges.TryGetValue(key, out var r)) return 0;   // 只有參數列讀不到時（這時拋擲已經關了，見 PhysicsReady）
            if (Store.Settings.TryGetValue(key, out var v) && (v is int || v is double || v is decimal))
            {
                var n = Convert.ToDouble(v);
                if (!double.IsNaN(n) && !double.IsInfinity(n)) return Math.Max(r[0], Math.Min(r[1], n));
            }
            return r[2];
        }
        void SetPhysics(string key, object value)
        {
            if (key == "physicsEnabled" || key == "ceilingBounce")
            {
                if (!(value is bool)) return;
                Store.Settings[key] = value;
                if (key == "physicsEnabled" && !(bool)value) StopMotion();
            }
            else
            {
                if (!PhysicsRanges.ContainsKey(key) || !(value is int || value is double || value is decimal)) return;
                var n = Convert.ToDouble(value); var r = PhysicsRanges[key];
                if (double.IsNaN(n) || double.IsInfinity(n) || n < r[0] || n > r[1]) return;
                Store.Settings[key] = n;
            }
            Store.SaveSettings();
            if (dragging || flying) Js($"petMotion.update({Store.Json.Serialize(MotionPacket())})");
            if (key == "elasticity") Js($"setBehavior({Store.Json.Serialize(BehaviorState())})");   // Q 彈幅度點選也要用
        }
        // Browser rAF owns the whole motion loop, as in dsh-pet. WPF only forwards input and moves HWND.
        // 拖曳軌跡的時間用「開機以來的毫秒」：和滑鼠訊息的 Timestamp、系統滑鼠歷史是同一個時鐘，從開始拖曳算起
        int dragTick0;
        double DragMs(uint tick) => unchecked((int)(tick - (uint)dragTick0));
        bool flying;
        int motionId;
        string lastMotionBounds;
        (int x, int y)? lastMotionPosition;

        Dictionary<string, object> PhysicsConfig() => new Dictionary<string, object>
        {
            ["gravity"] = PhysicsValue("gravity"), ["restitution"] = PhysicsValue("restitution"),
            ["groundFriction"] = PhysicsValue("groundFriction"), ["throwPower"] = PhysicsValue("throwPower"),
            ["ceilingBounce"] = CeilingBounce, ["petCollision"] = false,
        };
        Dictionary<string, object> MotionGeometry()
        {
            if (!AreaRect(out var c) || !Native.GetWindowRect(hwnd, out var r)) return null;
            var (ml, mt, mr) = BodyMargins();   // 按人物本體碰邊（見 Pet.Follow.cs）
            return new Dictionary<string, object> {
                ["minX"] = c.Left - ml, ["minY"] = c.Top - mt,
                ["maxX"] = Math.Max(c.Left - ml, c.Right - (r.Right-r.Left) + mr),
                ["maxY"] = Math.Max(c.Top - mt, c.Bottom - (r.Bottom-r.Top)),
            };
        }
        // follow：活動範圍跟著 Claude 視窗挪時，她跟著一起挪；桌面上換了顯示器只換範圍，不能按兩塊螢幕的差距平移（見 pet-motion.js 的 update）
        Dictionary<string, object> MotionPacket() => new Dictionary<string, object> {
            ["id"] = motionId, ["bounds"] = MotionGeometry(), ["physics"] = PhysicsConfig(), ["enabled"] = PhysicsEnabled && PhysicsReady(PhysicsRanges),
            ["follow"] = !desktopMode,
        };
        /// <summary>拖著、飛著時換到縮放不同的螢幕：按新縮放改視窗大小，中心點不動，網頁從視窗現在的位置、滑鼠現在的位置接著算。
        /// 以前照不拖時的辦法（底邊中點不動）改大小，網頁卻還按舊大小時記下的抓點擺視窗，她就偏到別處；
        /// 往上長、往旁邊偏之後視窗大半又回到原來那塊螢幕，縮放來回切、位置亂跳（2026-12-08，100% / 200% 兩塊螢幕）。
        /// 中心不動，視窗大半落在哪塊螢幕就不會因為改大小而變。拖著時再把抓點對回滑鼠（見 TryRegrab）</summary>
        void RescaleInMotion(double scale)
        {
            if (dragging) PumpDragPointer((uint)Environment.TickCount);   // 換縮放前的軌跡先按舊的抓點交完
            Native.GetWindowRect(hwnd, out var old);
            ResizeHost(scale);
            UpdateHitRects();
            shownZoom = scale;
            CheckZoomSoon();
            Native.GetWindowRect(hwnd, out var now);
            int w = now.Right - now.Left, h = now.Bottom - now.Top;
            shownFootPx = pageFoot * w / pageW;
            int x = (old.Left + old.Right) / 2 - w / 2, y = (old.Top + old.Bottom) / 2 - h / 2;
            Native.MoveTo(hwnd, x, y);
            lastMotionPosition = (x, y);
            motionMargins = null; motionMargins = BodyMargins();   // 碰邊按新大小重算
            var packet = MotionPacket();
            if (packet["bounds"] == null) { StopMotion(); return; }
            var pointer = Forms.Cursor.Position;
            packet["x"] = x; packet["y"] = y; packet["px"] = pointer.X; packet["py"] = pointer.Y;
            lastMotionBounds = Store.Json.Serialize(packet["bounds"]);
            Js($"petMotion.rebase({Store.Json.Serialize(packet)})");
            regrabPending = dragging;
            if (regrabPending) TryRegrab();
        }

        // ---- 換縮放後把抓點對回滑鼠：開始拖時滑鼠抓在視窗的哪個比例位置（grabFx / grabFy），換了大小還抓在那裡 ----
        // 中心不動改完大小，滑鼠和她身上被抓的那一點會差一截（2026-12-08 使用者反饋）。直接按滑鼠擺回去，
        // 剛跨過交界時視窗大半可能又回到原來那塊螢幕、縮放又切回去；所以只在擺回去之後視窗大半還在這塊螢幕上時才擺，
        // 不然先記著，拖曳中每幀再試（PumpOnFrame），往這塊螢幕裡多拖一點就對上了
        double grabFx = .5, grabFy = .5;
        bool regrabPending;
        [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref Native.RECT r, uint flags);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        void TryRegrab()
        {
            if (!dragging || !regrabPending || !Native.GetWindowRect(hwnd, out var r)) { regrabPending = false; return; }
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            var pointer = Forms.Cursor.Position;
            var want = new Native.RECT { Left = pointer.X - (int)Math.Round(grabFx * w), Top = pointer.Y - (int)Math.Round(grabFy * h) };
            want.Right = want.Left + w; want.Bottom = want.Top + h;
            if (MonitorFromRect(ref want, 2) != MonitorFromWindow(hwnd, 2)) return;   // MONITOR_DEFAULTTONEAREST；擺過去會切回原來的縮放：先不擺
            regrabPending = false;
            PumpDragPointer((uint)Environment.TickCount);
            var packet = MotionPacket();
            if (packet["bounds"] == null) return;
            packet["x"] = r.Left; packet["y"] = r.Top; packet["ox"] = want.Left; packet["oy"] = want.Top;
            packet["px"] = pointer.X; packet["py"] = pointer.Y;
            lastMotionBounds = Store.Json.Serialize(packet["bounds"]);
            Js($"petMotion.rebase({Store.Json.Serialize(packet)})");
        }
        void BeginDrag(double downX, double downY)
        {
            StopWalk(null);   // 走著的時候被你拎起來
            StopMotion(false);
            if (!ready || hwnd == IntPtr.Zero) return;
            motionMargins = null; motionMargins = BodyMargins();   // 這一次拖曳、甩出去都按這一刻的人物本體碰邊
            var packet = MotionPacket();
            if (packet["bounds"] == null) return;
            Native.GetWindowRect(hwnd, out var r);
            var pointer = Forms.Cursor.Position;
            grabFx = r.Right > r.Left ? (pointer.X - r.Left) / (double)(r.Right - r.Left) : .5;
            grabFy = r.Bottom > r.Top ? (pointer.Y - r.Top) / (double)(r.Bottom - r.Top) : .5;
            regrabPending = false;
            dragging = true; dragTick0 = Environment.TickCount; sentAny = false;
            StartDragPump();
            StartDragHook();
            packet["x"] = r.Left; packet["y"] = r.Top;
            packet["downX"] = downX; packet["downY"] = downY;
            packet["px"] = pointer.X; packet["py"] = pointer.Y; packet["time"] = 0;
            lastMotionBounds = Store.Json.Serialize(packet["bounds"]);
            Js($"setMotionActive(true); petMotion.begin({Store.Json.Serialize(packet)})");
        }
        // ---- 拖曳軌跡：用系統記下的滑鼠歷史（和 dsh-pet 用事件自帶的座標、時間同理） ----
        // 拖曳時同一個視窗執行緒還在逐幀挪視窗，滑鼠移動訊息會被合併、晚到；處理時再讀「當前」滑鼠位置，
        // 鬆手前那 150ms 的點就少而擠，算出的速度偏低，常被當成輕放。改成每次向系統要「上次以來」滑鼠真實經過的每個點
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEMOVEPOINT { public int x, y; public uint time; public IntPtr dwExtraInfo; }
        [DllImport("user32.dll", SetLastError = true)]
        static extern int GetMouseMovePointsEx(uint cbSize, ref MOUSEMOVEPOINT lppt, [In, Out] MOUSEMOVEPOINT[] lpptBuf, int nBufPoints, uint resolution);
        const uint GMMP_USE_DISPLAY_POINTS = 1;   // 螢幕物理畫素（程式按顯示器各自縮放，和視窗位置同一套座標）
        readonly MOUSEMOVEPOINT[] moveBuf = new MOUSEMOVEPOINT[64];
        MOUSEMOVEPOINT lastSent; bool sentAny;

        /// <summary>上次交出去之後、到 untilTick 為止滑鼠真實經過的點（舊 → 新）；系統給不出時返回 null</summary>
        List<MOUSEMOVEPOINT> FreshMovePoints(System.Drawing.Point cursor, uint untilTick)
        {
            var probe = new MOUSEMOVEPOINT { x = cursor.X & 0xFFFF, y = cursor.Y & 0xFFFF };
            int n;
            try { n = GetMouseMovePointsEx((uint)Marshal.SizeOf(typeof(MOUSEMOVEPOINT)), ref probe, moveBuf, moveBuf.Length, GMMP_USE_DISPLAY_POINTS); }
            catch { return null; }
            if (n <= 0) return null;
            var fresh = new List<MOUSEMOVEPOINT>();
            for (var i = 0; i < n; i++)   // 系統給的順序是最新的在前
            {
                var p = moveBuf[i];
                if (p.x > 32767) p.x -= 65536;   // 顯示座標只有 16 位：主螢幕左邊、上邊的顯示器是負數
                if (p.y > 32767) p.y -= 65536;
                if (sentAny && p.time == lastSent.time && p.x == lastSent.x && p.y == lastSent.y) break;   // 接上了上次交出去的點
                if (DragMs(p.time) < 0 || sentAny && unchecked((int)(p.time - lastSent.time)) < 0) break;   // 開始拖曳之前的不要
                if (unchecked((int)(p.time - untilTick)) > 0) continue;   // 鬆手之後的移動不算
                fresh.Add(p);
            }
            fresh.Reverse();
            return fresh;
        }

        /// <summary>把新的軌跡點交給網頁：優先系統滑鼠歷史，取不到時退回當前位置</summary>
        void PumpDragPointer(uint untilTick)
        {
            Volatile.Write(ref lastPumpTick, Environment.TickCount);
            var cursor = Forms.Cursor.Position;
            var points = FreshMovePoints(cursor, untilTick);
            var js = new StringBuilder();
            if (points == null)
                js.Append($"petMotion.pointer({{id:{motionId},px:{cursor.X},py:{cursor.Y},time:{Num(DragMs((uint)Environment.TickCount))}}});");
            else foreach (var p in points)
            {
                js.Append($"petMotion.pointer({{id:{motionId},px:{p.x},py:{p.y},time:{Num(DragMs(p.time))}}});");
                lastSent = p; sentAny = true;
            }
            if (js.Length > 0) Js(js.ToString());
        }

        // 滑鼠訊息一秒能來幾百條，每條都往網頁發一次會把視窗執行緒堵住（鬆手訊息曾晚到 200ms）。
        // 系統滑鼠歷史裡什麼點都不會丟，所以只在每畫一幀時統一交一次（見 PumpOnFrame），滑鼠訊息本身不再轉發
        // 鬆手不等滑鼠訊息：WPF 裡滑鼠輸入的優先順序低於網頁訊息和腳本回調，拖曳、飛行時網頁每幀都在發訊息，
        // 「鬆開」訊息會排隊 0.15～0.2 秒才輪到（記錄檔實測）。每幀重新整理的優先順序比它們高，這裡直接問系統按鍵還在不在按著
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        bool PrimaryButtonDown()
        {
            var vk = GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0 ? 0x02 /* VK_RBUTTON */ : 0x01 /* VK_LBUTTON */;   // 查的是物理按鍵
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) return true;
            // 前景是權限比我們高的程式（以系統管理員執行的工作管理員、終端機等）時，GetAsyncKeyState 一律回「沒按」（UIPI），
            // 拖曳一開始就被當成鬆手（2026-12-21 實測：工作管理員在前景、左鍵按著，402 次取樣全回 0）。
            // 這時改信拖曳掛鉤：它照樣收得到按下和放開，沒看到放開就是還按著
            return dragging && dragHook != null && dragHook.Active && !hookUpSeen && KeyStateBlocked();
        }

        // ---- 前景程式的權限比我們高：系統不讓我們讀按鍵狀態 ----
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int cls, IntPtr info, int size, out int needed);
        [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
        [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
        [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        static int ownIntegrity = -1;
        uint blockedPid; bool blockedAnswer;   // 上次問的是哪個程序、答案（拖曳時每幀都問，程序不變就不重查）
        bool KeyStateBlocked()
        {
            Native.GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            if (pid == 0 || pid == GetCurrentProcessId()) return false;
            if (pid == blockedPid) return blockedAnswer;
            if (ownIntegrity < 0) ownIntegrity = IntegrityOf(GetCurrentProcess(), false);
            var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            // 打不開它、讀不到它的權杖，也當成比我們高：一般權限的程式之間不會這樣
            var theirs = h == IntPtr.Zero ? int.MaxValue : IntegrityOf(h, true);
            if (h != IntPtr.Zero) CloseHandle(h);
            blockedPid = pid; blockedAnswer = theirs > ownIntegrity;
            return blockedAnswer;
        }
        /// <summary>程序的完整性等級（中 0x2000、高 0x3000）；讀不到時 failHigh 為真回 int.MaxValue，否則回 0</summary>
        static int IntegrityOf(IntPtr process, bool failHigh)
        {
            var fail = failHigh ? int.MaxValue : 0;
            if (!OpenProcessToken(process, 0x8 /* TOKEN_QUERY */, out var token)) return fail;
            var buf = IntPtr.Zero;
            try
            {
                GetTokenInformation(token, 25 /* TokenIntegrityLevel */, IntPtr.Zero, 0, out var size);
                if (size <= 0) return fail;
                buf = Marshal.AllocHGlobal(size);
                if (!GetTokenInformation(token, 25, buf, size, out _)) return fail;
                var sid = Marshal.ReadIntPtr(buf);   // TOKEN_MANDATORY_LABEL.Label.Sid
                var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                return count == 0 ? fail : Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); CloseHandle(token); }
        }
        bool releasedEarly;   // 已按上面的辦法鬆手了，遲到的滑鼠訊息只收尾，不算按一下、不再開始拖曳
        // 拖曳中每幀交一次軌跡、看一次按鍵。以前掛在 WPF 的 CompositionTarget.Rendering（每畫一幀來一次）上；
        // 換成 DirectHost 後螢幕上沒有 WPF 視窗在畫，它不一定還來，改用 16 毫秒（約 60 次 / 秒）的計時器，優先順序和畫面重新整理一樣
        DispatcherTimer dragPump;
        void StartDragPump()
        {
            if (dragPump == null)
            {
                dragPump = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
                dragPump.Tick += PumpOnFrame;
            }
            dragPump.Start();
        }
        void StopDragPump() { dragPump?.Stop(); StopDragHook(); }
        void PumpOnFrame(object sender, EventArgs e)
        {
            if (!dragging) { StopDragPump(); return; }
            // 鬆手按掛鉤記下的準確時刻算；掛鉤沒掛上（或鬆手還沒傳到）才退回「現在」
            if (!PrimaryButtonDown()) { releasedEarly = true; EndDrag(hookUpSeen ? unchecked((int)hookUpAt) : Environment.TickCount); return; }
            PumpDragPointer((uint)Environment.TickCount);
            if (regrabPending) TryRegrab();
        }

        // ---- 拖曳時的滑鼠掛鉤（見 DragHook.cs）：鬆手的準確時刻、滑鼠一動就交軌跡 ----
        DragHook dragHook;
        volatile uint hookUpAt;     // 掛鉤執行緒寫：鬆開按鍵時的系統時間戳
        volatile bool hookUpSeen;   // 先寫 hookUpAt 再寫它
        int pumpQueued;             // 已經請介面執行緒交一次軌跡、還沒交：滑鼠再動不再重複請
        int lastPumpTick;           // 上次交軌跡的時刻：滑鼠一秒能動幾百下，同一個系統時鐘刻度（約 16 毫秒）裡只交一次，免得堵住介面執行緒
        void StartDragHook()
        {
            StopDragHook();
            hookUpSeen = false; pumpQueued = 0;
            var id = motionId;
            dragHook = new DragHook(
                onMove: () =>
                {
                    if (Environment.TickCount == Volatile.Read(ref lastPumpTick)) return;   // 這一刻剛交過：軌跡點都在系統歷史裡，下次一起交
                    if (Interlocked.Exchange(ref pumpQueued, 1) != 0) return;
                    ui.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                    {
                        Volatile.Write(ref pumpQueued, 0);
                        if (dragging && motionId == id && PrimaryButtonDown()) PumpDragPointer((uint)Environment.TickCount);
                    }));
                },
                onUp: time =>
                {
                    hookUpAt = time; hookUpSeen = true;
                    // 最高優先順序回介面執行緒收尾：軌跡只取到鬆手那一刻，鬆手後滑鼠往回帶的那一點不算
                    ui.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                    {
                        if (dragging && motionId == id && !PrimaryButtonDown()) { releasedEarly = true; EndDrag(unchecked((int)time)); }
                    }));
                });
        }
        void StopDragHook() { dragHook?.Stop(); dragHook = null; }
        void EndDrag(int upTimestamp = 0)
        {
            if (upTimestamp == 0) upTimestamp = Environment.TickCount;
            if (!dragging) return;
            // 鬆手前最後一段移動先補齊，再用鬆手訊息自帶的時間算速度（不用「處理到它」的時刻）
            PumpDragPointer((uint)upTimestamp);
            Native.GetWindowRect(hwnd, out var r);
            // Once released, reject any old drag-frame messages still queued by WebView2.
            dragging = false; flying = true;
            StopDragPump();
            var upMs = DragMs((uint)upTimestamp);
            Js($"petMotion.end({{id:{motionId},x:{r.Left},y:{r.Top},time:{Num(upMs)}}})");
        }
        void StopMotion(bool save = true)
        {
            var moved = dragging || flying;
            ++motionId; dragging = flying = false;
            lastMotionPosition = null;
            StopDragPump();
            if (moved) Js("petMotion.stop(); setMotionActive(false)");
            if (moved && save && hwnd != IntPtr.Zero) SavePosition();
        }
        void UpdateMotionGeometry()
        {
            if (!dragging && !flying) return;
            if (concealed || sessionLocked || !AreaRect(out var c)) { StopMotion(); return; }
            var packet = MotionPacket(); var json = Store.Json.Serialize(packet["bounds"]);
            if (json == lastMotionBounds) return;
            lastMotionBounds = json;
            Js($"petMotion.update({Store.Json.Serialize(packet)})");
        }
        void AcceptMotion(Dictionary<string, object> m)
        {
            if (!m.TryGetValue("id", out var id) || Convert.ToInt32(id) != motionId || (!dragging && !flying)) return;
            var phase = m.TryGetValue("phase", out var ph) ? ph as string : null;
            if (phase == "drag" && !dragging || phase == "flight" && !flying || phase == "end" && dragging) return;
            if (phase != "drag" && phase != "flight" && phase != "end") return;
            var x = Convert.ToDouble(m["x"]); var y = Convert.ToDouble(m["y"]);
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y)) return;
            var position = (x: (int)Math.Round(x), y: (int)Math.Round(y));
            if (lastMotionPosition != position && Native.MoveTo(hwnd, position.x, position.y))
                lastMotionPosition = position;
            if (phase == "end") { StopMotion(); return; }
            if (m.TryGetValue("shake", out var shake) && shake is bool shaken && shaken) Js("shaken()");
            // 落地 Q 彈網頁自己壓（2026-11-27 起只在落地時、按落下的速度），這裡不再轉交撞擊
        }
    }
}
