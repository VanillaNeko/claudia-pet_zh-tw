# claudia-pet Linux 版

Windows 版的外殼（`app/`，WPF + WebView2）換成了 Python + Qt（PySide6 + Qt WebEngine）。Qt WebEngine 和 WebView2 一樣是 Chromium 核心，網頁、透明影片在兩邊表現一致（2026-11-27 從 GTK + WebKitGTK 換過來：WebKitGTK 經 GStreamer 解透明 VP9 時好時壞、連著換影片會整頁卡死，CPU 也高四五倍）。網頁（`web/`）、立繪（`characters/`）和 Claude Code 外掛（`plugin/`）兩邊共用，資料目錄也是同一個 `~/.claudia`。

用過的系統：Ubuntu 26.04（GNOME 50，Wayland，GTK 版時期）、Debian 13（Openbox，X11）。需要 glibc 2.34 以上（Ubuntu 22.04、Debian 12 及更新）。

## 安裝

先裝系統的執行庫（大多數桌面系統已經有一部分）：

```bash
sudo apt install python3-gi python3-venv libxcb-cursor0 libxcb-icccm4 libxcb-keysyms1 libxkbcommon-x11-0 libnss3 libnotify-bin gir1.2-notify-0.7
```

介面庫 PySide6 不用自己裝：`install.sh` 第一次執行時用 pip 把它裝進單獨的執行環境 `~/.local/share/claudia-pet-runtime`（下載幾百 MB，裝好約 690 MB）。以後重灌、升級 claudia-pet 不會重新下載；解除安裝時一起刪掉。

在倉庫根目錄執行：

```bash
sh linux/install.sh
```

程式裝在 `~/.local/share/claudia-pet`，指令是 `~/.local/bin/claudia-pet`，應用選單裡也會出現「claudia-pet」。不需要 root，也不會加開機自啟。加 `--connect` 可以同時接入 Claude Code 外掛和 Claude 桌面端。

在 GNOME 桌面上還會裝一個 GNOME Shell 擴充功能，讓她能待在 Claude 視窗裡（見下文「跟著 Claude 視窗」）。裝完要**登出電腦、重新登入一次**才生效（是系統的登入，Claude 賬號不受影響）。不想要的話加 `--no-extension`。

不安裝、直接從倉庫執行也可以（要先裝過一次，用的是同一個執行環境）：

```bash
./linux/claudia-pet
```

解除安裝（加 `--keep-data` 保留 `~/.claudia`）：

```bash
sh ~/.local/share/claudia-pet/linux/uninstall.sh
```

## 接入 Claude

和 Windows 版一樣，在右鍵「設定…」→「接入 Claude」裡點「接入」：

- **Claude Code 外掛**：改 `~/.claude/settings.json` 的 `env.CLAUDE_CODE_PLUGIN_DIRS`（Linux 上多個目錄用冒號隔開）。新開的 Code 工作階段生效。
- **Claude 桌面端（MCP）**：改 `~/.config/Claude/claude_desktop_config.json`。完全退出 Claude 再開啟後生效。

- **GNOME 擴充功能（跟著 Claude 視窗）**：只在 GNOME 桌面上有這一項，見下文。

改之前都會先備份，備份名是 `原檔名.bak-claudia-時間`。指令列也能接入：`claudia-pet --connect all`。

## 跟著 Claude 視窗

Wayland 下普通程式看不到別的視窗在哪，桌寵自己找不到 Claude。所以配了一個 GNOME Shell 擴充功能（`gnome-extension/`），它只做一件事：盯著 Claude 桌面端的主視窗，把位置、大小、是否最小化、在不在當前工作區，以及疊在它上面的視窗範圍，通過 D-Bus（`io.github.kirito1207.ClaudiaPet`）告訴桌寵。它不改 Claude，不動任何視窗，也不攔截輸入。

- 擴充功能裝在 `~/.local/share/gnome-shell/extensions/claudia-pet@kirito1207.github.io`。裝好、更新、撤銷後，都要登出電腦、重新登入一次才生效（Wayland 下 GNOME Shell 只在登入時載入擴充功能）。
- 擴充功能生效後，在「設定…」→「位置與多開」裡把她改成待在「Claude 視窗裡」。位置和 Windows 版一樣按「離 Claude 視窗右下角多遠」記。
- Claude 最小化、切到別的工作區時，她跟著藏起來。**她站的地方被別的視窗蓋住時，她整隻藏起來**：Wayland 下沒法只被擋住一部分，這一點和 Windows 版不一樣。
- 擴充功能沒裝、沒啟用、找不到 Claude 的視窗，或者 GNOME 升級後不認這個擴充功能時，她自動待在桌面上，不會消失。
- 擴充功能宣告支援 GNOME 50。GNOME 升到新的大版本後，要在 `metadata.json` 裡加上新版本號（必要時改程式碼）。
- 認 Claude 視窗的辦法：先看它屬於哪個應用（`com.anthropic.Claude.desktop`），再看視窗類名（`com.anthropic.Claude`），最後看程序的執行檔名（`claude-desktop`）。

