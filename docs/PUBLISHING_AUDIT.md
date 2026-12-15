# claudia-pet 釋出前現狀與殘留審計

檢查日期：2026-11-04。檢查物件為當前本地工作區、安裝產物及 Git 狀態。本次已清理程式碼殘留並更新說明，公開用的 Git 歷史已整理為單個初始提交，並已釋出到 GitHub。

## 圖示與產品名稱

| 專案 | 實際結果 |
|---|---|
| `icon/AppIcon.png` | 已是 Claudia 抱 Clawd 的單人透明頭像 |
| `icon/icon-source.webp` | 與新頭像一致的源素材版本 |
| `icon/AppIcon.ico` | 新圖示，包含 16–256 畫素的九種尺寸 |
| 本機安裝的程式與系統匣 ICO | 已替換；安裝 ICO 與當前原始碼一致，已檢查編譯後 EXE 的圖示 |
| 當前生成程式的產品名／檔案描述 | `claudia-pet`；檔名為 `claudia-pet.exe`（桌寵角色本身仍叫 `claudia`） |
| 版本 | `0.4.2`（2026-11-16 釋出；`0.4.1` 為 2026-11-10 晚；`0.4.0` 為 2026-11-10 上午，使用者定跳過 0.3.1；0.3.0 為 2026-11-07；0.2.0 為 2026-11-04 使用者定，和改名前叫 Claudia 的 0.1.0 區分）。`VERSION` 和 `plugin/.claude-plugin/plugin.json` 同步。以上是上游的釋出紀錄；本倉庫（繁體中文版）從上游 0.5.2 fork 出來，2026-12-15 起版本號改為自己的 `1.0.0` |

當前檔案沒有繼續使用四頭像軟體圖示。舊圖示只留在本地備份（`build/`）和本地歸檔分支裡，不在公開歷史中。

## 已完成的殘留清理

- `CrossFx` 和選單舊字首改為 Claudia 命名，呼叫點同步更新。
- 刪除未使用的其他角色泡泡、吃飯、價籤特效和姿態對映，保留 Claude 當前動作、金色閃光和繪畫特效。
- 刪除舊顯示層級過渡、前景程式角色路由、全螢幕／遮擋判斷及未呼叫的置頂輔助程式碼；保留 Claude 視窗跟隨和手動隱藏所需實現。
- 刪除空的 `RefreshQuota()`、定時呼叫、`Pet.Quota.cs` 和未呼叫的反饋記錄工具 `Ledger.cs`。
- 簡化 Claude 額度條，刪除多供應商額度池選擇，以及沒有接入當前外掛資料的提前恢復慶祝邏輯；保留額度條、文字、重置時間和低額度提醒。
- 刪除設定頁已無入口的換裝指令、皮膚清單和角色卡片影像介面；保留動作素材掃描及頭像／展示圖的排除規則。
- 刪除舊 macOS 應用標識、其他供應商事件別名和過時的跨平台／設計文件註解。
- 簡化程式集產品描述和 Company，來源資訊保留在關於頁與許可說明中。

## 應保留的來源資訊

- LICENSE 內的原版權與 MIT 許可。
- NOTICE.md、README 和關於頁中簡潔的 CrossPet、dsh-pet 來源說明。
- `characters/LICENSE.md` 的原始角色授權；當前只含 Claude 素材的範圍說明在 `characters/README.md`。
- `upstream/CrossPet-LICENSE` 和來源版本記錄。
- 新圖示的角色素材來源、派生說明及授權。

這些資訊是專案來源記錄，不表示執行程式仍叫 CrossPet。

## Git 與釋出狀態

- 當前分支為 `main`，遠端 `origin` 為公開倉庫 https://github.com/kirito1207/claudia-pet。
- 2026-11-04 按使用者決定整理了公開歷史：`main` 只有一個初始提交「claudia-pet 0.1.0」，檔案內容與整理前最後一版完全一致。早期提交的交接文件含本機路徑和本機配置細節，因此不公開。
- 整理前的完整開發歷史儲存在本地分支 `archive/full-history`，只留在本機：推送時只推 `main`，不要用 `git push --all`。
- 初始提交前檢查過：已跟蹤檔案中無構建產物、大檔案、金鑰、本機使用者路徑或個人郵箱；提交作者使用 GitHub noreply 郵箱。
- 已確認 `build/`、`dist/`、`.claude/` 沒有已跟蹤檔案，並受忽略規則覆蓋。本地舊圖示／程式備份位於 `build/`，不要打入釋出包。

