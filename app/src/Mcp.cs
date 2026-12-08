using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Claudia
{
    /// <summary>
    /// claudia-pet.exe --mcp：寫在 Claude 桌面端的 claude_desktop_config.json 裡的本地 MCP 服務。
    /// 它不給 Claude 提供任何工具，只借 MCP 的生命週期：Claude 一開啟就拉起它，它把桌寵叫出來（Ensure），
    /// 然後一直等著，Claude 關掉時關掉它。這樣只用對話、不開 Code 工作階段時，桌寵也跟著 Claude 出現。
    /// 協議：一行一個 JSON-RPC 訊息（MCP 的 stdio 傳輸），只回 initialize、ping 和空的 tools/list。
    /// </summary>
    static class Mcp
    {
        public static void Run()
        {
            Store.Log("MCP 服務啟動：" + Ensure.Run());
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (line.Trim() == "") continue;
                Dictionary<string, object> msg;
                try { msg = Store.Json.DeserializeObject(line) as Dictionary<string, object>; } catch { continue; }
                if (msg == null || !msg.TryGetValue("id", out var id) || id == null) continue;   // 通知（notifications/*）不用回
                var method = msg.TryGetValue("method", out var m) ? m as string : null;
                object result = null, error = null;
                switch (method)
                {
                    case "initialize":
                        var p = msg.TryGetValue("params", out var pv) ? pv as Dictionary<string, object> : null;
                        result = new Dictionary<string, object>
                        {
                            ["protocolVersion"] = p != null && p.TryGetValue("protocolVersion", out var ver) && ver is string v ? v : "2024-11-05",
                            ["capabilities"] = new Dictionary<string, object> { ["tools"] = new Dictionary<string, object>() },
                            ["serverInfo"] = new Dictionary<string, object> { ["name"] = Store.AppName, ["version"] = Store.Version },
                            ["instructions"] = Store.AppName + " 是 Claude 娘桌寵，只借這個連線跟著 Claude 開啟和關閉，不提供工具。",
                        };
                        break;
                    case "ping": result = new Dictionary<string, object>(); break;
                    case "tools/list": result = new Dictionary<string, object> { ["tools"] = new object[0] }; break;
                    default: error = new Dictionary<string, object> { ["code"] = -32601, ["message"] = Store.AppName + " 不提供這個功能：" + method }; break;
                }
                var reply = new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id };
                if (error != null) reply["error"] = error; else reply["result"] = result;
                try { output.WriteLine(Store.Json.Serialize(reply)); } catch { break; }
            }
            Store.Log("MCP 服務結束（Claude 關掉了連線）");
        }
    }
}
