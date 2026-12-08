using System;
using System.Runtime.InteropServices;

namespace Claudia
{
    /// <summary>電腦負載（名牌下面的 CPU / 記憶體條，見 Pet.SysLoad.cs）。取樣方法照 DeskShardling 的 CpuLoad.cs / MemoryLoad.cs：
    /// CPU 每秒取一次，取「整機負載」和「最忙那顆核心 x 0.75」的較大者，再按最近幾次平均——
    /// 編譯、遊戲只吃滿一兩顆核心時，多核機器的整機平均幾乎不動，但機器明明很忙。</summary>
    sealed class CpuLoad
    {
        const float CoreWeight = 0.75f;   // 一顆核心跑滿算 75%

        readonly float[] window;
        int count, next;
        Times[] prev = new Times[0];
        long idle0, kernel0, user0;       // 退路：整機合計
        bool primed;

        public CpuLoad(int samples = 5) { window = new float[samples]; }

        /// <summary>最近幾次的平均（0..1）；第一個完整間隔之前是 null</summary>
        public float? Average { get; private set; }

        public void Sample()
        {
            var load = PerCore() ?? WholeMachine();
            if (load == null) return;
            window[next] = load.Value;
            next = (next + 1) % window.Length;
            count = Math.Min(count + 1, window.Length);
            float sum = 0;
            for (int i = 0; i < count; i++) sum += window[i];
            Average = sum / count;
        }

        /// <summary>上次到這次的 max(整機, 最忙核心 x 權重)；取不到或第一次呼叫是 null</summary>
        float? PerCore()
        {
            int n = Environment.ProcessorCount, one = Marshal.SizeOf(typeof(Times));
            var now = new Times[n];
            if (NtQuerySystemInformation(SystemProcessorPerformanceInformation, now, one * n, out int got) != 0 || got < one) return null;
            n = Math.Min(n, got / one);   // 只算它填了的（目前處理器群組）

            var before = prev;
            prev = now;
            if (before.Length != now.Length) return null;   // 第一次：還沒得比

            long idleAll = 0, totalAll = 0;
            float busiest = 0;
            for (int i = 0; i < n; i++)
            {
                long idle = now[i].Idle - before[i].Idle;
                long total = (now[i].Kernel - before[i].Kernel) + (now[i].User - before[i].User);   // kernel 含 idle
                if (total <= 0) continue;
                idleAll += idle;
                totalAll += total;
                busiest = Math.Max(busiest, 1 - (float)idle / total);
            }
            if (totalAll <= 0) return null;
            float machine = 1 - (float)idleAll / totalAll;
            return Clamp01(Math.Max(machine, busiest * CoreWeight));
        }

        /// <summary>取不到每顆核心時，用 GetSystemTimes 算整機負載</summary>
        float? WholeMachine()
        {
            if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
            float? load = null;
            if (primed)
            {
                long total = (kernel - kernel0) + (user - user0);   // kernel 含 idle
                if (total > 0) load = Clamp01(1 - (float)(idle - idle0) / total);
            }
            idle0 = idle; kernel0 = kernel; user0 = user;
            primed = true;
            return load;
        }

        static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;

        const int SystemProcessorPerformanceInformation = 8;

        [StructLayout(LayoutKind.Sequential)]
        struct Times
        {
            public long Idle, Kernel, User, Dpc, Interrupt;
            public uint InterruptCount;
        }

        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int infoClass, [Out] Times[] info, int length, out int returned);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    }

    /// <summary>實體記憶體用了多少（GlobalMemoryStatusEx）</summary>
    static class MemoryLoad
    {
        /// <summary>已用比例（0..1）；查不到是 null</summary>
        public static float? Read()
        {
            var s = new MemoryStatusEx { Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)) };
            if (!GlobalMemoryStatusEx(ref s) || s.TotalPhys == 0) return null;
            return 1 - (float)((double)s.AvailPhys / s.TotalPhys);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatusEx
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
    }
}