## 和 Windows 版不一樣的地方

| 功能 | Linux 版 |
|---|---|
| 待在 Claude 視窗裡 | 要 GNOME Shell 擴充功能（見上文）；被別的視窗蓋住時整隻藏起來。沒有擴充功能時設定裡這個選項是灰的 |
| 視窗 | 走 XWayland（`QT_QPA_PLATFORM=xcb`）：Wayland 下普通視窗不能自己擺位置、置頂。視窗不歸視窗管理器管（override-redirect），GNOME 不會把它推回螢幕裡，挪動也不用等它，所以頭頂的透明區能伸出螢幕頂，碰邊按人物本體算 |
| 開啟時 | 視窗一出來就在原位，但外形（SHAPE）是空的、看不見；等人物立繪畫好再顯示，不會先看到名牌或圖片的佔位框。藏起來也是把外形設成空 |
| Claude 隨登入自啟 | 那時交給 MCP 的環境裡可能還沒有 `DISPLAY`：桌寵從 systemd 使用者工作階段補上，連不上圖形介面會在 30 秒內重試 |
| 點選穿透 | X11 SHAPE 擴充功能的輸入區域，只在人物、氣泡、名牌、額度上收滑鼠 |
| 隱藏快速鍵 | Wayland 下普通程式搶不到全域按鍵。在設定裡選了快速鍵後，會往 GNOME「自訂快速鍵」裡加一條，按下時執行 `claudia-pet --toggle`。預設不加 |
| 系統匣 | Qt 的系統系統匣（GNOME 上要有 AppIndicator 擴展才顯示，Ubuntu 自帶；KDE 等原生支援）。按一下、中鍵點系統匣圖示是叫她出來 |
| 通知 | libnotify（系統通知） |
| 「僅在 Claude 不在前景時通知」 | GNOME 擴充功能報告 Claude 主視窗在前景時不發通知；沒有焦點資料時照常通知 |
| 拖曳軌跡 | 每幀（16 毫秒）讀一次滑鼠位置交給網頁（Windows 版讀系統滑鼠歷史） |

## 指令列

```text
claudia-pet                     開啟（已經開著就讓她回到預設位置）
claudia-pet --toggle            藏起來 / 再執行一次出來
claudia-pet --show | --quit     叫出來 / 退出
claudia-pet --connect [plugin|mcp|gnome|all]、--disconnect [...]
```

記錄檔在 `~/.claudia/linux.log`。設定環境變數 `CLAUDIA_DEBUG=1` 後，記錄檔會寫得更詳細，控制 socket 也會接受除錯指令（`eval <js>`、`py <程式碼>`）。

## 程式碼

| 檔案 | 對應 Windows 版 |
|---|---|
| `claudia/main.py` | `Program.cs`：引數、單執行個體、啟動 |
| `claudia/pet.py` | `Pet*.cs`：視窗、滑鼠、拖曳和飛行、走路、大小、選單、設定、多開、通知 |
| `claudia/web.py` | WebView2 那部分 + `SpriteResources.cs`（Qt WebEngine）：`claudia://app/`、`claudia://data/` 兩個地址，以及 `chrome.webview.postMessage` 墊片 |
| `claudia/store.py` | `Store.cs`、`SpritePath.cs` |
| `claudia/claude.py` | `Pet.Claude.cs`、`Ensure.cs`、`Mcp.cs` |
| `claudia/system.py` | 系統匣、通知、快速鍵、控制 socket、鎖定螢幕 |
| `claudia/xshape.py` | 點選穿透；沒畫好、藏起來時把視窗外形設成空 |
| `claudia/xwin.py` | 前景視窗是否全螢幕（全螢幕時讓開）、直接問 X 伺服器滑鼠位置和按鍵 |
| `claudia/claude_window.py` | `Pet.Follow.cs` 裡找 Claude 視窗那部分：收 GNOME 擴充功能報來的狀態 |
| `gnome-extension/` | GNOME Shell 擴充功能：盯著 Claude 的視窗，在 D-Bus 上廣播 |
| `claudia/actions.py` | `Pet.Menu.cs` 裡的動作分組和中文名（兩邊要一起改） |
