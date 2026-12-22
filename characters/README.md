# claudia-pet 角色素材

這裡是 `claude/` 下的 Claude 娘素材：靜態立繪、動畫影片和台詞。角色名字是 `claudia`。

素材採用 CC BY-NC-SA 4.0：可以轉載、改編，但須署名、不得商用，改編後以相同授權條款發布。圖中的 Clawd 是 Anthropic 的形象，相關權利歸 Anthropic。完整的來源和製作方式見 [NOTICE.md](../NOTICE.md)。

[LICENSE.md](LICENSE.md) 是 CrossPet 的原始授權文件，保留了原專案全部角色的來源表；claudia-pet 實際包含的角色以本目錄的檔案為準。請不要刪除原作者和授權記錄。

下文的「上游」指 [kirito1207/claudia-pet](https://github.com/kirito1207/claudia-pet)。

## 靜態立繪（`claude/*.webp`）

| 檔案 | 來源 |
|---|---|
| `redhot`、`swamped_left`、`swamped_right` | [CrossPet](https://github.com/lokicorvus/crosspet) v1.3.8（lokicorvus）原圖 |
| `annoyed`、`busy_left`、`busy_right`、`coaxed`、`dizzy`、`forgiven`、`puffed`、`sulk` | 上游參考 CrossPet 原圖，依動畫的身體比例重畫 |
| `bonk*`、`stagger*`、`faceplant*`、`fallen*` | 上游為碰邊動作製作，依 `character.json` 的 `frames` 順序翻頁播放 |

## 動畫（`claude/anim/*.webm`）

大部分由 [hunmer/aboutme-pets](https://github.com/hunmer/aboutme-pets) 的 `pets/claude` 動作包轉檔而來，作者書面授權使用，只改格式、不改畫面。另有 11 支由上游生成。每支用在哪個動作見 [claude/anim/SOURCE.md](claude/anim/SOURCE.md)，播放設定在 `character.json` 的 `animations`。

有動畫的動作一律播動畫，沒有動畫的才用靜態立繪。

## 台詞（`claude/character.json`）

原始台詞來自 CrossPet，上游新寫了碰邊動作、「傲嬌」等台詞；claudia-pet_zh-tw 改成台灣用語的繁體中文，並新增測試、建置、commit、push 結果等台詞。

## 自己加角色

角色要有待機動畫（`animations.idle`，影片或精靈圖）或靜態立繪 `idle`，程式才認得。沒寫 `animations` 的角色只用靜態立繪。