## 驗證記錄

清理後通過 C# 編譯、真實 WPF 視窗位置交接與過期幀過濾、通知策略測試，以及 JavaScript 物理、行為、介面和情緒場景檢查。瀏覽器測試覆蓋額度隔離、設定佈局、點選銜接、水平甩出、停穩延遲及工作／等待回答優先順序。

當前頭像與系統匣 ICO 保持 Claudia 抱 Clawd 的版本。構建產物為 `dist/claudia-pet`。本機更新通過不帶 `-Connect` 的安裝流程完成，保留使用者設定及接入配置。真實 Windows 通知、多顯示器／DPI、完整 Claude 生命週期的驗證邊界仍見 HANDOFF。

2026-11-04 提交前複測（Node v24.22.1）：`test-physics`、`test-behavior`、`test-mood`、`test-ui` 四項 Node 測試，正式版編譯，以及 `-MotionTests` 的通知策略和 WPF 位置交接測試均通過。改名為 claudia-pet 後再次全部通過；更新關於頁後重跑介面測試通過，並已重新安裝到本機。

2026-11-04 已釋出：用 `gh repo create` 新建公開倉庫 `kirito1207/claudia-pet`，只推送了 `main`。推送後核對遠端：公開、預設分支 `main`、只有 `main` 一個分支、只有初始提交「claudia-pet 0.1.0」（與本地一致）、127 個檔案；README、NOTICE、LICENSE、`characters/LICENSE.md`、`icon/README.md`、`upstream/CrossPet-LICENSE` 均在。`archive/full-history` 未推送。之後又推送了一次只改交接文件和本審計的更新。

同日按使用者要求去掉了提交說明裡的 `Co-Authored-By: Claude …` 署名行（GitHub 曾因此把 Claude 官方賬號列為貢獻者）：兩個提交只改說明、不改檔案，用帶保護的強制推送覆蓋遠端，此時倉庫 0 fork、0 star。核對後遠端貢獻者只有 `kirito1207`，檔案仍為 127 個。改寫前的版本備份在本地分支 `archive/before-strip-coauthor`，未推送；本專案 `.claude/settings.local.json` 已關閉提交和 PR 署名。

同日稍晚發現：貢獻者介面只有 `kirito1207`，但倉庫首頁右側欄仍顯示 `claude`。原因是改寫前的兩個提交（`af6e614`、`de92ba8`，帶 `Co-Authored-By: Claude …`）已推送過，強制推送後不在任何分支上，但仍能按提交號在 GitHub 上開啟。處理：倉庫 0 star、0 fork、沒有 Issue 和 PR，使用者在 GitHub 設定裡自己刪除了倉庫，再用 `gh repo create` 以同名、同簡介、公開新建，只推送 `main`（當時為 `6ec4917`）。核對後：遠端只有 `main`，與本地一致；首頁貢獻者只有 `kirito1207`；兩個舊提交按提交號查詢返回 HTTP 422（找不到）。

2026-11-04 釋出 0.2.0：版本號提交為 `02f0973`「claudia-pet 0.2.0」，構建指令碼從此把 WebView2 包裡的 `LICENSE.txt`、`NOTICE.txt` 複製成程式目錄下的 `WebView2-LICENSE.txt`、`WebView2-NOTICE.txt`（該包許可允許二進位制再分發，須附版權宣告和免責宣告）。釋出前全部測試、WPF 視窗測試和構建都通過；zip 內 98 個檔案，掃過無本機路徑、郵箱或金鑰。用 `gh release create` 建了正式 Release `v0.2.0`（標籤指向 `02f0973`，非草稿、非預釋出），附件 `claudia-pet-0.2.0-win.zip`（7,065,380 位元組，SHA-256 `F4D47926C58677F0C1C53C30C907F8F0CB309B0F6A2FA0184EE29003175A18EC`）。釋出後下載回附件比對，校驗值一致。未用 zip 裡的程式單獨啟動驗證。

