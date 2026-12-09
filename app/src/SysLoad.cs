using System;
using System.Runtime.InteropServices;

namespace Claudia
{
    /// <summary>電腦負載（名牌下面的 CPU / 記憶體，下一行系統碟 / 網路，見 Pet.SysLoad.cs）。CPU 每秒用 GetSystemTimes 取一次整機負載，按最近 2 秒平均，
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

    /// <summary>系統碟（Windows 所在的實體磁碟）有多忙：工作管理員「磁碟」的使用時間 %，即 100 - PhysicalDisk 的 % Idle Time。
    /// 實例名像「0 C:」「1 D: E:」，挑含系統碟代號的那個。2026-12-09 使用者定：要的是 I/O 忙碌程度，不是容量。
    /// 每秒取一次；第一次只是起點，之後才有數字</summary>
    sealed class DiskLoad
    {
        static readonly string Drive = (System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").TrimEnd('\\');   // 「C:」
        // 實體磁碟對不上代號時（RAID、儲存空間、部分虛擬機的實例名不帶代號）改看邏輯磁碟「C:」，數字幾乎一樣
        readonly PdhCounters pdh = new PdhCounters(@"\PhysicalDisk(*)\% Idle Time", @"\LogicalDisk(*)\% Idle Time");

        /// <summary>使用時間比例（0..1）；查不到、或還沒有兩次取樣是 null</summary>
        public float? Sample()
        {
            if (!pdh.Collect()) return null;
            foreach (var (name, value) in pdh.Values(0))
                if (Array.Exists(name.Split(' '), t => string.Equals(t, Drive, StringComparison.OrdinalIgnoreCase)))
                    return Clamp01(1 - (float)(value / 100));
            foreach (var (name, value) in pdh.Values(1))
                if (string.Equals(name, Drive, StringComparison.OrdinalIgnoreCase)) return Clamp01(1 - (float)(value / 100));
            return null;
        }

        static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
    }

    /// <summary>網路速度（工作管理員「乙太網路 / Wi-Fi」那種收、送速度），實體網卡加總，單位位元組/秒。2026-12-09 加。
    /// Network Interface 計數器本來大多只列實體網卡；名字像虛擬網卡、通道、VPN 的再排除，免得同一份流量算兩次</summary>
    sealed class NetLoad
    {
        static readonly string[] Skip = { "virtual", "hyper-v", "vethernet", "loopback", "isatap", "teredo", "6to4", "miniport", "pseudo", "vpn", "tap-", "tunnel", "wi-fi direct", "bluetooth" };
        readonly PdhCounters pdh = new PdhCounters(@"\Network Interface(*)\Bytes Received/sec", @"\Network Interface(*)\Bytes Sent/sec");

        /// <summary>(下載, 上傳) 位元組/秒；查不到、或還沒有兩次取樣是 null</summary>
        public (double down, double up)? Sample()
        {
            if (!pdh.Collect()) return null;
            double? down = Sum(0), up = Sum(1);
            if (down is double d && up is double u) return (d, u);
            return null;
        }

        // 全被濾掉時（虛擬機裡唯一的網卡就叫「Hyper-V Network Adapter」之類）改成全部加總
        double? Sum(int counter)
        {
            var all = pdh.Values(counter);
            if (all.Count == 0) return null;
            var kept = all.FindAll(x => { string n = x.name.ToLowerInvariant(); return !Array.Exists(Skip, k => n.Contains(k)); });
            double sum = 0;
            foreach (var (_, value) in kept.Count > 0 ? kept : all) sum += value;
            return sum;
        }
    }

    /// <summary>PDH 效能計數器（萬用字元實例），用英文計數器名（PdhAddEnglishCounter），中文 Windows 上也查得到。
    /// 第一次 Collect 只是起點（速率要兩次取樣才算得出），返回 false；開不起來之後都返回 false</summary>
    sealed class PdhCounters
    {
        readonly string[] paths;
        IntPtr query;
        IntPtr[] counters;
        bool failed, primed;

        public PdhCounters(params string[] paths) { this.paths = paths; }

        public bool Collect()
        {
            if (failed) return false;
            if (query == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { failed = true; query = IntPtr.Zero; return false; }
                counters = new IntPtr[paths.Length];
                for (int i = 0; i < paths.Length; i++)
                    if (PdhAddEnglishCounter(query, paths[i], IntPtr.Zero, out counters[i]) != 0)
                    { PdhCloseQuery(query); query = IntPtr.Zero; failed = true; return false; }
            }
            if (PdhCollectQueryData(query) != 0) return false;
            if (!primed) { primed = true; return false; }
            return true;
        }

        /// <summary>第 index 個計數器各實例的值（狀態不對的實例略過）</summary>
        public System.Collections.Generic.List<(string name, double value)> Values(int index)
        {
            var list = new System.Collections.Generic.List<(string, double)>();
            uint size = 0, count;
            if (PdhGetFormattedCounterArray(counters[index], PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, IntPtr.Zero) != PDH_MORE_DATA || size == 0) return list;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(counters[index], PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, buf) != 0) return list;
                // PDH_FMT_COUNTERVALUE_ITEM_W：名字指標、狀態（4 位元組 + 補齊）、double；32 / 64 位元都是 24 位元組，狀態在 8、值在 16
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = buf + i * 24;
                    if (Marshal.ReadInt32(item, 8) != 0) continue;
                    list.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "", BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16))));
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000;
        const int PDH_MORE_DATA = unchecked((int)0x800007D2);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern int PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);
        [DllImport("pdh.dll")]
        static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr items);
        [DllImport("pdh.dll")]
        static extern int PdhCloseQuery(IntPtr query);
    }
}
