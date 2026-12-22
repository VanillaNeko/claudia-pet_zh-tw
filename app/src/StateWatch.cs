using System;
using System.IO;

namespace Claudia
{
    /// <summary>盯著 state 目錄：外掛一寫檔就通知，外殼不用每 0.3 秒把整個目錄列一遍。
    /// 只是「有東西變了」的提醒，讀哪些檔案、有沒有新內容照舊由掃描判斷；changed 在執行緒池上呼叫。
    /// 監看可能失效（目錄被刪掉重建、緩衝區溢位），所以呼叫方要定時 Ensure，並且 Ok 是 false 時自己多掃幾次</summary>
    sealed class StateWatch : IDisposable
    {
        readonly string dir;
        readonly Action changed;
        FileSystemWatcher watcher;
        volatile bool broken;
        public StateWatch(string dir, Action changed) { this.dir = dir; this.changed = changed; Ensure(); }
        public bool Ok => watcher != null && !broken;

        /// <summary>沒在盯、或盯著的那個失效了：重新開始</summary>
        public void Ensure()
        {
            if (Ok && Directory.Exists(dir)) return;
            Dispose();
            try
            {
                Directory.CreateDirectory(dir);
                watcher = new FileSystemWatcher(dir, "claude-*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                broken = false;
                watcher.Changed += (_, __) => changed();
                watcher.Created += (_, __) => changed();
                watcher.Renamed += (_, __) => changed();
                watcher.Error += (_, __) => { broken = true; changed(); };
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception e) { Dispose(); Store.Log("監看狀態目錄失敗，改用定時掃描: " + e.Message); }
        }
        public void Dispose() { watcher?.Dispose(); watcher = null; }
    }
}