2026-11-07 釋出 0.3.0：工作樹分支 `claude/kind-blackburn-304e7f` 上的 8 個提交（光暈改指令碼驅動、精靈圖背景解碼、撞頭第一幀、Codex 審查修復、點選區域上報與移窗去重、視窗切換防閃、中間幀 / 動畫銜接 / 火氣 / 額度顯示、版本號）按使用者要求快進推送到 `main`（`818c2f8..02132ad`），只推了 `main`。提交前掃過改動和新增檔案：無本機使用者路徑、郵箱或金鑰（Codex 報告裡一處本機路徑改成了相對說明）；提交作者為 GitHub noreply 郵箱，沒有 Claude 署名行。釋出前 7 個網頁測試、`-MotionTests`（通知策略、點選區域縮放、WPF 位置交接）和正式構建都通過。zip 內 174 個檔案（不含構建標記 `.claudia-pet-build-output`），掃過無本機路徑、郵箱或金鑰。用 `gh release create` 建了正式 Release `v0.3.0`（標籤指向 `02132ad`，非草稿、非預釋出），附件 `claudia-pet-0.3.0-win.zip`（162,825,130 位元組，SHA-256 `5D02F4B0BB22CE5BCD3F0C1D60842D9A55D77AC17ED3B08FA3F40E2590465645`）。釋出後核對：下載回附件校驗值一致，`releases/latest` 為 `v0.3.0`，遠端只有 `main` 一個分支，貢獻者只有 `kirito1207`。動畫素材佔了包的大部分（0.2.0 為 7 MB）。未用 zip 裡的程式單獨啟動驗證；本機安裝的是同一份 `dist`。

2026-11-10 釋出 0.4.0（使用者定：不發 0.3.1，直接 0.4.0）：0.3.0 之後的提交（作者 82 段新動畫、系統匣按兩下、去掉「允許的動作」、右鍵選單寬度和閃爍修復、隨機動作精簡與合併進問候 / 元旦、選單重排）加上版本號提交 `1c6f3da`「claudia-pet 0.4.0」，只推了 `main`。提交前掃過改動：無本機使用者路徑、郵箱或金鑰，提交作者為 GitHub noreply 郵箱，沒有 Claude 署名行；工作區裡另一個工具留下的未跟蹤交接檔案沒有提交。釋出前 7 個網頁測試、`-MotionTests` 和正式構建都通過。zip 照 0.3.0 打包（頂層資料夾 `claudia-pet/`，帶 WebView2 許可，不含構建標記），233 個檔案（146 張動畫精靈圖），掃過無本機路徑、郵箱或金鑰；這次另外把 zip 解壓到臨時目錄單獨啟動過一次，記錄檔為「啟動 0.4.0」、網頁正常載入，之後換回安裝版。用 `gh release create` 建了正式 Release `v0.4.0`（標籤指向 `1c6f3da`，非草稿、非預釋出；`--target` 要寫完整雜湊，短雜湊會被拒），附件 `claudia-pet-0.4.0-win.zip`（290,089,043 位元組，SHA-256 `5A1E20D1314F94FBAEB1AFBB76C17ECB48EC18AE6C5CAC5E58F02BDB34746836`）。釋出後核對：下載回附件校驗值一致，`releases/latest` 為 `v0.4.0`，遠端只有 `main`，貢獻者只有 `kirito1207`。釋出說明寫了「升級先刪舊資料夾內容再解壓」：這一版刪了動畫和靜態圖，直接覆蓋會留下舊檔案。

