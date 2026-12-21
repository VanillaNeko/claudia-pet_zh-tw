using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 跟 Claude 聊天（ClaudeChat + ChatWindow，雙擊額度那一塊開啟）----------------
        // 每次開視窗都是新的對話（之前的在歷史裡）；Claude 還在回答時關掉視窗，指令列跑完這一輪再退。
        // 多開時每隻是獨立的程序：用一把跨程序的鎖讓同時只有一隻在聊，免得兩個指令列接同一段對話
        const string ChatLockName = @"Local\ClaudiaPetChat";
        ClaudeChat chat;
        ChatWindow chatWindow;
        Mutex chatLock;
        DispatcherTimer chatTimer;
        int chatWakePosted;
        bool chatExitHooked, chatCleared, chatBusyShown;
        string chatStatusShown = "";
        readonly Stopwatch chatClock = Stopwatch.StartNew();

        void OpenChat()
        {
            if (chatWindow != null && chatWindow.IsOpen) { chatWindow.Activate(); return; }
            if (chat == null)
            {
                if (ClaudeChat.CliPath == null) { Js($"say({Q("找不到 Claude Code 指令列，沒辦法聊天…")})"); return; }
                if (!TakeChatLock()) { Js($"say({Q("聊天視窗開在另一隻那邊了")})"); return; }
                chat = new ClaudeChat(WakeChat, null);
                if (!chatExitHooked) { chatExitHooked = true; Application.Current.Exit += (_, __) => DisposeChat(exiting: true); }
            }
            else if (!chat.Working && !chat.Waiting && (chat.SessionId != null || chat.Entries.Count > 0))
            {
                chat.NewChat();   // 上一段已經說完了：重新開始（之前的在歷史裡）
            }
            chatCleared = true;
            var w = new ChatWindow(env);
            w.SendRequested += text => { chat?.Send(text); ChatTick(); };
            w.StopRequested += () => chat?.Interrupt();
            w.NewChatRequested += () => { chat?.NewChat(); chatCleared = true; ChatTick(); };
            w.PermissionAnswered += (id, allow) => { chat?.Answer(id, allow); ChatTick(); };
            w.ModelRequested += value => { chat?.SetModel(value); ChatTick(); };
            w.EffortRequested += value => { chat?.SetEffort(value); ChatTick(); };
            w.HistoryRequested += () => w.ShowHistory(ChatTranscript.List(ClaudeChat.Folder), chat?.SessionId);
            w.DeleteRequested += id =>
            {
                // 正在用的那段不刪：指令列可能還在寫（頁面也沒給它刪除鈕）
                if (string.IsNullOrEmpty(id) || id == chat?.SessionId) return;
                Task.Run(() => ChatTranscript.Delete(ClaudeChat.Folder, id));
            };
            w.OpenRequested += id =>
            {
                if (chat == null || string.IsNullOrEmpty(id) || id == chat.SessionId) return;
                chat.Open(id);
                chatCleared = true;
                ChatTick();
            };
            w.Ready += () =>
            {
                if (chat == null) return;
                chat.CommandsChanged = chat.Commands.Count > 0;
                chat.UsageChanged = chat.SuggestionChanged = chat.ModelsChanged = true;
                foreach (var e in chat.Entries) e.Dirty = true;
                chat.Changed = true;
                chatBusyShown = !chat.Busy;   // 狀態重送一遍
                ChatTick();
            };
            w.Activated += () => { chat?.RefreshUsage(chatClock.Elapsed.TotalSeconds); WakeChat(); };   // 別處用掉的額度
            w.Closed += () => { if (chatWindow == w) chatWindow = null; ChatTick(); };
            chatWindow = w;
            w.Show();
            chat.Warm(chatClock.Elapsed.TotalSeconds);   // 先拿 / 指令清單和額度，第一句也回得快
            if (chatTimer == null)
            {
                chatTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                chatTimer.Tick += (_, __) => ChatTick();
            }
            chatTimer.Start();
        }

        /// <summary>按了聊天那張工作階段卡片：host 是開聊天的那隻桌寵的程序。
        /// 是自己就把視窗叫出來（關了但 Claude 還在回答的，重新開視窗接著看）；是別隻就按標題找它的聊天視窗</summary>
        void FocusChat(int host)
        {
            if (host == Process.GetCurrentProcess().Id)
            {
                if (chat != null) OpenChat();
                else Js($"say({Q("那段聊天已經結束了，雙擊額度可以再開")})");
                return;
            }
            var ok = false;
            try { ok = SessionWindow.Focus(host, "claudia-pet.exe", null, ChatWindow.Title); }
            catch (Exception e) { Store.Log("切到聊天視窗出錯: " + e.Message); }
            if (!ok) Js($"say({Q("那隻的聊天視窗關掉了")})");
        }

        bool TakeChatLock()
        {
            if (chatLock != null) return true;
            var m = new Mutex(false, ChatLockName);
            bool got;
            try { got = m.WaitOne(0); } catch (AbandonedMutexException) { got = true; }
            if (!got) { m.Dispose(); return false; }
            chatLock = m;
            return true;
        }

        /// <summary>背景執行緒（指令列有輸出）叫醒介面執行緒：合併成一次</summary>
        void WakeChat()
        {
            if (Interlocked.Exchange(ref chatWakePosted, 1) == 1) return;
            ui.BeginInvoke(DispatcherPriority.Background, new Action(() => { Interlocked.Exchange(ref chatWakePosted, 0); ChatTick(); }));
        }

        /// <summary>處理指令列的輸出，把變了的推給視窗；視窗關了、也沒在忙（沒有回合、沒有背景工作），就整個收掉（停指令列、放鎖）</summary>
        void ChatTick()
        {
            if (chat == null) return;
            try
            {
                chat.Pump(chatClock.Elapsed.TotalSeconds);
                if (chatWindow == null || !chatWindow.IsOpen)
                {
                    if (!chat.Working || chat.Waiting) DisposeChat();   // 等回答的沒人能答了：一起收掉；背景工作還在跑的等它跑完
                    return;
                }
                if (!chatWindow.IsReady) return;
                var w = chatWindow;
                if (chat.CommandsChanged) { chat.CommandsChanged = false; w.SetCommands(chat.Commands); }
                if (chat.UsageChanged) { chat.UsageChanged = false; w.SetUsage(chat.Limits, chat.ContextUsed, chat.ContextWindow); }
                if (chat.ModelsChanged)
                {
                    chat.ModelsChanged = false;
                    w.SetModels(chat.Models, chat.Model, chat.ActiveModel, chat.ActiveModel == null ? null : chat.ModelName(chat.ActiveModel),
                                chat.Efforts, chat.Effort, chat.ActiveEffort);
                }
                if (chat.SuggestionChanged) { chat.SuggestionChanged = false; w.SetSuggestion(chat.Suggestion); }
                if (!chat.Changed) return;
                chat.Changed = false;
                if (chatCleared) { chatCleared = false; w.Clear(); }
                foreach (var e in chat.Entries)
                    if (e.Dirty) { e.Dirty = false; w.Show(e); }
                string status = chat.Waiting ? "等你回答" : chat.Busy ? "工作中…（Esc 停止）" : "";
                if (chat.Busy != chatBusyShown || status != chatStatusShown)
                {
                    chatBusyShown = chat.Busy;
                    chatStatusShown = status;
                    w.SetBusy(chat.Busy, status);
                }
            }
            catch (Exception e) { Store.Log("聊天出錯: " + e); }
        }

        /// <summary>exiting：程式要結束了，等指令列退出再走（平時在背景收，不卡介面）</summary>
        void DisposeChat(bool exiting = false)
        {
            chatTimer?.Stop();
            chatWindow?.Close();
            chatWindow = null;
            var c = chat; chat = null;
            try { if (exiting) c?.Dispose(); else c?.Close(); } catch (Exception e) { Store.Log("聊天收尾出錯: " + e.Message); }
            if (chatLock != null)
            {
                try { chatLock.ReleaseMutex(); } catch { }
                chatLock.Dispose();
                chatLock = null;
            }
        }
    }
}
