# 來源與授權

本文裡的「上游」指 [kirito1207/claudia-pet](https://github.com/kirito1207/claudia-pet)，「本儲存庫」指從上游 0.5.2 fork 出來的 [claudia-pet_zh-tw](https://github.com/VanillaNeko/claudia-pet_zh-tw)。上游基於 [CrossPet](https://github.com/lokicorvus/crosspet)（lokicorvus，來源版本 v1.3.8），同時參考 [dsh-pet](https://github.com/PC2005-cloud/dsh-pet)（PC2005-cloud，來源版本 0.3.7）。

## 程式碼

程式碼採用 MIT 授權條款。CrossPet 的版權與授權見 [LICENSE](LICENSE) 和 [原始授權](upstream/CrossPet-LICENSE)；來源版本記錄見 `upstream/CrossPet-VERSION`。

- **CrossPet 較新版本**（v1.3.9 / v1.4.0，同為 MIT）：上游移植了桌寵視窗 `app/src/DirectHost.cs`（取自 CrossPet `app/windows/src/DirectHost.cs` 並改寫），以及 `web/index.html` 裡的 `refit` 和 `setPointerBridge`。
- **dsh-pet**：`web/dsh-physics.js` 直接摘錄 `runtime/electron-helper/shared-core.js` 中獨立的物理函式。右鍵「動作」分組選單和柔和選單樣式由上游參照 dsh-pet 的互動與樣式自行實作。dsh-pet 的版權和 MIT 授權全文在本文末尾。
- **DeskShardling**：本儲存庫的天氣（`app/src/Weather.cs`）經作者 ifchen0 同意，照 [DeskShardling](https://github.com/ifchen0/DeskShardling) 1.10.0（提交 `9dac12ebc615b6d2d55f20921984319381825b4c`）的 `Weather.cs` 改寫：依 IP 向 geojs.io 查位置、向 Open-Meteo 查目前氣溫和天氣代碼、WMO 代碼裡哪些算下雨。天氣資料來自 [Open-Meteo](https://open-meteo.com/)，以 CC BY 4.0 提供。

## 角色素材與圖示

素材都採用 CC BY-NC-SA 4.0：須署名、不得商用、以相同方式分享。圖檔和影片全部來自上游，本儲存庫沒有新增或修改；本儲存庫只改了台詞。

| 內容 | 來源 |
|---|---|
| 角色設定、原始立繪和台詞 | CrossPet v1.3.8 |
| 碰邊動作立繪、重畫的立繪、軟體圖示 | 上游以 CrossPet 素材為參考生成 |
| 大部分動畫 | hunmer 的 claude-pet 動作包（作者書面授權） |
| 11 支動畫 | 上游以 hunmer 待機動畫的幀為首尾幀生成，署名 hunmer 和 claudia-pet |
| Clawd 形象 | Anthropic（Claude Code 使用的橙色像素螃蟹）；權利歸 Anthropic，不在 CC 授權內，本專案不主張任何權利 |

### CrossPet 的角色

依 CrossPet README「致謝與授權」一節的說明：

- 立繪由 CrossPet 用 AI 生圖工具繪製；
- Claude 娘形象參考社群流行的 AI 娘設定，CrossPet 列出的參考為 [ai-school-op](https://github.com/lshhhhhhh/ai-school-op) 和 [openpet-ai-girls](https://github.com/AwesomeHou/openpet-ai-girls)；
- 社群設定最初由誰創作，CrossPet 沒有寫明，上游和本儲存庫也未能確認。

目前仍在使用的 CrossPet 原始立繪是 `redhot`、`swamped_left`、`swamped_right`；其他的已換成重畫的立繪或動畫。授權原文見 [characters/LICENSE.md](characters/LICENSE.md)，其中列有原專案其他角色，那是來源記錄，不表示 claudia-pet 包含那些角色。

### 台詞（`characters/claude/character.json`）

- 原始台詞來自 CrossPet，上游把預設名字從「Claude」改成「claudia」。
- 上游新寫了碰邊動作（`bonk`、`stagger`、`fallen`、`faceplant`、`getup`、帶 `Angry` 字尾的版本和 `tumbleAsk`）和「傲嬌」（`pout`）等台詞。
- 本儲存庫把台詞改成台灣用語的繁體中文，並新增測試、建置、commit、push 結果和「跑了多久」「等你看看」等台詞。因此現在的台詞和 CrossPet 原檔不同。

### 上游製作的立繪和圖示

都在 OpenAI Codex 中用內建的圖片工具生成，再由 `scripts/prepare-sprites.py` 統一大小、對齊並轉成 WebP（圖示只做格式與尺寸轉換）：

- **碰邊動作**（檔名以 `bonk`、`stagger`、`faceplant`、`fallen` 開頭）：參考 CrossPet 的設計參考圖 `ref-claude.webp`、動作包的待機幀（比例）和舊碰邊立繪或前後幀（姿勢）。提示詞的「通用格式規則」和「角色鎖定」兩段大部分取自 CrossPet。提示詞和附圖見 [docs/prompts/碰边补帧/](docs/prompts/碰边补帧/)、[docs/prompts/中间帧/](docs/prompts/中间帧/)。
- **依動畫比例重畫**（`annoyed`、`busy_left`、`busy_right`、`coaxed`、`dizzy`、`forgiven`、`puffed`、`sulk`）：參考同一張設計參考圖、動作包的待機幀和 CrossPet 的同名立繪。提示詞和附圖見 [docs/prompts/立绘重画-统一比例/](docs/prompts/立绘重画-统一比例/)、[docs/prompts/工作状态补帧/](docs/prompts/工作状态补帧/)。
- **軟體圖示**（claudia 抱 Clawd）：參考 CrossPet 原四人圖示右下角的 Claude 娘頭像，和 CrossPet 的立繪 `clawd.webp`（專案裡已不再附帶）。提示詞見 [icon/README.md](icon/README.md)。

### hunmer 的動作包

- 作者：hunmer
- 來源：[hunmer/aboutme-pets](https://github.com/hunmer/aboutme-pets) 的 `pets/claude`，取自提交 `3ba083bee0ef88d9300eaa941fe2da89d0d99c7b`，以及之後新增的 82 個動作，取自提交 `da5a6fea396a7973af2fe2be72c804b341265988`（其中兩批作者用 Gemini 生成，同一授權）
- 製作方式（作者說明）：AI（Claude）生成 + 人工去背轉檔，以 CrossPet 的 Claude 娘立繪 `idle.webp` 為基準
- 授權：作者 2026-11-05 在 [hunmer/aboutme-pets#1](https://github.com/hunmer/aboutme-pets/issues/1) 書面同意在 claudia-pet 中使用和再分發（放進公開儲存庫、打包進 Release；可裁剪、縮放、重新壓縮或改格式，不改畫面內容），以 CC BY-NC-SA 4.0 發布；以後新增的 Claude 動作同樣適用。同一儲存庫的 `pets/dsh`、`pets/dsh1` 不在這份授權裡，本專案沒有使用。

上游把精靈圖逐幀轉成 `.webm` 影片（VP9 + 透明通道），畫面內容不變。專案裡只留影片，精靈圖原件可從上面的提交取得。

### 上游生成的動畫

以動作包待機動畫的第 1 幀為首尾幀，出片後去背並轉成同一規格：

- 用 ByteDance Seedance 2.0：看書-翻頁、得意-叉腰、小偵探-放大鏡
- 經 LibTV：查資料-掃讀翻頁、有事問你-舉手、派任務-分身幫手、忙碌-左右看、忙不過來-抱書摞、道歉-鞠躬撓頭、累了-嘆氣垂書、抱Clawd-書飄蹭蹭

每支動畫的檔案、用途和做法見 [characters/claude/anim/SOURCE.md](characters/claude/anim/SOURCE.md)。那份清單沿用上游的內容，裡面的「本專案」指上游。

## 執行元件

- Microsoft Edge WebView2 SDK：建置時從 nuget.org 下載 `Microsoft.Web.WebView2` 1.0.3537.50，不放在儲存庫裡；建置產物 `dist/claudia-pet` 會帶上其中的 DLL 和 `WebView2Loader.dll`。這些檔案依 Microsoft 該套件的授權（BSD 式，允許以二進位形式再分發，須附上版權聲明和免責聲明）分發：建置時把套件裡的 `LICENSE.txt`、`NOTICE.txt` 複製成程式目錄下的 `WebView2-LICENSE.txt`、`WebView2-NOTICE.txt`，GitHub Release 裡打包好的程式也帶著這兩份檔案。
- .NET Framework 4.8：執行時需要，不隨本專案分發。

## 商標與關聯

「Claude」是 Anthropic 的商標，Clawd 形象的相關權利也歸 Anthropic 所有。claudia-pet 是非官方同人專案，只用這些名稱和形象來指代、致敬對應產品，不表示獲得 Anthropic 或上述任何作者的官方背書。

如果你是上述任何作品的作者或權利人，對使用方式有異議，請在 GitHub 提 Issue，我們會盡快修改或移除相關內容。

## dsh-pet MIT 授權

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
