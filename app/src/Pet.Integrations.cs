using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 設定頁（settings.html）的狀態和指令 ----------------
        // 接入（Claude Code 外掛、桌面端 MCP）由 Claudia 自己寫配置，見 Pet.Claude.cs。

        public Dictionary<string, object> SettingsState()
        {
            return new Dictionary<string, object>
            {
                ["version"] = Store.Version + " Windows", ["platform"] = "windows", ["appVersion"] = Store.Version,
                ["size"] = Scale, ["textSize"] = TextScale, ["textLinked"] = TextLinked, ["showName"] = ShowName, ["footPanel"] = FootPanel,
                ["aura"] = AuraMode, ["quotaStyle"] = QuotaStyle, ["sysLoad"] = SysLoadShown, ["sysLoadReact"] = SysLoadReact,
                ["clickBounce"] = SettingOn("clickBounce"), ["tumbleActions"] = SettingOn("tumbleActions"), ["idleEnabled"] = SettingOn("idleEnabled"), ["idleFrequency"] = IdleFrequency,
                ["notifyResults"] = Store.AppOn("notifyResults"), ["notifyWaiting"] = Store.AppOn("notifyWaiting"), ["notifyBackgroundOnly"] = Store.AppOn("notifyBackgroundOnly"), ["activityBubble"] = Store.AppOn("activityBubble"), ["activityFull"] = Store.AppOn("activityFull"), ["weather"] = Store.AppOn("weather"), ["weatherShow"] = Store.AppOn("weatherShow"), ["weatherPlace"] = WeatherPlaceState(),
                ["physicsEnabled"] = PhysicsEnabled, ["ceilingBounce"] = CeilingBounce,
                ["physics"] = PhysicsRanges.ToDictionary(k => k.Key, k => PhysicsValue(k.Key)), ["physicsRanges"] = PhysicsRangesForPage(),
                ["hideHotkey"] = HideHotkey, ["hotkeyFailed"] = hotkeyFailed && isLeader,
                ["hotkeys"] = new[] { new Dictionary<string, object> { ["id"] = "off", ["label"] = "不用快速鍵" } }
                    .Concat(HotkeyChoices.Select(h => new Dictionary<string, object> { ["id"] = h.id, ["label"] = h.label })).ToList(),
                ["character"] = current,
                ["characters"] = Characters().Select(c =>
                {
                    // 預設名、配色用記憶體裡的角色清單（LoadCharacters 掃過一遍了），不再每次讀 character.json
                    var info = manifest?["characters"] is Dictionary<string, object> all && all.TryGetValue(c.id, out var v) ? v as Dictionary<string, object> : null;
                    var d = new Dictionary<string, object>
                    {
                        ["id"] = c.id, ["name"] = c.name,
                        ["defaultName"] = info != null && info.TryGetValue("defaultName", out var dn) && dn is string dns ? dns : c.id,
                        ["accent"] = info != null && info.TryGetValue("accent", out var ac) ? ac as string : null,
                        ["custom"] = Store.Names.TryGetValue(c.id, out var n) ? n as string ?? "" : "",
                    };
                    return d;
                }).ToList(),
                ["integrations"] = ClaudeIntegrations(),
                ["runMode"] = Store.Standalone ? "standalone" : "claude",
                ["pets"] = PetList(), ["maxPets"] = Store.MaxPets,
                ["deskLayer"] = DeskLayer,
                ["clickThrough"] = ClickThrough,   // 所有桌寵共用
                ["checkUpdates"] = Store.AppOn("checkUpdates"), ["update"] = UpdateCheck.ForPage(isLeader && updateChecking),   // 檢查更新（UpdateCheck.cs）
            };
        }

        public void HandleSettings(Dictionary<string, object> msg)
        {
            var cmd = msg.TryGetValue("cmd", out var c) ? c as string : null;
            switch (cmd)
            {
                case "set":
                    var key = msg.TryGetValue("key", out var k) ? k as string : null;
                    msg.TryGetValue("value", out var value);
                    var on = value is bool b && b;
                    switch (key)
                    {
                        case "clickBounce": case "tumbleActions": case "idleEnabled": case "idleFrequency": SetBehavior(key, value); break;
                        case "notifyResults": case "notifyWaiting": case "notifyBackgroundOnly": case "checkUpdates": case "activityBubble": case "activityFull": case "weather": case "weatherShow":   // 共用設定
                            if (value is bool) SetApp(key, value); break;
                        case "physicsEnabled": case "ceilingBounce":
                        case "throwPower": case "gravity": case "restitution": case "groundFriction": case "elasticity":
                            SetPhysics(key, value); break;
                        case "size":
                            var v = Math.Min(1.6, Math.Max(0.6, Math.Round(Convert.ToDouble(value) * 100) / 100));
                            // 拖滑塊時每一下都會來：只改記憶體、跟著縮放，檔案停下來再寫；這一頁自己已經顯示了新值，不用整頁重推
                            Store.Settings["size"] = v; Store.SaveSettingsSoon(); ApplySizes(v);
                            return;
                        case "textSize":   // 單獨調文字：同時記為解鎖
                            Store.Settings["textSize"] = Math.Min(1.6, Math.Max(0.6, Math.Round(Convert.ToDouble(value) * 100) / 100));
                            Store.Settings["textLinked"] = false; Store.SaveSettingsSoon(); ApplySizes();
                            return;   // 同上；解鎖狀態這一頁自己已經改了
                        case "textLinked": Store.Settings["textLinked"] = !(value is bool lb) || lb; Store.SaveSettings(); ApplySizes(); break;
                        case "showName": Store.Settings["showName"] = on; Store.SaveSettings(); Js($"setShowName({(on ? "true" : "false")})"); break;
                        case "footPanel": Store.Settings["footPanel"] = on; Store.SaveSettings(); Js($"setFootPanel({(on ? "true" : "false")})"); break;
                        case "hideHotkey": if (value is string hk) SetApp("hideHotkey", hk); break;   // 共用設定：負責人重新註冊
                        case "quotaStyle":
                            if (value is string qs && (qs == "text" || qs == "bars")) { Store.Settings["quotaStyle"] = qs; Store.SaveSettings(); Js($"setQuotaStyle({Q(qs)})"); }
                            break;
                        case "sysLoad": case "sysLoadReact": SetSysLoad(key, value); break;
                        case "weatherPlace": wxSearch = null; SetApp("weatherPlace", value as string ?? ""); break;   // 共用設定：空字串改回按 IP 判斷
                        case "runMode":   // 所有幾隻共用（Store.SetStandalone），別的那幾只一秒內跟上
                            if (value is string rm && (rm == "claude" || rm == "standalone")) { Store.SetStandalone(rm == "standalone"); CheckRunMode(); }
                            break;
                        case "deskLayer": SetDeskLayer(value); break;
                        case "clickThrough": if (value is bool) SetClickThrough(on); break;
                        case "aura":
                            if (value is string m && (m == "auto" || m == "on" || m == "off")) { Store.Settings["auraMode"] = m; Store.SaveSettings(); Js($"setAuraMode({Q(m)})"); }
                            break;
                    }
                    break;
                case "resetPhysics":
                    StopMotion();
                    // Q 彈幅度（elasticity）2026-11-27 挪到「Q 彈」那組，不歸「恢復預設手感」管
                    foreach (var setting in PhysicsRanges) if (setting.Key != "elasticity") Store.Settings.Remove(setting.Key);
                    Store.Settings.Remove("physicsEnabled"); Store.Settings.Remove("ceilingBounce");
                    Store.SaveSettings(); break;
                case "rename":
                    if (msg.TryGetValue("id", out var rid) && rid is string cid && Characters().Any(x => x.id == cid))
                    {
                        var name = (msg.TryGetValue("name", out var nm) ? nm as string ?? "" : "").Trim();
                        if (name == "") Store.Names.Remove(cid); else Store.Names[cid] = name;
                        Store.SaveSettings();
                        RefreshCharacterName(cid);
                        Js($"setName({Q(cid)}, {Q(Characters().First(x => x.id == cid).name)})");
                        hub?.Report();   // 這個名字也是「位置與多開」裡這一隻的名字
                    }
                    break;
                case "pet": HandlePetCommand(msg); break;
                case "weatherSearch": SearchWeatherPlace(msg.TryGetValue("q", out var wq) ? (wq as string ?? "").Trim() : ""); break;
                case "integrate":
                    if (msg.TryGetValue("target", out var t) && t is string target && msg.TryGetValue("action", out var a) && a is string action)
                        ClaudeIntegrate(target, action == "install");
                    break;
                case "action":
                    switch (msg.TryGetValue("name", out var an) ? an as string : null)
                    {
                        case "openCharacters": Open(Store.Characters); break;
                        case "openData": Open(Store.Data); break;
                        case "openUpstream": Open("https://github.com/lokicorvus/crosspet"); break;
                        case "openDshPet": Open("https://github.com/PC2005-cloud/dsh-pet"); break;
                        case "openAboutmePets": Open("https://github.com/hunmer/aboutme-pets"); break;
                        case "openOpenMeteo": Open("https://open-meteo.com/"); break;
                        case "checkUpdate": if (isLeader) CheckUpdateNow(); else hub?.Request("checkUpdate"); break;   // 現在檢查：負責人去問
                        case "openRelease":   // 下載頁：只開 GitHub 上的地址
                            var page = UpdateCheck.Str(UpdateCheck.Load(), "url");
                            Open(page != null && page.StartsWith("https://github.com/", StringComparison.Ordinal) ? page : UpdateCheck.ReleasesPage); break;
                    }
                    break;
            }
            PushSettings();
        }

        /// <summary>設定頁「天氣的位置」：手動指定了沒有、指定的名字、IP 判斷出來的城市名（weather.json 的 place）、這一頁的搜尋結果</summary>
        Dictionary<string, object> WeatherPlaceState()
        {
            var manual = Weather.Manual;
            var d = Weather.Load();
            return new Dictionary<string, object>
            {
                ["manual"] = manual.HasValue, ["name"] = manual?.name,
                ["detected"] = UpdateCheck.Str(d, "for") == "ip" ? UpdateCheck.Str(d, "place") : null,
                ["search"] = wxSearch,
            };
        }

        /// <summary>設定裡搜尋城市（Weather.Search）：結果放在 wxSearch，交給這一隻的設定頁；空字串是收起結果</summary>
        Dictionary<string, object> wxSearch;
        int wxSearchSeq;
        void SearchWeatherPlace(string q)
        {
            var seq = ++wxSearchSeq;
            if (q == "") { wxSearch = null; return; }
            if (q.Length > 60) q = q.Substring(0, 60);
            wxSearch = new Dictionary<string, object> { ["q"] = q, ["busy"] = true };
            Weather.Search(q).ContinueWith(t => ui.BeginInvoke(new Action(() =>
            {
                if (seq != wxSearchSeq) return;   // 又搜了別的
                wxSearch = new Dictionary<string, object> { ["q"] = q, ["results"] = t.Result.results, ["error"] = t.Result.error };
                PushSettings();
            })));
        }

        /// <summary>背景光暈：auto（跟著系統深淺色，深色模式下關）/ on / off</summary>
        static string AuraMode => Store.Settings.TryGetValue("auraMode", out var v) && v is string s && (s == "on" || s == "off") ? s : "auto";

        static void Open(string target) { try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch (Exception e) { Store.Log("開啟失敗: " + e.Message); } }
    }
}
