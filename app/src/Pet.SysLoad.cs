using System;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 電腦負載：額度下面的 CPU / 記憶體、系統碟 / 網路兩行、持續很忙時她的反應 ----------------
        // 顯示開關預設關（設定頁「外觀」）；很忙時說一聲固定開，所以顯示關著時也取 CPU（只取 CPU，系統碟、網路不取）。
        // 看不見（藏起來、鎖定螢幕、Claude 視窗不在）時不取樣。
        // 取樣方法見 SysLoad.cs；每秒一次，數字（取整的百分比）變了才交給網頁（setSysLoad）

        static bool SysLoadShown => Store.Settings.TryGetValue("sysLoad", out var v) && v is bool b && b;

        readonly CpuLoad cpuLoad = new CpuLoad();
        readonly DiskLoad diskLoad = new DiskLoad();
        readonly NetLoad netLoad = new NetLoad();
        int sentCpu = -2, sentMem = -2, sentDisk = -2;   // 上次交給網頁的百分比；-1 = 交過「沒有」，-2 = 還沒交過
        long sentDown = -2, sentUp = -2;   // 網路：上次交的 KB/s，同上

        string SysLoadModeJs => $"setSysLoadMode({(SysLoadShown ? "true" : "false")})";

        void StartSysLoad() => Every(TimeSpan.FromSeconds(1), SysLoadTick);

        void SysLoadTick()
        {
            if (!ready || concealed || sessionLocked || !shownInClaude) return;
            cpuLoad.Sample();
            var shown = SysLoadShown;
            int cpu = Pct(cpuLoad.Average), mem = shown ? Pct(MemoryLoad.Read()) : -1, disk = shown ? Pct(diskLoad.Sample()) : -1;
            var net = shown ? netLoad.Sample() : null;
            long down = net.HasValue ? (long)Math.Round(net.Value.down / 1024) : -1, up = net.HasValue ? (long)Math.Round(net.Value.up / 1024) : -1;
            if (cpu == sentCpu && mem == sentMem && disk == sentDisk && down == sentDown && up == sentUp) return;
            sentCpu = cpu; sentMem = mem; sentDisk = disk; sentDown = down; sentUp = up;
            Js($"setSysLoad({PctJs(cpu)}, {PctJs(mem)}, {PctJs(disk)}, {KbJs(down)}, {KbJs(up)})");
        }

        static int Pct(float? v) => v is float f ? (int)Math.Round(f * 100) : -1;
        static string PctJs(int pct) => pct < 0 ? "null" : pct.ToString();
        static string KbJs(long kb) => kb < 0 ? "null" : kb.ToString();

        void SetSysLoad(string key, object value)
        {
            if (!(value is bool)) return;
            var foot = FootShown;
            Store.Settings[key] = value; Store.SaveSettings();
            sentCpu = sentMem = sentDisk = -2; sentDown = sentUp = -2;   // 再開時馬上補交一次
            Js(SysLoadModeJs);
            if (FootShown != foot) ApplySizes();   // 額度也關著：底欄跟著留 / 不留
        }
    }
}
