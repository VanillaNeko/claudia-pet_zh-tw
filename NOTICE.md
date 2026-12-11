# 來源與授權

claudia-pet 作為獨立專案維護，基於 [CrossPet](https://github.com/lokicorvus/crosspet)（lokicorvus，來源版本 v1.3.8），同時參考 [dsh-pet](https://github.com/PC2005-cloud/dsh-pet)（PC2005-cloud，來源版本 0.3.7）。

## 程式碼

專案程式碼採用 MIT 協議。CrossPet 的版權與許可見 [LICENSE](LICENSE) 和 [原始許可](upstream/CrossPet-LICENSE)；來源版本記錄見 `upstream/CrossPet-VERSION`。

此後從 CrossPet 較新版本（v1.3.9 / v1.4.0，同為 MIT）移植的部分：Windows 外殼的桌寵視窗 `app/src/DirectHost.cs`（系統直接合成的透明視窗、按能點區域切滑鼠穿透，取自 CrossPet `app/windows/src/DirectHost.cs` 並改寫），網頁 `web/index.html` 裡的 `refit`（網頁實際大小和畫布對不上時整體等比鋪滿視窗）和 `setPointerBridge`（滑鼠交給外殼）。

`web/dsh-physics.js` 直接摘錄 dsh-pet 的 `runtime/electron-helper/shared-core.js` 中獨立的物理函式；網頁物理介面卡按其桌面驅動方式接入。右鍵「動作 → 分組 → 具體動作」選單和白底圓角的柔和選單樣式參照 dsh-pet 的互動與樣式，由本專案自行實現（懸停色改為淺橙）。dsh-pet 的版權和 MIT 許可全文保留在本文末尾。

「跟 Claude 聊天」視窗移植自 [DeskShardling](https://github.com/ifchen0/DeskShardling)（作者 ifchen0）1.9.1，提交 `f54aa575f50c66f85fe9f0e6c86b41d258debd48` 的 `ClaudeChat.cs`、`ChatWindow.cs`、`ChatTranscript.cs`、`ToyWindow.Chat.cs`、`assets/chat.html`：Claude Code 指令列的 stream-json 協定處理、權限請求、/ 指令清單、從 Claude Code 記錄讀回歷史，以及聊天頁面的版面和樣式。本專案改寫成 .NET Framework 4.8 + WPF（`app/src/ClaudeChat.cs`、`ChatWindow.cs`、`ChatTranscript.cs`、`Pet.Chat.cs`、`web/chat.html`），JSON 改用 JavaScriptSerializer，Markdown 改在頁面裡轉，介面翻成繁體中文。DeskShardling 倉庫沒有附授權檔案。

天氣（`app/src/Weather.cs`）照 DeskShardling 1.10.0（提交 `9dac12ebc615b6d2d55f20921984319381825b4c`）的 `Weather.cs` 改寫：按 IP 向 geojs.io 查位置、向 Open-Meteo 查目前氣溫和天氣代碼、WMO 代碼裡哪些算下雨。本專案改成由負責人那隻去查、結果寫進 `weather.json` 交給每一隻，JSON 改用 JavaScriptSerializer。天氣資料來自 [Open-Meteo](https://open-meteo.com/)，以 CC BY 4.0 提供。

## 角色素材與圖示

本專案隨附的 Claude 娘立繪、角色設定、台詞和展示圖（`characters/claude/`）除下文的碰邊動作立繪和台詞外都來自 CrossPet v1.3.8：原有立繪和台詞與原版一致，只把預設顯示名從「Claude」改為「claudia」，刪去了不再使用的貼邊立繪和已被下文動畫動作替換的 22 張立繪（待機圖保留），另有 20 張換成了下文按動畫比例重畫的版本，並在 `character.json` 裡新增了碰邊動作的台詞（`bonk`、`stagger`、`fallen`、`faceplant`、`getup`、帶 `Angry` 字尾的生氣版和 `tumbleAsk`，由本專案新寫）。按 CrossPet README「致謝與授權」一節的說明：

- 這些立繪由 CrossPet 用 AI 生圖工具繪製；
- Claude 娘形象參考社群流行的 AI 娘設定，CrossPet 列出的參考為 [ai-school-op](https://github.com/lshhhhhhh/ai-school-op) 和 [openpet-ai-girls](https://github.com/AwesomeHou/openpet-ai-girls)；
- 社群 Claude 娘設定最初由誰創作，CrossPet 沒有寫明，本專案也未能確認。

這些素材按 CrossPet 的說明以 CC BY-NC-SA 4.0 授權，原文見 [characters/LICENSE.md](characters/LICENSE.md)。

軟體圖示（claudia 抱 Clawd 的單人透明頭像）是本專案製作的衍生圖：以 CrossPet 原四人圖示中右下角的 Claude 娘頭像、CrossPet 立繪 `characters/claude/clawd.webp` 為參考，在 OpenAI Codex 中用其內建的 image_gen 影像編輯工具生成，之後只做了 PNG / WebP / ICO 格式與尺寸轉換。圖示沿用 CC BY-NC-SA 4.0，使用的完整提示詞儲存在 [icon/README.md](icon/README.md)。

碰邊動作立繪（撞頭 `bonk`、`bonk-2`、`bonk-3`，搖晃 `stagger`、`stagger-2`、`stagger-3`，趴地 `faceplant`、`faceplant-2`，摔倒 `fallen-1`、`fallen`、`fallen-2`，連著翻頁播放）也是本專案製作的衍生圖。2026-11-06 按動畫比例重畫並補了過渡幀：以 CrossPet 的 Claude 娘設計參考圖 `ref-claude.webp`、claude-pet 動作包的待機幀（比例參考）和 CrossPet 風格的舊碰邊立繪或本套上一幀（姿勢參考）為附圖，在 OpenAI Codex 中用其內建的圖片生成功能生成，再由 `scripts/prepare-sprites.py` 統一縮放、對齊並轉成 WebP。提示詞的「通用格式規則」和「角色鎖定」兩段大部分取自 CrossPet 的角色生圖提示詞。這些立繪沿用 CC BY-NC-SA 4.0，提示詞和附圖見 [docs/prompts/碰边补帧/](docs/prompts/碰边补帧/)（更早的版本見 [docs/prompts/](docs/prompts/)）。原來的「爬起」動作 2026-11-06 起不再使用。2026-11-07 又在這幾套和派任務、查資料之間補了中間幀（檔名帶 `-m`，如 `bonk-m0`、`stagger-m1`、`delegating-m2b`），做法相同，附圖換成前後兩幀，提示詞見 [docs/prompts/中间帧/](docs/prompts/中间帧/)。

按動畫比例重畫的 19 張立繪（`listening`、`reading`、`busy_left`、`busy_right`、`searching`、`oops`、`tired`、`puffed`、`sulk`、`dizzy`、`coaxed`、`forgiven`、六個 `greet_*`、`fest_newyear`，2026-11-06 又補了 `proud`、`annoyed`、`asking`、`delegating`，並給派任務、查資料、看書加了迴圈翻頁的過渡幀（`delegating-2/3`、`searching-2`、`reading-2`，提示詞見 [docs/prompts/工作状态补帧/](docs/prompts/工作状态补帧/)；2026-11-07 看書的底圖 `reading` 換成同一批畫的一張，有事問你的過渡幀不再使用）；另畫了一張國慶，後來不再使用）也是本專案製作的衍生圖：以 CrossPet 的設計參考圖 `ref-claude.webp`、claude-pet 動作包的待機幀（比例參考）和 CrossPet 原有的同名立繪（姿勢參考）為附圖，在 OpenAI Codex 中生成，再由 `scripts/prepare-sprites.py` 統一大小、底邊對齊並轉成 WebP。沿用 CC BY-NC-SA 4.0，提示詞和附圖見 [docs/prompts/立绘重画-统一比例/](docs/prompts/立绘重画-统一比例/)。

動畫動作（`characters/claude/anim/` 裡的動畫，原為精靈圖，2026-11-27 起只留由精靈圖逐幀轉出的同名 `.webm` 影片：替換原有姿態的待機、思考、寫東西、敲指令、整理記憶、睡覺、開心、吃驚、被摸頭、不耐煩、再見、哼歌、伸懶腰、打哈欠和六個節日；新加的被拎起來、閒置小動作、才藝、玩耍、吃喝、時令、偷吃零食、Claude 梗、手工、五檔餘額錢袋和走路；2026-11-07 起哎呀、拆禮物也換成動畫）來自 claude-pet 動作包：

- 作者：hunmer
- 來源：[hunmer/aboutme-pets](https://github.com/hunmer/aboutme-pets)（`pets/claude` 動作包），取自固定提交 `3ba083bee0ef88d9300eaa941fe2da89d0d99c7b`；2026-11-07 又加了作者之後新增的 82 個動作，取自提交 `da5a6fea396a7973af2fe2be72c804b341265988`（其中兩批作者用 Gemini 生成，同在 `pets/claude`，同一授權）
- 製作方式（作者說明）：AI（Claude）生成 + 人工摳像轉換，以 CrossPet 的 Claude 娘立繪 `idle.webp` 為基準
- 授權：作者 2026-11-05 在 [hunmer/aboutme-pets#1](https://github.com/hunmer/aboutme-pets/issues/1) 書面同意在 claudia-pet 中使用和再分發（放進公開倉庫、打包進 Release；可裁剪、縮放、重新壓縮或改格式，不改畫面內容），按 CC BY-NC-SA 4.0 釋出；以後新增的 Claude 動作同樣適用。同一倉庫的 `pets/dsh`、`pets/dsh1` 素材來自其他上游，不在這份授權裡，本專案沒有使用。

本專案把這些精靈圖逐幀轉成同名 `.webm` 影片（VP9 + 透明通道；作者的授權允許改格式和重新壓縮），畫面內容不變；播放時縮放、對齊，按每個姿態選取播放的幀段。2026-11-27 起倉庫和釋出包裡只留影片，精靈圖原件可從上面的固定提交取得。檔案清單和用途見 [characters/claude/anim/SOURCE.md](characters/claude/anim/SOURCE.md)。

作者不再出新動作後，本專案自己生成的動畫也放在 `characters/claude/anim/`。「看書-翻頁」「得意-叉腰」「小偵探-放大鏡」使用 ByteDance Seedance 2.0 生成，「查資料-掃讀翻頁」「有事問你-舉手」「派任務-分身幫手」「忙碌-左右看」「忙不過來-抱書摞」「道歉-鞠躬撓頭」「累了-嘆氣垂書」「抱Clawd-書飄蹭蹭」經 LibTV 生成（「抱Clawd」裡的方塊小布偶是 Clawd 的樣子，Clawd 形象的權利見下表）。生成時使用動作包裡待機動畫的第 1 幀作為首幀、尾幀，出片後摳像並轉成同一規格的精靈圖。它們基於作者的幀，同樣按 CC BY-NC-SA 4.0 釋出，署名 hunmer 和 claudia-pet。做法和清單見 SOURCE.md 末尾。

2026-11-25 起每張精靈圖都逐幀轉出一個同名 `.webm`（VP9 + 透明通道）、網頁改播影片；2026-11-27 起精靈圖從專案裡刪掉，只留影片。影片的來源和許可跟對應的精靈圖相同，見 SOURCE.md「影片版」。

| 內容 | 來源 | 授權 |
|---|---|---|
| 原始碼 | claudia-pet，基於 CrossPet；`web/dsh-physics.js` 摘錄自 dsh-pet | MIT；保留 claudia-pet、CrossPet 及 dsh-pet 的版權與許可宣告 |
| 角色立繪、設定、台詞 | CrossPet v1.3.8 | CC BY-NC-SA 4.0 |
| 抱 Clawd 圖示 | 本專案以 CrossPet 素材為參考生成 | CC BY-NC-SA 4.0 |
| 碰邊動作立繪（撞頭、搖晃、摔倒、趴地） | 本專案以 CrossPet 素材和動作包待機幀為參考生成 | CC BY-NC-SA 4.0 |
| 碰邊動作台詞 | 本專案新寫，加在 CrossPet 的 `character.json` 裡 | CC BY-NC-SA 4.0（隨所在檔案） |
| 按動畫比例重畫的 20 張立繪 | 本專案以 CrossPet 素材和動作包待機幀為參考生成 | CC BY-NC-SA 4.0 |
| 動畫動作（`characters/claude/anim/`） | hunmer，[hunmer/aboutme-pets](https://github.com/hunmer/aboutme-pets)（`pets/claude` 動作包），以 CrossPet 的 Claude 娘為基準 AI 生成 | CC BY-NC-SA 4.0（作者書面授權） |
| Clawd 形象 | Anthropic（Claude Code 使用的橙色畫素螃蟹） | 權利歸 Anthropic；本專案不主張任何權利 |

原始 [角色授權說明](characters/LICENSE.md) 保持不變，其中還列有原專案其他角色；這些條目是來源記錄，不表示 claudia-pet 包含那些角色。當前素材範圍另見 [characters/README.md](characters/README.md)。

CC BY-NC-SA 4.0 的素材標註要求署名、非商業性使用以及相同方式共享。專案作為獨立倉庫維護時，仍應保留相關來源和許可。

## 執行元件

- Microsoft Edge WebView2 SDK：構建時從 nuget.org 下載 `Microsoft.Web.WebView2` 1.0.3537.50，不放在倉庫裡；構建產物 `dist/claudia-pet` 會帶上其中的 DLL 和 `WebView2Loader.dll`。這些檔案按微軟該包的許可（BSD 式，允許以二進位制形式再分發，須附上版權宣告和免責宣告）分發：構建時把包裡的 `LICENSE.txt`、`NOTICE.txt` 複製成程式目錄下的 `WebView2-LICENSE.txt`、`WebView2-NOTICE.txt`，GitHub Release 裡打包好的程式也帶著這兩份檔案。
- .NET Framework 4.8：執行依賴，不隨本專案複製發行。

## 商標與關聯

「Claude」是 Anthropic 的商標，Clawd 形象的相關權利也歸 Anthropic 所有。claudia-pet 是非官方同人專案，只用這些名稱和形象來指代、致敬對應產品，不表示獲得 Anthropic、CrossPet 或 dsh-pet 作者的官方背書。

如果你是上述任何作品的作者或權利人，對本專案的使用方式有異議，請在 GitHub 提 Issue，我們會盡快修改或移除相關內容。

## dsh-pet MIT 許可

```text
MIT License

Copyright (c) 2026 PC2005-cloud

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