2026-11-10 晚釋出 0.4.1（使用者定）：0.4.0 之後的三個提交（`4078321` 視窗跟隨改成 Claude 視窗一挪就擺、`bb20960` 桌面模式和多開及設定裡的「多開」頁、`26728d0` 新加的可以一起送走而不關第一隻）加上版本號提交 `5873fc0`「claudia-pet 0.4.1」（同時在 README 裡補了「待在哪和多開」），只推了 `main`。提交前掃過這一版的改動：無本機使用者路徑、郵箱或金鑰，提交作者為 GitHub noreply 郵箱，沒有 Claude 署名行；工作區裡另一個工具留下的未跟蹤交接檔案沒有提交。釋出前 7 個網頁測試、`-MotionTests` 和正式構建都通過；這些測試覆蓋不到跟隨、桌面模式和多開，那三樣由使用者在本機桌面上實測確認（多顯示器沒有測）。zip 照 0.4.0 打包（頂層資料夾 `claudia-pet/`，帶 WebView2 許可，不含構建標記），233 個檔案（146 張動畫精靈圖），掃過文本檔案無本機路徑、郵箱；這次沒有另外解壓到臨時目錄單獨啟動，本機安裝的是同一份 `dist`。用 `gh release create` 建了正式 Release `v0.4.1`（標籤指向 `5873fc002436dcad1acd840b26256b029c326706`，非草稿、非預釋出），附件 `claudia-pet-0.4.1-win.zip`（290,092,207 位元組，SHA-256 `E6FD96C2DA2FA9F7AA7DE7CE7BACC4323FE8D821B47078D35FADD2F02E928227`）。釋出後核對：GitHub 給附件算的 SHA-256 和本地一致（沒有再下載回來校驗），`releases/latest` 為 `v0.4.1`，遠端只有 `main`，貢獻者只有 `kirito1207`。這一版沒有刪素材，從 0.4.0 升級可以直接覆蓋。

2026-11-16 釋出 0.4.2（使用者定）：0.4.1 之後的提交 `0c01bbf`（交接文件）、`5fedb5d` 工作階段沒報認得的額度時清空額度、`872a817` 聖誕加入裝點聖誕樹 v2 並改四句台詞、`f2dc3d0` 執行方式（跟著 Claude / 獨立執行，含 README），加上版本號提交 `9fc0e3a`「claudia-pet 0.4.2」，只推了 `main`。推送前掃過 `origin/main..HEAD` 的改動：無本機使用者路徑、郵箱或金鑰，提交作者為 GitHub noreply 郵箱，沒有 Claude 署名行；工作區裡另一個工具留下的未跟蹤交接檔案沒有提交。釋出前 7 個網頁測試、`-MotionTests` 和正式構建都通過；執行方式另在單獨資料目錄裡做了桌面實測（五個場景，見 HANDOFF），獨立執行時關掉 Claude 那一步沒有實測。zip 照 0.4.1 打包（頂層 `claudia-pet/`，帶 WebView2 許可，不含構建標記），234 個檔案（147 張動畫精靈圖），掃過文本檔案無本機路徑、郵箱。第一次 `gh release create` 在上傳附件時中斷，只留下沒有附件、沒有標籤的草稿；隨後用 `gh release upload` 把附件傳到這份草稿、再 `gh release edit --draft=false --latest` 釋出，沒有另建重複的 Release。Release `v0.4.2`（標籤指向 `9fc0e3a45f23e7133471a31ae453bacff7f9c157`，非草稿、非預釋出），附件 `claudia-pet-0.4.2-win.zip`（292,069,259 位元組，SHA-256 `284E6F2F0704AAB0DECE85A75C4355D39D087C4E3F9C6D4A316DAAC43CCF0D86`）。釋出後核對：GitHub 給附件算的 SHA-256 和本地一致（沒有再下載回來校驗），`releases/latest` 為 `v0.4.2`，遠端只有 `main`，貢獻者只有 `kirito1207`。沒有刪素材，從 0.4.1 升級可以直接覆蓋。

