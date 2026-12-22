# claudia-pet_zh-tw

<img src="icon/AppIcon.png" width="144" alt="claudia 抱著 Clawd 的圖示">

claudia-pet 是 Windows 上的 Claude 桌寵，名字叫 claudia。她待在桌面上，接上 Claude Code 後會跟著 Claude 的工作狀態做動作，陪你寫程式碼。

本儲存庫是 [kirito1207/claudia-pet](https://github.com/kirito1207/claudia-pet)（下稱「上游」）0.5.2 的繁體中文（台灣）fork，之後獨立維護，版本號也自己編。問題請回報到本儲存庫的 [Issues](https://github.com/VanillaNeko/claudia-pet_zh-tw/issues)，不用回上游。

這是非官方同人專案，與 Anthropic 無關。程式碼和素材的出處見文末[來源與授權](#來源與授權)。

## 她會做什麼

- **跟著 Claude Code 工作**：思考、讀檔案、寫程式碼、跑指令、等你回答、完成、出錯，各有動作和台詞；氣泡會說 Claude 正在做什麼，測試、建置、commit、push 後也會說一句。
- **看顧多個工作階段**：同時工作時，身邊每個工作階段一張小卡片，寫著專案資料夾名，按一下切到那個視窗。
- **任務通知**：完成、出錯或等你授權、回答時彈 Windows 通知，寫明哪個專案，按一下切過去；正看著那個視窗時不打擾。
- **顯示額度**：腳下是 Claude 的 5 小時 / 每週額度條，標的是已用百分比。
- **說成績**：今天或最近 7 天跑了幾輪、多久、改了幾個檔案、測試紅綠幾次。
- **電腦負載和天氣**（預設關）：腳下顯示 CPU / 記憶體 / 系統碟 / 網路，頭上顯示天氣貼紙，小動作和台詞也可以跟著天氣。
- **可以互動**：摸頭、拖曳、扔出去；晃太久會生氣，要哄。
- **閒著也有事做**：哼歌、伸懶腰、吃東西、走動、睡覺，還有時段問候和節日裝扮。

## 安裝

需要 Windows 11、.NET Framework 4.8 和 Microsoft Edge WebView2 執行階段（後兩者 Windows 11 內建）。不需要管理員權限，也不會加開機自動啟動。

**直接下載**：從 [Releases](https://github.com/VanillaNeko/claudia-pet_zh-tw/releases) 下載 `claudia-pet-版本號-win.zip`，解壓縮到固定的資料夾（例如 `%LOCALAPPDATA%\Programs\claudia-pet`），按兩下 `claudia-pet.exe`。

目前版本是 1.1.0（2026-12-22）。升級時先在選單按「退出」，刪掉舊的程式資料夾，再把新版解壓縮到同一個位置；設定和資料在 `%USERPROFILE%\.claudia`，不受影響。

**自己建置**：需要 PowerShell 7，不用裝 .NET SDK 或 Visual Studio。第一次會從 nuget.org 下載 WebView2 SDK。在專案根目錄執行：

```powershell
pwsh -NoProfile -File scripts/build.ps1
pwsh -NoProfile -File scripts/install.ps1
```

程式裝在 `%LOCALAPPDATA%\Programs\claudia-pet`，設定、記錄檔和狀態檔案在 `%USERPROFILE%\.claudia`。

### 接入 Claude Code

右鍵她 →「設定…」→「接入 Claude」→「接入」，新開的 Code 工作階段開始生效。工作狀態、額度和通知都靠這個外掛；沒接入時，她只有閒著時的動作和互動。

- 也可以執行 `claudia-pet.exe --connect plugin`，或在安裝時加 `install.ps1 -Connect`。
- 接入會改 `~/.claude/settings.json`，改之前先備份成 `settings.json.bak-claudia-時間`（保留最近 3 份），其他內容和排版不變。
- 移動程式資料夾後要重新接入一次。
- 從 1.0.0 升級時，以前接過的「Claude 桌面版（MCP）」會自動撤掉，一樣先備份。

### 解除安裝

```powershell
pwsh -NoProfile -File scripts/uninstall.ps1
```

會撤銷接入並刪除程式和資料；加 `-KeepData` 保留設定和資料。

## 怎麼操作她

| 操作 | 效果 |
|---|---|
| 左鍵按一下 | 摸頭；生氣時是哄她，睡著時叫醒她 |
| 按住左鍵拖曳 | 跟著滑鼠走，可以拖到另一塊顯示器；快速鬆手會扔出去 |
| 按住來回晃 | 累積「紅溫值」，見[互動和情緒](#互動和情緒) |
| 右鍵 | 選單：動作、今天的成績、最近 7 天的成績、設定、回到預設位置、暫時隱藏、滑鼠穿透、退出 |
| 右鍵 →「動作」 | 依分組列出全部動作，點一個就演 |
| 按一下工作階段卡片 | 切到那個工作階段的視窗 |
| 系統匣圖示 | 按兩下叫她出來；右鍵有較短的選單。開了滑鼠穿透後點不到她，要從這裡關 |
| `Ctrl+Alt+P`（可改） | 暫時隱藏 / 顯示 |

她會記住位置。Claude Code 工作階段開始時，外掛會叫她出來；但從選單「退出」後不會再自動出來，直到重開機或你自己開啟 `claudia-pet.exe`。

## 動作和觸發方式

### 跟著 Claude Code 工作

| 動作 | 什麼時候出現 |
|---|---|
| 聽你說 → 思考 | 你送出訊息；之後兩次工具呼叫之間也是思考 |
| 看書 / 寫東西 / 查資料 | Claude 讀或搜尋檔案 / 修改檔案 / 上網 |
| 派任務 | Claude 派子任務 |
| 敲指令 | 執行指令和其他工具 |
| 整理記憶 | 壓縮上下文 |
| 有事問你 | Claude 提問、請求授權，或 MCP 要你填寫；會一直等你 |
| 開心 / 得意 | 一輪完成；用了 8 次以上工具或跑了 5 分鐘以上是得意。3 分鐘以上會說花了多久 |
| 哎呀 / 吃驚 | 出錯或被拒絕 / 你中途打斷 |
| 道歉 | 出錯或被打斷後 3 分鐘內你又傳了訊息：「You're absolutely right!」 |
| 忙碌 / 忙不過來 | 2 個 / 3 個以上工作階段同時在忙。卡片最多 4 張，多的顯示 +N |
| 錢袋（滿溢、叮噹、皺眉、空、分文不剩） | 剩得較少的那個額度跨過 80%、50%、25%、10% 時演一次；當時在忙的話，15 分鐘內閒下來會補演 |
| 累了 | 額度剩 15% 以下，她閒著時；平時偶爾也當成小動作 |

完成或出錯的那句話會留在氣泡裡，直到你回到那個視窗、點她、拖她或傳下一則訊息，最長 8 小時。工作動作 3 分鐘沒有新訊息時，她會自己回到待機。

### 閒著時

- **小動作**：依「活躍程度」約每 90 / 45 / 20 秒一次，不會打斷工作、拖曳或你在選單裡選的動作。吃喝偏在飯點，時令動作看季節；開了「跟著天氣」就看窗外的天氣。
- **睡覺**：你和 Claude 都 10 分鐘沒動靜，她會睡到你碰鍵盤或滑鼠；你還在用電腦、但 Claude 很久沒動靜時，偶爾打盹 1–3 分鐘。
- **問候**：早上、中午、下午、晚上、深夜第一次見面時各一次；開了「跟著天氣」會接一句天氣。
- **節日**：元旦、春節（初一到初七）、元宵、端午、中秋、萬聖節、聖誕（12 月 24–25 日）。農曆日期內建到 2036 年。
- **電腦很忙**：CPU 持續 90% 以上超過 10 秒時說一句，10 分鐘最多一次。

### 互動和情緒

- **生氣**：晃得越久，依序是不耐煩、鼓臉、紅溫，再背過身賭氣。摸頭可以哄；賭氣時要連摸 3 下，或等 45 秒自己消氣。晃得不夠久只會頭暈。
- **工作中被晃**：先抱怨一句，等這一輪做完再發作；等你回答時只會催你。
- **碰邊**：扔出去撞到螢幕邊，偶爾會撞頭、摔倒或趴地，按一下扶她起來。

## 設定

右鍵 →「設定…」。

| 頁面 | 可以改什麼 |
|---|---|
| 外觀 | 大小（60%–160%）、額度、電腦負載、頭上顯示天氣、背景光暈 |
| 互動 | Q 彈和幅度、碰邊動作、拖曳和拋擲的手感 |
| 閒置 | 隨機小動作和活躍程度、跟著天氣、天氣的位置 |
| 接入 Claude | 外掛接入和撤銷、氣泡說明的兩個開關、Windows 通知 |
| 通用 | 置頂方式（始終 / 全螢幕時讓開 / 不置頂）、隱藏快速鍵、滑鼠穿透、開啟角色和資料資料夾、版本和檢查更新 |
| 關於 | 來源和授權 |

電腦負載的「系統碟」是磁碟忙碌程度，不是容量；網路是實體網卡的下載 / 上傳量。

## 連網和本機資料

claudia-pet 不向任何模型 API 發請求，動作和台詞都是預設的。

### 連網

會連網的只有下面幾項，請求只帶程式名當 User-Agent：

| 功能 | 預設 | 什麼時候、送什麼 |
|---|---|---|
| 檢查更新 | **開** | 一天最多一次，向 GitHub 問本儲存庫的最新版本號；不自動下載 |
| 跟著天氣、頭上顯示天氣 | 關 | 任一個開著時，一小時最多一次：依 IP 向 [geojs.io](https://www.geojs.io/) 查大概位置，再把經緯度送到 [Open-Meteo](https://open-meteo.com/) 查天氣 |
| 搜尋天氣的位置 | 手動 | 按「搜尋」時，把你打的地名送到 Open-Meteo |

- IP 位置不準時（公司網路、VPN），可以在「閒置 → 天氣的位置」搜尋城市或直接貼座標；指定後就不再查 IP 位置。
- 依 IP 查到的經緯度不存檔，只記天氣、查詢時間和位置的名字；你手動指定的座標會存在本機資料目錄。

### 外掛寫了什麼

外掛只在本機的 `%USERPROFILE%\.claudia\state` 寫小檔案：

- **狀態**：目前動作、工具名、工作階段編號、額度百分比、通知事件。
- **卡片**：專案資料夾名（不含完整路徑）、所在視窗的處理程序編號（PID）和程式名。
- **指令結果**：只記類別（測試、建置、commit、push）和成敗。
- **成績**：次數、秒數和改過檔案的路徑短雜湊；超過 8 天自動刪除。
- **氣泡說明**：由「接入 Claude」頁的兩個開關決定，只保留最新一句：

| 開關 | 寫什麼 |
|---|---|
| 「氣泡顯示 Claude 在做什麼」關 | 只寫工具名 |
| 開（預設） | 最多 80 字元：檔名、網址的主機名、Claude 給指令寫的說明（沒有就只寫程式名）；不寫搜尋關鍵字 |
| 再開「顯示完整內容」（預設關） | 另加指令參數、搜尋關鍵字和 Claude 呼叫工具前說的話 |

「顯示完整內容」會把像密碼、token 的字串換成 `***`，但**不保證遮得乾淨**，分享畫面前建議關掉。

## 已知限制

- 只在 Windows 11 上測試過；Windows 10 沒有驗證。
- 多顯示器只在 100% 和 200% 縮放混用的環境下用過。
- 按卡片切視窗時，Windows Terminal 只能切到視窗，切不到分頁。

## 來源與授權

程式碼採用 MIT；角色素材採用 **CC BY-NC-SA 4.0**：可以轉載和改編，但要署名、**不能商用**，改編後也要用同樣的授權條款。轉載時請一併保留下列來源。

| 部分 | 來源 | 授權 |
|---|---|---|
| 程式主體和大部分玩法 | [CrossPet](https://github.com/lokicorvus/crosspet)（lokicorvus），經[上游](https://github.com/kirito1207/claudia-pet)（kirito1207）改寫，再由本儲存庫修改 | MIT，見 [LICENSE](LICENSE)、[CrossPet 原授權](upstream/CrossPet-LICENSE) |
| 拖曳、拋擲的物理公式 | 摘錄自 [dsh-pet](https://github.com/PC2005-cloud/dsh-pet)（PC2005-cloud）；選單樣式也參照它 | MIT，全文在 [NOTICE.md](NOTICE.md) |
| 天氣查詢 | 改寫自 [DeskShardling](https://github.com/ifchen0/DeskShardling)（ifchen0）；資料來自 [Open-Meteo](https://open-meteo.com/) | 經作者同意；資料為 CC BY 4.0 |
| 角色設定、台詞和原始立繪 | CrossPet；碰邊台詞由上游新增，本儲存庫把台詞改成台灣用語並新增幾組 | CC BY-NC-SA 4.0，見 [characters/LICENSE.md](characters/LICENSE.md) |
| 大部分動畫 | [hunmer/aboutme-pets](https://github.com/hunmer/aboutme-pets) 的 `pets/claude` 動作包（hunmer），以 CrossPet 的立繪為基準 AI 生成；上游轉成 `.webm`，畫面不變 | CC BY-NC-SA 4.0，[作者書面授權](https://github.com/hunmer/aboutme-pets/issues/1) |
| 11 支動畫：看書、得意、小偵探、查資料、有事問你、派任務、忙碌、忙不過來、道歉、累了、抱 Clawd | 上游以 hunmer 待機動畫的第 1 幀為首尾幀，用 AI 影片模型生成 | CC BY-NC-SA 4.0，署名 hunmer 和 claudia-pet |
| 碰邊動作和重畫的靜態立繪、軟體圖示 | 上游以 CrossPet 素材（立繪另參考 hunmer 的動作包）為參考，用 OpenAI Codex 生成 | CC BY-NC-SA 4.0 |
| Clawd 形象 | Anthropic | 權利歸 Anthropic，本專案不主張任何權利 |
| WebView2 SDK | 建置時從 nuget.org 下載 | 依 Microsoft 該套件的授權 |

Claude 娘的形象參考社群流行的設定，最初的作者未確認。「Claude」是 Anthropic 的商標；本專案沒有獲得 Anthropic 或上述作者的官方背書。如果你是相關作品的作者，對使用方式有異議，請提 Issue，我們會盡快修改或移除。

製作方式、提示詞和檔案清單見 [NOTICE.md](NOTICE.md)、[素材說明](characters/README.md)、[動畫清單](characters/claude/anim/SOURCE.md)和[圖示說明](icon/README.md)。其中動畫清單沿用上游的內容，裡面的「本專案」指上游。
