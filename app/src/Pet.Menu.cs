using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 選單 ----------------
        void FillMenu(Forms.ContextMenuStrip menu)
        {
            menu.Items.Clear();
            Forms.ToolStripMenuItem Item(string text, Action click, bool? check = null)
            {
                var i = new Forms.ToolStripMenuItem(text);
                if (check.HasValue) i.Checked = check.Value;
                i.Click += (_, __) => { try { click(); } catch (Exception e) { Store.Log("選單出錯: " + e); } };
                return i;
            }
            void Sep() => menu.Items.Add(new Forms.ToolStripSeparator());

            menu.Items.Add(Item("摸摸頭", () => Js("handleClick('pat')")));
            menu.Items.Add(Item("戳一下", () => Js("handleClick('poke')")));
            var actions = BuildActionMenu(Item);
            if (actions != null) menu.Items.Add(actions);
            menu.Items.Add(Item("今天的成績", SayDayStats));
            Sep();
            // 待在哪（Claude 視窗裡 / 桌面上）、再來一隻、改名、送走都在設定的「多開」頁裡一次管（2026-11-10 使用者定）
            menu.Items.Add(Item("多開和位置…", () => OpenSettings("pets")));
            menu.Items.Add(Item("設定…", () => OpenSettings()));
            menu.Items.Add(Item("回到預設位置", Recenter));
            menu.Items.Add(Item(HotkeyLabel != null ? $"暫時隱藏（{HotkeyLabel}）" : "暫時隱藏", () => SetUserHidden(true)));
            // 滑鼠穿透所有桌寵一起開關：開了以後點不到她們、右鍵不出選單，要從系統匣圖示關
            menu.Items.Add(Item("滑鼠穿透（點選落到後面的視窗）", () => SetClickThrough(!ClickThrough), ClickThrough));
            Sep();
            menu.Items.Add(Item("退出", QuitSelf));   // 只走這一隻（2026-11-27 使用者定：每隻平級，選單一樣）
            SoftMenu.Apply(menu);
        }

        /// <summary>右鍵「今天的成績」：把各工作階段今天的統計加起來（DayStats），她用氣泡一句一句說</summary>
        void SayDayStats() => Js($"sayLines({Store.Json.Serialize(DayStats.Summary(Store.State, DateTime.Now))})");

        /// <summary>系統匣（負責人才有）是整個程式的入口：管的是所有桌寵</summary>
        void FillTrayMenu(Forms.ContextMenuStrip menu)
        {
            menu.Items.Clear();
            Forms.ToolStripMenuItem Item(string text, Action click, bool? check = null)
            {
                var i = new Forms.ToolStripMenuItem(text);
                if (check.HasValue) i.Checked = check.Value;
                i.Click += (_, __) => { try { click(); } catch (Exception e) { Store.Log("系統匣選單出錯: " + e); } };
                return i;
            }
            menu.Items.Add(Item("叫她們出來", ShowAgain));
            menu.Items.Add(Item(HotkeyLabel != null ? $"暫時隱藏（{HotkeyLabel}）" : "暫時隱藏", () => SetUserHidden(true)));
            menu.Items.Add(Item("滑鼠穿透（點選落到後面的視窗）", () => SetClickThrough(!ClickThrough), ClickThrough));
            menu.Items.Add(Item("設定…", () => OpenSettings()));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(Item("全部退出", () => hub?.Request("quitAll")));
            SoftMenu.Apply(menu);
        }

        // ---------------- 右鍵「動作」（本地加的，仿 dsh-pet：動作 → 分組 → 具體動作） ----------------
        // 動作列表從當前角色資料夾裡的立繪讀（和 Store.Sprites 同一套規則：檔名去掉 -2/-3 是姿態名），
        // 認得的姿態按分組配中文名，不認得的放「其他」。點一下演 6 秒，然後回到待機。
        static readonly (string group, string[] poses)[] ActionGroups =
        {
            // 2026-11-10 重排：狀態類（日常 / 工作 / 心情 / 互動 / 問候）→ 閒置隨機（小動作 / Claude 梗 / 才藝 / 玩耍 / 手工 / 吃喝）→ 日曆（節日按日期、四季按季節）→ 走路、餘額。
            // 只是選單裡放哪；閒置隨機按 character.json 的 idle 分組抽，和這裡無關
            ("日常", new[] { "idle", "hum", "stretch", "yawn", "sleeping", "clawd" }),
            ("工作", new[] { "listening", "thinking", "reading", "searching", "writing", "running", "delegating", "compact", "busy", "swamped", "asking", "sorry" }),
            ("心情", new[] { "happy", "proud", "surprised", "oops", "annoyed", "puffed", "redhot", "sulk", "coaxed", "forgiven" }),
            ("互動", new[] { "pat", "pout", "bye", "bonk", "stagger", "fallen", "faceplant", "dizzy" }),
            ("問候", new[] { "greet_morning", "greet_noon", "greet_afternoon", "greet_evening", "greet_night" }),
            ("小動作", new[] { "look", "tap", "cube", "bubbles", "pen_spin", "finger_count", "nails", "scratch", "eye_rub", "tummy", "toes", "leg_bounce", "hand_flick", "wrist_roll" }),
            ("Claude 梗", new[] { "token", "mutter", "mutter_lazy", "abacus", "gamer" }),
            ("才藝", new[] { "cards", "dove", "flower", "bookspirit", "animals", "butterflies", "juggle", "flute", "violin", "leaf_flute", "glass_harp", "air_guitar", "music_box", "woodfish", "dance_skirt", "dance_otaku", "dance_swing", "curtsy", "dressup" }),
            ("玩耍", new[] { "toycar", "update", "watergun", "gomoku", "top", "cat", "shuttlecock", "rockinghorse", "pagebeat", "detective", "jenga", "dandelion", "forehead_flick", "bubble_wrap", "skip_stone", "diabolo", "hat_toss", "apple_toss", "dice", "cats_cradle", "shadow_step", "umbrella_spin", "plate_spin" }),
            ("手工", new[] { "beads", "paper_boat", "clay", "ink", "grasshopper" }),
            ("吃喝", new[] { "rice", "onigiri", "soup", "fishbone", "hotpot", "crab", "snack", "chocolate", "pudding", "cracker", "honey", "sweet_potato", "chestnut", "corn", "watermelon", "shaved_ice", "soda" }),
            ("節日", new[] { "fest_newyear", "laba", "fest_spring", "fest_lantern", "qingtuan", "fest_dragonboat", "qixi", "zhongyuan", "fest_midautumn", "chongyang", "chongyanggao", "fest_halloween", "fest_christmas" }),
            ("四季", new[] { "kite", "raindrop", "clear_umbrella", "windy", "sunshade", "fan", "cicada", "leaves", "hand_warmer", "warm_breath", "snowflake", "snow_step" }),
            ("走路", new[] { "walk_crab", "walk_float", "run_left" }),
            ("餘額", new[] { "quota_full", "quota_jingle", "quota_count", "quota_empty", "quota_broke", "tired" }),
        };
        static readonly Dictionary<string, string> ActionNames = new Dictionary<string, string>
        {
            ["idle"] = "待機", ["hum"] = "哼歌", ["stretch"] = "伸懶腰", ["yawn"] = "打哈欠", ["tired"] = "累了", ["sleeping"] = "睡覺", ["clawd"] = "抱 Clawd",
            ["listening"] = "聽你說", ["thinking"] = "思考", ["reading"] = "看書", ["writing"] = "寫東西", ["running"] = "敲指令", ["searching"] = "查資料",
            ["delegating"] = "派任務", ["compact"] = "整理記憶", ["busy"] = "忙碌",
            ["swamped"] = "忙不過來", ["update"] = "拆禮物",
            ["happy"] = "開心", ["proud"] = "得意", ["surprised"] = "吃驚", ["oops"] = "哎呀", ["sorry"] = "道歉", ["asking"] = "有事問你",
            ["annoyed"] = "不耐煩", ["puffed"] = "鼓臉", ["redhot"] = "紅溫", ["sulk"] = "賭氣", ["coaxed"] = "被哄", ["forgiven"] = "原諒你了", ["dizzy"] = "暈乎乎",
            ["pat"] = "被摸頭", ["pout"] = "傲嬌", ["bye"] = "再見",
            ["bonk"] = "撞頭", ["stagger"] = "站不穩", ["fallen"] = "摔倒", ["faceplant"] = "趴地",
            ["greet_morning"] = "早安", ["greet_noon"] = "中午好", ["greet_afternoon"] = "下午好", ["greet_evening"] = "晚上好", ["greet_night"] = "晚安",
            ["fest_newyear"] = "元旦迎新", ["fest_spring"] = "春節舞獅", ["fest_lantern"] = "元宵吃湯圓", ["fest_dragonboat"] = "端午吃粽子",
            ["look"] = "東張西望", ["tap"] = "敲桌面", ["cube"] = "玩魔術方塊", ["bubbles"] = "吹泡泡",
            ["bookspirit"] = "書靈現世", ["flower"] = "憑空生花", ["dove"] = "變鴿子",
            ["snack"] = "偷吃零食", ["token"] = "吃 Token", ["mutter"] = "對螢幕碎碎念", ["gamer"] = "玩遊戲氣急敗壞",
            ["animals"] = "動物環繞", ["butterflies"] = "蝴蝶蜜蜂",
            ["juggle"] = "三球拋接", ["cards"] = "撲克魔術", ["flute"] = "吹笛子", ["violin"] = "小提琴", ["dance_skirt"] = "裙襬舞", ["dance_otaku"] = "宅舞", ["dance_swing"] = "搖擺舞", ["dressup"] = "換裝試色",
            ["toycar"] = "玩具汽車", ["watergun"] = "玩水槍", ["gomoku"] = "下五子棋", ["top"] = "抽陀螺", ["cat"] = "摸貓", ["shuttlecock"] = "踢毽子", ["rockinghorse"] = "騎木馬", ["pagebeat"] = "拍書打節奏", ["detective"] = "小偵探",
            ["rice"] = "吃白飯", ["hotpot"] = "涮火鍋", ["crab"] = "吃大閘蟹", ["watermelon"] = "吃西瓜", ["qingtuan"] = "清明吃青團", ["laba"] = "臘八喝粥", ["chongyanggao"] = "重陽吃糕",
            ["kite"] = "放風箏", ["fan"] = "搖扇納涼", ["leaves"] = "被落葉淹沒", ["qixi"] = "七夕穿針", ["zhongyuan"] = "中元放河燈", ["chongyang"] = "重陽賞菊",
            ["walk_crab"] = "螃蟹步", ["walk_float"] = "飄著走", ["run_left"] = "往左跑",
            ["quota_full"] = "錢袋滿溢", ["quota_jingle"] = "金袋叮噹", ["quota_count"] = "數金皺眉", ["quota_empty"] = "袋空如洗", ["quota_broke"] = "分文不剩",
            ["fest_midautumn"] = "中秋賞月",["fest_halloween"] = "萬聖節討糖", ["fest_christmas"] = "聖誕裝點彩樹",
            // 2026-11-07 接入的作者新動作
            ["toes"] = "伸腳趾", ["nails"] = "咬指甲", ["scratch"] = "抓癢", ["leg_bounce"] = "抖腿", ["finger_count"] = "掰手指", ["eye_rub"] = "揉眼睛", ["tummy"] = "摸肚子", ["hand_flick"] = "甩手甩水", ["wrist_roll"] = "轉手腕", ["pen_spin"] = "轉筆", ["leaf_flute"] = "吹葉笛", ["glass_harp"] = "彈玻璃杯沿", ["air_guitar"] = "空氣吉他", ["music_box"] = "手搖八音盒", ["woodfish"] = "敲木魚", ["curtsy"] = "淑女屈膝禮", ["jenga"] = "疊疊樂", ["dandelion"] = "吹蒲公英", ["forehead_flick"] = "彈腦門", ["bubble_wrap"] = "戳泡泡紙", ["skip_stone"] = "打水漂", ["diabolo"] = "抖空竹", ["hat_toss"] = "拋帽接帽", ["apple_toss"] = "拋接小蘋果", ["dice"] = "搖骰盅", ["cats_cradle"] = "翻花繩", ["shadow_step"] = "踩影子", ["umbrella_spin"] = "轉傘", ["plate_spin"] = "轉盤子", ["chocolate"] = "分巧克力", ["shaved_ice"] = "刨冰屑", ["chestnut"] = "剝栗子", ["pudding"] = "吸布丁", ["cracker"] = "咬脆餅", ["corn"] = "啃玉米", ["soup"] = "喝湯吹涼", ["fishbone"] = "挑魚刺", ["onigiri"] = "捏飯糰", ["soda"] = "搖汽水瓶", ["sweet_potato"] = "烤地瓜", ["honey"] = "舀蜂蜜", ["sunshade"] = "舉手遮陽偷看", ["snow_step"] = "原地踏雪", ["cicada"] = "聽蟬", ["hand_warmer"] = "抱暖手爐", ["snowflake"] = "掌心接雪花", ["raindrop"] = "接雨滴", ["warm_breath"] = "搓手哈氣取暖", ["clear_umbrella"] = "撐透明小傘", ["windy"] = "被風吹亂髮型", ["beads"] = "串珠鏈", ["paper_boat"] = "折小紙船", ["clay"] = "捏陶土", ["ink"] = "磨墨", ["grasshopper"] = "編草蚱蜢", ["abacus"] = "撥算盤珠", ["mutter_lazy"] = "犯懶碎碎念",
        };

        Forms.ToolStripMenuItem BuildActionMenu(Func<string, Action, bool?, Forms.ToolStripMenuItem> item)
        {
            if (string.IsNullOrEmpty(current)) return null;
            var dir = Store.CharacterDir(current);
            if (!Directory.Exists(dir)) return null;
            var have = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in Directory.GetFiles(dir))
            {
                var ext = Path.GetExtension(f);
                if (!ext.Equals(".webp", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".png", StringComparison.OrdinalIgnoreCase)) continue;
                var stem = Path.GetFileNameWithoutExtension(f);
                if (!SpritePath.IsSprite(stem) || stem == "idle-blink") continue;
                var p = stem.Split('-')[0];
                have.Add(p);
            }
            // 只有動畫、沒有靜態立繪的姿態（被動畫替換的那些、東張西望、餘額錢袋……）：影片或精靈圖在 anim\ 裡才列出來；hidden 的不進選單
            if (Store.ReadJson(Path.Combine(dir, "character.json"))?.TryGetValue("animations", out var a) == true && a is Dictionary<string, object> anims)
                foreach (var kv in anims)
                {
                    if (!(kv.Value is Dictionary<string, object> cfg) || (cfg.TryGetValue("hidden", out var h) && h is bool hb && hb)) continue;
                    if (cfg.TryGetValue("sheets", out var s) && s is object[] names &&
                        names.OfType<string>().Any(n => File.Exists(Path.Combine(dir, SpritePath.AnimDir, n + ".webm")) || File.Exists(Path.Combine(dir, SpritePath.AnimDir, n + ".webp")))) have.Add(kv.Key);
                }
            if (have.Count == 0) return null;

            var root = new Forms.ToolStripMenuItem("動作");
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (group, poses) in ActionGroups)
            {
                var sub = new Forms.ToolStripMenuItem(group);
                foreach (var p in poses)
                {
                    if (!have.Contains(p)) continue;
                    used.Add(p);
                    var pose = p;
                    sub.DropDownItems.Add(item(ActionNames.TryGetValue(p, out var n) ? n : p, () => PlayAction(pose), null));
                }
                if (sub.DropDownItems.Count > 0) root.DropDownItems.Add(sub);
            }
            // busy_left / busy_right 只在關掉動畫時給「忙碌」當後備（2026-11-24 忙碌換成一整段動畫），不進選單
            var others = have.Where(p => !used.Contains(p) && p != "busy_left" && p != "busy_right" && p != "swamped_left" && p != "swamped_right").OrderBy(p => p, StringComparer.Ordinal).ToList();
            if (others.Count > 0)
            {
                var sub = new Forms.ToolStripMenuItem("其他");
                foreach (var p in others) { var pose = p; sub.DropDownItems.Add(item(p, () => PlayAction(pose), null)); }
                root.DropDownItems.Add(sub);
            }
            return root.DropDownItems.Count > 0 ? root : null;
        }

        void PlayAction(string pose)
        {
            // 姿態名只來自檔名，這裡再擋一次引號/反斜槓，免得拼進指令碼出問題
            if (pose.IndexOfAny(new[] { '\'', '"', '\\', '\n', '\r' }) >= 0) return;
            // 動畫動作按片長自己回到待機，不再 6 秒後被切掉
            Js("(function(p){ if (typeof show !== 'function') return; if (typeof showNow === 'function') showNow(p); else show(p, true);" +
               " clearTimeout(window.__claudiaMenuTimer);" +
               " if (typeof playThrough === 'function' && playThrough(p)) return;" +   // 派任務這類迴圈動作：整段播一遍再回待機（character.json 的 menu: full）
               " if (typeof anim === 'function' && anim(p) && anim(p).walk && typeof startWalk === 'function' && startWalk(p)) return;" +
               " if (typeof anim === 'function' && anim(p) && transientMs(p)) return;" +
               " window.__claudiaMenuTimer = setTimeout(function(){ if (pose === p) show('idle', true); }, 6000); })('" + pose + "')");
        }
    }
}