2026-11-28 釋出 0.5.1（使用者定版本號，跳過 0.5.0）：0.4.2 之後 53 個提交，合併同類是 9 項：Linux 版（後改為 PySide6 + Qt WebEngine）、一批新動畫並改成只播透明 WebM（刪掉精靈圖）、多開重寫（每隻平級、負責人交接）、桌面模式全螢幕讓開和滑鼠穿透、設定頁六頁和首次預設獨立執行、Q 彈和點選手感（含碰邊、點醒）、拖曳鬆手修復（Windows 用滑鼠掛鉤取鬆手時刻，Linux 按最後一次還按著時收尾）、Windows 換成 DWM 合成視窗，以及檢查更新（預設開，一天最多一次問 GitHub releases/latest，只提醒不下載；設定頁和 README 的「不連網」文案相應改了）。另有 `fec9d4a` 檢查更新和版本號提交 `3d5f962`「Bump to 0.5.1; stop tracking the local handoff notes」（`HANDOFF.md` 從此不再由 Git 跟蹤，本地保留）。推送只推了 `main`，由使用者在本機推送；推送前提交作者為 GitHub noreply 郵箱，沒有 Claude 署名行。釋出前 7 個網頁測試、`-MotionTests` 和正式構建在 Windows 上都通過，Linux 單元測試通過；Linux 拖曳鬆手、多開由使用者實機確認。zip 照 0.4.2 打包（頂層 `claudia-pet/`，帶 WebView2 許可，不含構建標記），這次在 Linux 一側用 Python 從同一份 `dist/claudia-pet` 打包，221 個檔案，`testzip` 通過、包內 `VERSION` 為 0.5.1，掃過文本檔案無本機路徑、郵箱；沒有另外解壓單獨啟動。Linux 不另外打包：說明裡讓 Linux 使用者下載 Release 自帶的 Source code，再執行 `linux/install.sh`。`gh release create --draft` 建草稿並上傳附件後，本機暫時連不上 api.github.com，由使用者在瀏覽器裡核對併發布。Release `v0.5.1`（標籤指向 `3d5f962676eef9c0a0ce7938a5c006bb2cf07bc4`，非草稿、非預釋出），附件 `claudia-pet-0.5.1-win.zip`（261,586,166 位元組，SHA-256 `410A65073B41A1CD5F66CA772F9680A23861E351B60E157BD2682F2D4030307B`）。釋出後核對：GitHub 給附件算的 SHA-256 和本地一致（沒有再下載回來校驗），`releases/latest` 為 `v0.5.1`。遠端分支除 `main` 外還有 `codex/pr6-animation-and-characters`、`linux-port`；貢獻者為 `kirito1207` 和 `littlepec`（合併 PR #7 帶來的）。這一版刪了精靈圖和一批靜態圖，說明裡寫了升級先刪舊資料夾內容再解壓；0.4.2 及更早留在資料目錄的內建角色副本會按釋出包指紋自動挪到備份。

2026-11-29 釋出 0.5.2（使用者定，0.5.1 的修復版；使用者原說「0.5.1fix」，因檢查更新只認純數字標籤改用 0.5.2）：0.5.1 之後兩個提交，`b2e983c` 修 Linux 上甩飛碰邊後人物一直上下抖（Qt WebEngine 換回影片時沒清掉上一個姿態被指令碼暫停過的 CSS 晃動動畫），`6aafb6d`「Bump to 0.5.2」，只推了 `main`。提交作者為 GitHub noreply 郵箱，沒有 Claude 署名行。釋出前 7 個網頁測試、`-MotionTests` 和正式構建在 Windows 上都通過（使用者跑），Linux 上 7 個網頁測試通過，抖動修復由使用者在 Linux 實機確認。zip 照 0.5.1 在 Linux 一側用 Python 從 Windows 構建的 `dist/claudia-pet` 打包（頂層 `claudia-pet/`，帶 WebView2 許可，去掉構建標記），221 個檔案，檔案清單和 0.5.1 完全一致，`testzip` 通過、包內 `VERSION` 為 0.5.2，掃過文本檔案無本機路徑、郵箱。第一次 `gh release create` 用短雜湊當 `--target` 被 GitHub 拒絕（422，沒留下草稿），改用完整雜湊建草稿、上傳附件，核對後 `gh release edit --draft=false --latest` 釋出。Release `v0.5.2`（標籤指向 `6aafb6d500304eac72f437e5b66db6cd647a237b`，非草稿、非預釋出），附件 `claudia-pet-0.5.2-win.zip`（261,586,684 位元組，SHA-256 `962902094E298199ED00DF441D11EB83F3EFA4F4710C67EEB67458560A7868AC`）。釋出後核對：GitHub 給附件算的 SHA-256 和本地一致（沒有再下載回來校驗），`releases/latest` 為 `v0.5.2`。沒有刪檔案，從 0.5.1 升級可以直接覆蓋。
