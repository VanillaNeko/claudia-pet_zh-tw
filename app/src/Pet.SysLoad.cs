using System;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 電腦負載：名牌下面的 CPU / 記憶體條、持續很忙時她的反應 ----------------
        // 兩個開關都預設關（設定頁「外觀」）。都關著時不取樣；看不見（藏起來、鎖定螢幕、Claude 視窗不在）時也不取樣。
        // 取樣方法見 SysLoad.cs；每秒一次，數字（取整的百分比）變了才交給網頁（setSysLoad）

        static bool SysLoadShown => Store.Settings.TryGetValue("sysLoad", out var v) && v is bool b && b;
        static bool SysLoadReact => Store.Settings.TryGetValue("sysLoadReact", out var v) && v is bool b && b;

        readonly CpuLoad cpuLoad = new CpuLoad();
        int sentCpu = -2, sentMem = -2;   // 上次交給網頁的百分比；-1 = 交過「沒有」，-2 = 還沒交過

        string SysLoadModeJs => $"setSysLoadMode({(SysLoadShown ? "true" : "false")}, {(SysLoadReact ? "true" : "false")})";

        void StartSysLoad() => Every(TimeSpan.FromSeconds(1), SysLoadTick);

        void SysLoadTick()
        {
            if (!ready || (!SysLoadShown && !SysLoadReact) || concealed || sessionLocked || !shownInClaude) return;
            cpuLoad.Sample();
            int cpu = Pct(cpuLoad.Average), mem = Pct(MemoryLoad.Read());
            if (cpu == sentCpu && mem == sentMem) return;
            sentCpu = cpu; sentMem = mem;
            Js($"setSysLoad({PctJs(cpu)}, {PctJs(mem)})");
        }

        static int Pct(float? v) => v is float f ? (int)Math.Round(f * 100) : -1;
        static string PctJs(int pct) => pct < 0 ? "null" : pct.ToString();

        void SetSysLoad(string key, object value)
        {
            if (!(value is bool)) return;
            Store.Settings[key] = value; Store.SaveSettings();
            sentCpu = sentMem = -2;   // 再開時馬上補交一次
            Js(SysLoadModeJs);
        }
    }
}
