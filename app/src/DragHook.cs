using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Claudia
{
    /// <summary>拖曳時的滑鼠「直通車」（2026-11-27 使用者實測：扔出去的方向不對、有時停住不飛、跟手忽快忽慢）。
    /// 原來鬆手時間是介面執行緒下一次輪到檢查按鍵的那一刻：16 毫秒的計時器實際約 30 毫秒一次，介面執行緒一忙（每秒找一次
    /// Claude 程序等）還會更晚，鬆手後滑鼠往回帶的那一小段也被當成鬆手前的軌跡，於是往反方向飛，或者算出來太慢就停住。
    /// 這裡在單獨的執行緒上掛一個低階滑鼠掛鉤，只在拖曳時掛：
    /// 1) 鬆開按鍵的準確時刻（系統給的時間戳，和 GetMouseMovePointsEx 的軌跡點同一個時鐘），不看介面執行緒什麼時候輪到；
    /// 2) 滑鼠一動就通知一次（由使用方合併），不用幹等計時器。
    /// 回呼都在掛鉤執行緒上來，要回到介面執行緒再動視窗和網頁</summary>
    sealed class DragHook
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr extraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        const int WH_MOUSE_LL = 14;
        const uint WM_QUIT = 0x12, WM_MOUSEMOVE = 0x200, WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205;

        readonly Action onMove;
        readonly Action<uint> onUp;
        readonly HookProc proc;   // 留著引用：交給系統的回呼不能被回收
        volatile uint threadId;
        volatile bool stopped;

        /// <param name="onMove">滑鼠動了（掛鉤執行緒上，來得很密，使用方自己合併）</param>
        /// <param name="onUp">鬆開了左鍵或右鍵，帶系統時間戳（掛鉤執行緒上；按鍵交換過時哪個是主鍵由使用方判斷）</param>
        public DragHook(Action onMove, Action<uint> onUp)
        {
            this.onMove = onMove; this.onUp = onUp;
            proc = Hook;
            var ready = new ManualResetEventSlim();
            var ok = false;
            new Thread(() =>
            {
                threadId = GetCurrentThreadId();
                var hook = SetWindowsHookEx(WH_MOUSE_LL, proc, GetModuleHandle(null), 0);
                ok = hook != IntPtr.Zero;
                ready.Set();
                if (!ok) { Store.Log("拖曳用的滑鼠掛鉤沒掛上，退回按計時器判斷鬆手"); return; }
                try { while (!stopped && GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { } }
                finally { UnhookWindowsHookEx(hook); }
            }) { IsBackground = true, Name = "DragHook" }.Start();
            ready.Wait(500);   // 等掛鉤掛上（通常不到 1 毫秒）；掛不上也不耽誤，照舊按計時器
            Active = ok;
        }

        /// <summary>掛鉤掛上了：鬆手時間可以信它</summary>
        public bool Active { get; }

        public void Stop()
        {
            if (stopped) return;
            stopped = true;
            if (threadId != 0) PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }

        IntPtr Hook(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && !stopped)
            {
                try
                {
                    var msg = (uint)wParam.ToInt64();
                    if (msg == WM_MOUSEMOVE) onMove();
                    else if (msg == WM_LBUTTONUP || msg == WM_RBUTTONUP) onUp(Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam).time);
                }
                catch { }   // 掛鉤裡不能拋：這是系統回呼
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }
    }
}
