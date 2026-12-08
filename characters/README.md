# claudia-pet 角色素材

本專案當前隨附 `claude/` 下的 Claude 娘素材：銅橙色頭髮、橙花髮飾、Clawd 玩偶及相關動作、問候、節日立繪和預設台詞。預設顯示名為 `claudia`，使用者可在設定中改名。

這些素材來自 [CrossPet](https://github.com/lokicorvus/crosspet) v1.3.8（lokicorvus），立繪和台詞檔案與原版一致，只把 `character.json` 裡的預設名字從「Claude」改成了「claudia」，並刪去了不再使用的貼邊立繪。按 CrossPet 的說明，立繪由 CrossPet 用 AI 生圖工具繪製，形象參考社群流行的 Claude 娘設定（如 [ai-school-op](https://github.com/lshhhhhhh/ai-school-op)、[openpet-ai-girls](https://github.com/AwesomeHou/openpet-ai-girls)），社群設定最初的作者未確認。素材沿用 CC BY-NC-SA 4.0：可以轉載、改編，但須署名、不得商用，改編後按同一協議釋出。立繪中的 Clawd 玩偶是 Anthropic 的形象，相關權利歸 Anthropic。完整來源和授權見本目錄的 [LICENSE.md](LICENSE.md) 及專案 [NOTICE.md](../NOTICE.md)。

`LICENSE.md` 是原始授權文件，保留了原專案全部角色的來源表；當前 claudia-pet 包含的角色以本目錄實際檔案為準。不要把原作者和授權記錄當作無用品牌資訊刪除。

碰邊動作立繪（`bonk`、`bonk-2`、`bonk-3`、`stagger`、`stagger-2`、`stagger-3`、`faceplant`、`faceplant-2`、`fallen-1`、`fallen`、`fallen-2`，按 `character.json` 的 `frames` 順序翻頁播放）不是 CrossPet 原有的：它們以 CrossPet 的設計參考圖、claude-pet 動作包的待機幀（比例）和舊碰邊立繪或本套上一幀（姿勢）為參考，在 OpenAI Codex 中生成，再用 `scripts/prepare-sprites.py` 統一大小、對齊。同樣沿用 CC BY-NC-SA 4.0，提示詞見 [docs/prompts/碰边补帧/](../docs/prompts/碰边补帧/)。`character.json` 裡這幾個動作的台詞（`bonk`、`stagger`、`fallen`、`faceplant`、倒地後站回去時說的 `getup`、帶 `Angry` 字尾的生氣版和 `tumbleAsk`），以及點選反應「傲嬌」的 `pout`（2026-11-06 Claude 起草，使用者未審），也是本專案新寫的，其餘台詞與 CrossPet 原版一致。

看書、忙碌左右、查資料、累了、鼓臉、賭氣、暈乎乎、被哄、原諒你、六個時段問候、元旦這些也不是 CrossPet 原圖（其中聽你說、哎呀、問候、元旦後來又被動畫替換、移出了專案）：2026-11-05 按動畫的身體比例重畫（裙襬下露一小截白襪和小皮鞋），姿勢和道具照原圖，提示詞見 [docs/prompts/立绘重画-统一比例/](../docs/prompts/立绘重画-统一比例/)，同樣沿用 CC BY-NC-SA 4.0。

`claude/anim/` 裡是動畫動作的影片（`.webm`，VP9 + 透明通道；2026-11-27 起只留影片，原來的精靈圖刪掉了），由 hunmer 的 claude-pet 動作包的精靈圖逐幀轉出（[hunmer/aboutme-pets](https://github.com/hunmer/aboutme-pets) 的 `pets/claude`），作者書面授權按 CC BY-NC-SA 4.0 使用，只改格式、不改畫面；每張用在哪個姿態見 [claude/anim/SOURCE.md](claude/anim/SOURCE.md)，播放配置在 `character.json` 的 `animations`。被動畫替換的姿態（待機、聽你說、思考、寫東西、摸頭、哎呀、拆禮物、節日等）的靜態立繪已經全部移出專案（2026-11-18，連待機圖 `idle.webp` 和眨眼幀也不留）：有動畫的姿態一律播動畫，省電模式、系統要求減少動畫時也一樣，影片讀不出來就重讀、還不行改播待機動畫；程式看到 `animations.idle` 有影片或精靈圖就認作一個角色（自己加的角色也可以用精靈圖）。移出來的舊圖備份在 [../archive/旧立绘-已被动画替换-不再使用/](../archive/旧立绘-已被动画替换-不再使用/)，**是舊的、不要再用**。還沒有動畫的姿態（累了、碰邊動作等）照常用靜態圖。自己加的角色不寫 `animations` 就只用靜態立繪，這時要有 `idle` 立繪。

原來的 `avatar.webp`、`portrait.webp`、`portrait-card.webp`（頭像、展示圖，程式沒用到）也一起移進了上面的備份目錄。`clawd.webp` 是抱 Clawd 的現有立繪，也作為 [軟體圖示](../icon/README.md) 的製作參考。
