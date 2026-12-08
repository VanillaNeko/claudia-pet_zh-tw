using System;
using System.Runtime.InteropServices;

namespace Claudia
{
    /// <summary>電腦負載（名牌下面的 CPU / 記憶體條，見 Pet.SysLoad.cs）。CPU 每秒用 GetSystemTimes 取一次整機負載，按最近 2 秒平均，
    /// 跟工作管理員的「CPU」對得上（工作管理員按頻率算，仍會差幾 %）。記憶體照 DeskShardling 的 MemoryLoad.cs；
    /// CPU 不照它算「最忙那顆核心」（2026-12-09 使用者定：數字要跟工作管理員一致）</summary>
    sealed class CpuLoad
    {
        readonly Window machine = new Window(2);
        long idle0, kernel0, user0;
        bool primed;

        /// <summary>整機負載的最近平均（0..1）；第一個完整間隔之前是 null</summary>
        public float? Average => machine.Average;

        public void Sample()
        {
            if (!GetSystemTimes(out long idle, out long kernel, out long user)) return;
            if (primed)
            {
                long total = (kernel - kernel0) + (user - user0);   // kernel 含 idle
                if (total > 0) machine.Add(Clamp01(1 - (float)(idle - idle0) / total));
            }
            idle0 = idle; kernel0 = kernel; user0 = user;
            primed = true;
        }

        /// <summary>最近幾次的滑動平均</summary>
        sealed class Window
        {
            readonly float[] values;
            int count, next;
            public Window(int size) { values = new float[size]; }
            public float? Average { get; private set; }
            public void Add(float v)
            {
                values[next] = v;
                next = (next + 1) % values.Length;
                count = Math.Min(count + 1, values.Length);
                float sum = 0;
                for (int i = 0; i < count; i++) sum += values[i];
                Average = sum / count;
            }
        }

        static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;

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
