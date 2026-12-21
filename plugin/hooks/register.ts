import type { EngineInterface, Register } from 'claude-code'

// Claudia × Claude Code
// 把工作階段裡發生的事寫成幾個小檔案，Claudia（桌寵）每 0.3 秒讀一次：
//   claude-state.json     現在在幹什麼（聽你說、思考、讀檔案、跑指令、完成、出錯、等你回答……）
//   claude-session-*.json  每個工作階段獨立寫自己的狀態
//   claude-quota.json     5 小時 / 每週額度（session.measure 推來的）
// 工作階段開始、你發訊息時順便看一眼桌寵在不在，不在就叫她出來（交給 claudia-pet.exe --ensure，見 app/src/Ensure.cs）。
// 只寫本機的狀態檔案，不改 Claude 的行為，出錯也不影響工作階段。改自 CrossPet 的 Claude Code mod（MIT）。

// 桌寵讀的是 %USERPROFILE%\.claudia\state
let dir: string | undefined
const sep = '\\'
async function stateDir($: EngineInterface): Promise<string | undefined> {
  if (dir) return dir
  const custom = await $.env.get('CLAUDIA_STATE_DIR')
  // 不放 AppData：Claude 商店版會把那裡新建的檔案重定向走（見 app/src/Store.cs）
  const profile = await $.env.get('USERPROFILE')
  dir = custom || (profile ? `${profile}\\.claudia\\state` : undefined)
  return dir
}
async function write($: EngineInterface, file: string, data: unknown): Promise<void> {
  const d = await stateDir($)
  if (!d) return
  await writeLatest($, `${d}${sep}${file}`, typeof data === 'string' ? data : JSON.stringify(data))
}
// 每個檔案最後交出去的那份內容。一筆寫入卡超過 JOB_MS 時佇列不等它，後面的先寫好了；它晚到會把舊內容蓋回去
// （實測：最後停在 listening，其實已經 Stop 了，2026-12-12）。寫完發現後面還有更新的，就把最新的那份再寫一次
let writeSeq = 0
const latest = new Map<string, { seq: number; text: string }>()
async function writeLatest($: EngineInterface, path: string, text: string): Promise<void> {
  let mine = ++writeSeq
  latest.set(path, { seq: mine, text })
  await $.fs.write(path, text)
  for (let last = latest.get(path); last && last.seq !== mine; last = latest.get(path)) {
    mine = last.seq
    await $.fs.write(path, last.text)
  }
}

// 寫檔排成一列：先後不亂（她演哪個動作看最後寫進去的那一筆，notify 的讀改寫也不會互相蓋掉），
// 但 hook 最多等 WAIT_MS 就放行：防毒軟體、網路磁碟讓寫入卡住時，不能拖慢 Claude 的每一次工具呼叫（2026-12-09）。
// 一筆寫入卡超過 JOB_MS 就不等它，讓後面的接著寫
const WAIT_MS = 300, JOB_MS = 5000
let queue: Promise<void> = Promise.resolve()
function within(p: Promise<void>, ms: number, unref = false): Promise<void> {
  if (typeof setTimeout !== 'function') return p
  return new Promise<void>(resolve => {
    const t: any = setTimeout(resolve, ms)
    if (unref) t?.unref?.()   // 卡住的那筆不要撐著程序不讓它結束
    p.then(() => { clearTimeout(t); resolve() }, () => { clearTimeout(t); resolve() })
  })
}
function post(job: () => Promise<void>): Promise<void> {
  const done = queue.then(() => within(job().catch(() => {}), JOB_MS, true))
  queue = done
  return within(done, WAIT_MS)
}

// flavor：剛跑完的指令是什麼（測試、建置、commit、push）、成功沒有，她換一句專用台詞（見 workFlavor）；
// secs：一輪結束時這一輪跑了幾秒，跑得久她會說出來（只在 LONG_TURN_S 以上才帶）
type State = { pose: string; event: string; tool: string; ts: number; after?: string; afterTs?: number; detail?: string; flavor?: string; secs?: number }
// 心跳：設定頁顯示「上次收到訊息」（只分到「剛剛 / 幾分鐘前」）。原來每次寫狀態都先等它寫完，一次工具呼叫前後各一次；
// 改成最多 30 秒寫一次、不等它（誰先寫誰後寫都不影響，2026-11-27 Codex 複審）。動作狀態照舊按順序寫（見上面的佇列）：先後決定她演哪個動作
let seenAt = 0
function heartbeat($: EngineInterface): void {
  const now = Date.now()
  if (now - seenAt < 30000) return
  seenAt = now
  write($, 'seen-plugin', String(Math.floor(now / 1000))).catch(() => {})
}
// extra：寫入前才算的欄位（氣泡說明要查開關檔，也放進佇列，不讓 hook 等）
function setState($: EngineInterface, state: State, extra?: () => Promise<Partial<State>>): Promise<void> {
  return post(async () => writeState($, extra ? { ...state, ...(await extra()) } : state))
}
async function writeState($: EngineInterface, state: State): Promise<void> {
  try {
    heartbeat($)
    let sid = ''
    try { sid = await $.session.id() } catch {}
    const { pose, event, ts } = state
    await Promise.allSettled([
      write($, 'claude-state.json', { ...state, sid, noticeV: 1 }),
      sid && write($, `claude-session-${encodeURIComponent(sid)}.json`, { sid, pose, event, ts, ...who }),
    ])
  } catch {}   // 寫不了就算了：不能影響 Claude
}

// 工作階段小卡片上寫的專案名（工作目錄的資料夾名，不寫完整路徑），和按卡片要切過去的視窗：
// claudia-pet.exe --whoami 從自己往上找到第一個有視窗的祖先程序（VS Code、Windows Terminal……），印出它的程序編號和程式名（見 app/src/SessionWindow.cs）。
// 每個程序只問一次，不等它：問到以後下一次寫工作階段狀態才帶上。只有 Windows 版有（2026-12-09）
const who: { project?: string; host?: number; hostExe?: string } = {}
let whoAsked = false
async function identify($: EngineInterface): Promise<void> {
  if (!who.project) {
    try { const p = baseName(await $.session.cwd()); if (p) who.project = p.slice(0, 40) } catch {}
  }
  if (whoAsked) return
  whoAsked = true
  const local = await $.env.get('LOCALAPPDATA')
  if (!local) return
  const exe = (await $.env.get('CLAUDIA_EXE')) || `${local}\\Programs\\claudia-pet\\claudia-pet.exe`
  if (!(await $.fs.exists(exe))) return
  const r = await $.process.run([exe, '--whoami'], { timeoutMs: 10_000 })
  const j = JSON.parse(String(r.stdout ?? '').trim() || '{}')
  if (Number.isInteger(j.host) && j.host > 0) { who.host = j.host; who.hostExe = String(j.exe ?? '').slice(0, 60) }
}

// Durable per-session notifications avoid losing a short-lived state between pet polls.
let noticeSequence = 0
function notify($: EngineInterface, kind: 'complete' | 'error' | 'waiting'): Promise<void> {
  return post(() => writeNotice($, kind))
}
async function writeNotice($: EngineInterface, kind: 'complete' | 'error' | 'waiting'): Promise<void> {
  try {
    // 桌寵自己的聊天視窗（app/src/ClaudeChat.cs 設 CLAUDIA_CHAT=1）：你就在她的視窗裡，不跳「回到 Claude 看一下」的通知
    if (await $.env.get('CLAUDIA_CHAT')) return
    const d = await stateDir($); if (!d) return
    let sid = 'default'; try { sid = await $.session.id() } catch {}
    const file = `${d}${sep}claude-notify-${encodeURIComponent(sid).slice(0, 100)}.json`
    let events: { id: string; kind: string; ts: number }[] = []
    try { events = JSON.parse(await $.fs.read(file)).events || [] } catch {}
    const ts = Date.now() / 1000
    events = events.filter(e => ts - e.ts < 120).slice(-31)
    events.push({ id: `${sid}:${Date.now()}:${++noticeSequence}`, kind, ts })
    await writeLatest($, file, JSON.stringify({ events }))
  } catch {} // Notification failure must never affect a Claude session.
}

// 叫她出來：claudia-pet.exe --ensure 自己判斷（已經在跑、你剛從選單退出過就不開），並用獨立程序開啟，不會跟著這個工作階段一起被關掉。
// 一分鐘內最多看一次；不等它跑完，失敗也不影響 Claude
let lastEnsure = 0
async function ensurePet($: EngineInterface): Promise<void> {
  if (Date.now() - lastEnsure < 60_000) return
  lastEnsure = Date.now()
  const local = await $.env.get('LOCALAPPDATA')
  const exe = (await $.env.get('CLAUDIA_EXE'))
    || (local ? `${local}\\Programs\\claudia-pet\\claudia-pet.exe` : '')
  if (!exe || !(await $.fs.exists(exe))) return
  await $.process.run([exe, '--ensure'], { timeoutMs: 10_000 })
}

// 記帳類工具：只是 Claude 自己整理待辦、找工具、跟子代理傳話，不算在幹活。不換動作、不顯示氣泡、不算進「一輪用了多少次工具」
const BOOKKEEPING = new Set(['toolsearch', 'todowrite', 'sendmessage', 'subagenthandback', 'listagents', 'taskstop', 'schedulewakeup'])
export const isBookkeeping = (tool: string) => BOOKKEEPING.has(tool.toLowerCase())

// 氣泡顯示「正在做什麼」：設定「接入 Claude」頁的兩個開關，桌寵開著時在狀態目錄放對應的檔案。
//   activity-detail  說一句短短的說明：檔案只留檔名、網址只留主機名，指令只寫 Claude 給的說明或程式名，搜尋不寫關鍵字
//   activity-full    顯示完整內容（預設關）：指令連參數、搜尋的關鍵字，Claude 呼叫工具前說的話也說出來。
//                    寫進檔案前先遮掉看起來像密碼、token 的字串（見 redact），但遮不乾淨：分享畫面時建議關掉（2026-12-09）
const DETAIL_MAX = 80
let flagsAt = 0, detailOn = false, fullOn = false
let lastSaid = ''   // 上一次氣泡裡說過的 Claude 那句話：同一句不重複說
async function detailFlags($: EngineInterface): Promise<{ on: boolean; full: boolean }> {
  if (Date.now() - flagsAt >= 5000) {
    flagsAt = Date.now()
    try {
      const d = await stateDir($)
      detailOn = !!d && await $.fs.exists(`${d}${sep}activity-detail`)
      fullOn = detailOn && await $.fs.exists(`${d}${sep}activity-full`)
    } catch { detailOn = fullOn = false }
  }
  return { on: detailOn, full: fullOn }
}
const baseName = (p: unknown) => typeof p === 'string' ? p.split(/[\\/]/).filter(Boolean).pop() ?? '' : ''
// 精簡模式的指令只留程式名（第一個字、去掉路徑和引號）
function commandName(c: unknown): string {
  if (typeof c !== 'string') return ''
  const words = c.trim().split(/\r?\n/)[0].split(/\s+/).map(w => w.replace(/^['"&(]+|['")]+$/g, ''))
  const word = words.find(w => w && !/^[A-Za-z_][A-Za-z0-9_]*=/.test(w)) ?? ''   // 跳過開頭的 FOO=bar
  return baseName(word)
}
// 完整模式的指令：第一個非空行，有好幾行時後面加「…」
function commandLine(c: unknown): string {
  if (typeof c !== 'string') return ''
  const lines = c.split(/\r?\n/).map(l => l.trim()).filter(Boolean)
  return lines.length ? lines[0] + (lines.length > 1 ? ' …' : '') : ''
}
function hostOf(u: unknown): string { try { return new URL(String(u)).host } catch { return '' } }

// 遮掉看起來像機密的字串，換成 ***：已知格式的 token、Authorization 標頭、網址裡的帳密、
// 名字帶 password / token / secret / key 的變數和參數。照樣式認，認不出的（例如裸的一串亂碼）還是會顯示
// 開頭可以是任意一串字元的樣式（[\w.-]*、\w+）前面加 (?<!…)：只從一串字元的開頭起跑。不加的話一長串沒有空白的字
// （4 萬字的 hex）每個位置都重掃到底，O(n²)，10 萬字要 7 秒，hook 是同步卡住的（2026-12-12 實測）。比對本來就取最左邊的，遮的結果不變
const SECRET_NAME = String.raw`[\w.-]*(?:passw(?:or)?d|passwd|pwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|credential|auth(?!or)|cookie|session[_-]?id|signature)[\w.-]*`
const SECRET_FORMATS: [RegExp, string][] = [
  [/\b(?:sk|rk|pk)-[A-Za-z0-9_-]{16,}/g, '***'],                         // OpenAI / Anthropic / Stripe 類
  [/\bgh[pousr]_[A-Za-z0-9]{20,}|\bgithub_pat_\w{20,}/g, '***'],          // GitHub
  [/\bglpat-[\w-]{20,}/g, '***'],                                           // GitLab
  [/\bxox[abprs]-[\w-]{10,}/g, '***'],                                      // Slack
  [/\b(?:AKIA|ASIA)[0-9A-Z]{16}\b/g, '***'],                                // AWS access key
  [/\bAIza[\w-]{30,}/g, '***'],                                             // Google API key
  [/\beyJ[\w-]{8,}\.[\w-]{8,}\.[\w-]{8,}/g, '***'],                         // JWT
  [/\b(Bearer|Basic|Token)\s+[\w.~+/=-]{6,}/gi, '$1 ***'],                   // Authorization 標頭
  [/(?<!\w)(\w+:\/\/)[^\s/:@]+:[^\s/@]+@/g, '$1***@'],                             // https://user:pass@host
  [/((?:^|\s)(?:-u|--user)\s+)([^\s:]+):\S+/g, '$1$2:***'],                 // curl -u user:pass
  // --password xxx、-Token xxx、/p:Password=xxx 這類參數（一個或兩個減號、斜線都算）
  [new RegExp(String.raw`((?:^|\s)(?:--?|/)${SECRET_NAME}(?:\s+|[=:]))("[^"]*"|'[^']*'|[^\s"'」）]+)`, 'gi'), '$1***'],
  // PASSWORD=xxx、$env:API_KEY = "xxx"、token: xxx、?access_token=xxx
  [new RegExp(String.raw`((?<![\w.-])${SECRET_NAME}\s*[=:]\s*)("[^"]*"|'[^']*'|[^\s"'&;,)」）]+)`, 'gi'), '$1***'],
]
export function redact(text: string): string {
  for (const [re, to] of SECRET_FORMATS) text = text.replace(re, to)
  return text
}

export function detailOf(tool: string, a: Record<string, unknown>, full = false): string {
  const t = tool.toLowerCase()
  const s = (v: unknown) => typeof v === 'string' ? v.trim() : ''
  let text = ''
  if (t === 'bash' || t === 'powershell') {
    const why = s(a.description)
    if (full) { const cmd = commandLine(a.command); text = why && cmd ? `${why}：${cmd}` : why || (cmd && `跑 ${cmd}`) }
    else text = why || (commandName(a.command) && `跑 ${commandName(a.command)}`)
  }
  else if (t === 'read') text = baseName(a.file_path) && `讀 ${baseName(a.file_path)}`
  else if (t === 'edit' || t === 'notebookedit') text = baseName(a.file_path ?? a.notebook_path) && `改 ${baseName(a.file_path ?? a.notebook_path)}`
  else if (t === 'write') text = baseName(a.file_path) && `寫 ${baseName(a.file_path)}`
  else if (t === 'grep') {
    const where = baseName(a.path) || s(a.glob)
    text = full && s(a.pattern) ? `搜尋「${s(a.pattern)}」${where ? `（${where}）` : ''}` : '搜尋檔案內容'
  }
  else if (t === 'glob') text = s(a.pattern) && `找 ${s(a.pattern)}`
  else if (t === 'websearch') text = full && s(a.query) ? `查「${s(a.query)}」` : '上網查資料'
  else if (t === 'webfetch') text = hostOf(a.url) && `看 ${hostOf(a.url)}`
  else if (t === 'agent' || t === 'task') { const job = [s(a.subagent_type), s(a.description)].filter(Boolean).join('：'); text = job && `派 ${job}` }
  else if (t === 'skill') text = s(a.skill) && `用技能 ${s(a.skill)}`
  else if (t === 'askuserquestion') text = ''   // 問你問題：用她自己「有事問你」的台詞
  else if (t.startsWith('mcp__')) text = tool.split('__').slice(1).join(': ')
  else text = tool
  return clip(full ? redact(text) : text)
}
const clip = (text: string) => {
  text = text.replace(/\s+/g, ' ').trim()
  return text.length > DETAIL_MAX ? text.slice(0, DETAIL_MAX - 1) + '…' : text
}

// 完整模式：Claude 這一步呼叫工具前說的話。從最新一則往回看助理訊息（文字和工具呼叫可能分成好幾則），碰到使用者訊息就停。
// 只取最後一段文字的第一段（空行前），去掉 Markdown 的強調、行內程式碼記號，也遮掉機密
export function narrationOf(rows: readonly { role: string; text?: string }[]): string {
  for (let i = rows.length - 1; i >= 0 && rows[i].role === 'assistant'; i--) {
    const t = (rows[i].text ?? '').trim()
    if (!t) continue
    const para = t.split(/\r?\n\s*\r?\n/)[0].replace(/[*`]+/g, '').replace(/^\s*[#>]+\s*/gm, '')
    return clip(redact(para))
  }
  return ''
}

function poseForTool(tool: string): string {
  const t = tool.toLowerCase()
  if (t === 'askuserquestion') return 'asking'  // 停下來問你問題、讓你選
  if (/read|grep|glob|list|view|cat/.test(t)) return 'reading'
  if (/write|edit|patch|replace|create/.test(t)) return 'writing'
  if (/web|fetch|browse|search|http/.test(t)) return 'searching'
  if (/agent|task|subagent|delegate/.test(t)) return 'delegating'
  return 'running'
}

// 額度：各視窗顯示「已用」百分比（照 Claude 自己的樣子，2026-11-07 起；以前寫剩餘），只給用得最多的那個標重置時間；
// bars 給「額度條」樣式用，裡面照舊存剩餘比例 left（網頁按它算已用、錢袋檔位）
type Limit = { kind: string; percentUsed: number; resetsAt?: string }
const LABEL: Record<string, string> = { five_hour: '5小時', seven_day: '本週', spend_limit: '花費' }
export function quotaOf(limits: Limit[]) {
  const shown = limits.filter(l => l.kind in LABEL)
  if (shown.length === 0) return null
  const top = shown.reduce((a, b) => (b.percentUsed > a.percentUsed ? b : a))
  const pad = (n: number) => String(n).padStart(2, '0')
  const parts = shown.map(l => {
    let piece = `${LABEL[l.kind]} 已用 ${Math.min(100, Math.max(0, Math.round(l.percentUsed)))}%`
    if (l === top && l.resetsAt) {
      const d = new Date(l.resetsAt)
      const soon = d.getTime() - Date.now() < 86_400_000
      piece += ` · ${soon ? `${pad(d.getHours())}:${pad(d.getMinutes())}` : `${d.getMonth() + 1}/${d.getDate()}`} 重置`
    }
    return piece
  })
  const bars = shown.map(l => ({
    label: LABEL[l.kind],
    left: Math.max(0, 100 - Math.round(l.percentUsed)) / 100,
    ...(l.resetsAt ? { reset: Math.round(new Date(l.resetsAt).getTime() / 1000) } : {}),
  }))
  return { text: parts.join(' ｜ '), low: top.percentUsed >= 90, bars }
}

// 空額度：網頁按它不顯示額度、不算緊張、不換錢袋檔位
export const NO_QUOTA = { text: '', low: false, bars: [] as never[] }

// 這個工作階段是不是走別家介面（不會報官方額度）：看 Claude Code 切換 provider 用的環境變數
// $.env.get 只收字面字串（Claude Code 要能列出模組讀哪些變數），傳變數的話整個模組載入失敗、所有 hook 都不跑（2026-12-09）
async function thirdPartyProvider($: EngineInterface): Promise<boolean> {
  const flags = [await $.env.get('CLAUDE_CODE_USE_BEDROCK'), await $.env.get('CLAUDE_CODE_USE_VERTEX'), await $.env.get('CLAUDE_CODE_USE_FOUNDRY')]
  for (const f of flags) {
    const v = f?.trim().toLowerCase()
    if (v && v !== '0' && v !== 'false') return true
  }
  const base = (await $.env.get('ANTHROPIC_BASE_URL'))?.trim()
  return !!base && !/^https:\/\/api\.anthropic\.com\/?$/i.test(base)
}

const BIG_JOB_TOOLS = 8   // 一輪裡用了這麼多次工具，完成時「得意」一下
const LONG_TURN_S = 180   // 一輪跑了這麼多秒以上：完成時說出跑了多久（2026-12-09）
const PROUD_TURN_S = 300  // 跑了這麼多秒以上：工具用得少也算大工程，「得意」一下

// 剛跑完的指令是哪一種：只在外掛裡看指令文字分類，指令本身不寫進任何檔案（裡面可能有 token、路徑）。
// 一行裡有好幾個時按 push → commit → 測試 → 建置的順序認一個。commit / push 失敗不另說，照舊「哎呀」
const TEST_CMD = /\b(pytest|jest|vitest|mocha|rspec|phpunit|ctest|invoke-pester)\b|\b(npm|pnpm|yarn|bun)\s+(run\s+)?test\b|\b(go|cargo|dotnet|deno|mix)\s+test\b|\bpython[\d.]*\s+(-\S+\s+)*-m\s+(pytest|unittest)\b|\bnode\s+\S*test[\w.-]*\.[cm]?[jt]s\b/
const BUILD_CMD = /\b(npm|pnpm|yarn|bun)\s+(run\s+)?build\b|\b(dotnet|cargo|go)\s+build\b|\b(msbuild|cmake|ninja|gradlew?|mvn|tsc)\b|(^|[\s;&|(])make\b|\bbuild\.(ps1|sh|cmd|bat)\b/
const GIT_SUB = (sub: string) => new RegExp(`\\bgit(\\s+-[cC]\\s+\\S+)*\\s+${sub}\\b`)
export function workFlavor(tool: string, input: Record<string, unknown>, failed: boolean): string {
  const t = tool.toLowerCase()
  if (t !== 'bash' && t !== 'powershell') return ''
  const c = typeof input.command === 'string' ? input.command.toLowerCase() : ''
  if (!c) return ''
  if (GIT_SUB('push').test(c)) return failed ? '' : 'push'
  if (GIT_SUB('commit').test(c)) return failed ? '' : 'commit'
  if (TEST_CMD.test(c)) return failed ? 'testFail' : 'testPass'
  if (BUILD_CMD.test(c)) return failed ? 'buildFail' : 'buildPass'
  return ''
}
// 這行指令裡 commit 了幾次：「今天的成績」的 commit 數另外數，不看 workFlavor。
// 常見的 git commit ... && git push 在 workFlavor 裡認成 push，之前 commit 就漏算了（2026-12-09）
export function commitCount(tool: string, input: Record<string, unknown>): number {
  const t = tool.toLowerCase()
  if (t !== 'bash' && t !== 'powershell') return 0
  const c = typeof input.command === 'string' ? input.command.toLowerCase() : ''
  return c ? (c.match(new RegExp(GIT_SUB('commit').source, 'g')) ?? []).length : 0
}

// ---- 今天的成績（右鍵選單「今天的成績」）----
// 每個工作階段寫自己的 claude-day-<sid>.json，只有這個工作階段寫它，不會跟別的工作階段搶；桌寵把今天的各份加起來。
// 只記次數和秒數；改過哪些檔案只留路徑的短雜湊（算有幾個不同的檔案），不留檔名和路徑。
// 同一個工作階段換了程序接著用（--resume）：第一次寫之前先把檔案裡今天的數加回來
type Day = { day: string; turns: number; tools: number; work: number; longest: number; commits: number; testPass: number; testFail: number; files: string[] }
const DAY_FILES_MAX = 2000
const today = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}` }
const emptyDay = (day: string): Day => ({ day, turns: 0, tools: 0, work: 0, longest: 0, commits: 0, testPass: 0, testFail: 0, files: [] })
export function pathHash(p: string): string {   // FNV-1a 32 位：只用來數有幾個不同的檔案
  let h = 0x811c9dc5
  for (const ch of p.replace(/\\/g, '/').toLowerCase()) { h ^= ch.codePointAt(0)!; h = Math.imul(h, 0x01000193) >>> 0 }
  return h.toString(36)
}
export function mergeDay(a: Day, b: Partial<Day> | null | undefined): Day {
  if (!b || b.day !== a.day) return a
  const n = (v: unknown) => typeof v === 'number' && isFinite(v) && v > 0 ? v : 0
  const files = [...new Set([...(Array.isArray(b.files) ? b.files.filter(f => typeof f === 'string') : []), ...a.files])].slice(-DAY_FILES_MAX)
  return { day: a.day, turns: a.turns + n(b.turns), tools: a.tools + n(b.tools), work: a.work + n(b.work), longest: Math.max(a.longest, n(b.longest)),
    commits: a.commits + n(b.commits), testPass: a.testPass + n(b.testPass), testFail: a.testFail + n(b.testFail), files }
}
// 一個工作階段的帳本：今天的數，和檔案裡原有的數加回來了沒有。寫檔的函式必須寫在檔案頂層：
// Claude Code 載入前掃原始碼，$ 只准傳給頂層宣告的函式，傳給 register 裡的閉包整個模組不載入（2026-12-09）
type DayBook = { day: Day; loaded: boolean }
const newBook = (): DayBook => ({ day: emptyDay(today()), loaded: false })
function bookDay(book: DayBook): Day { const d = today(); if (book.day.day !== d) book.day = emptyDay(d); return book.day }   // 過了午夜從頭算
function saveDay($: EngineInterface, book: DayBook): Promise<void> {
  return post(async () => writeDay($, book))
}
async function writeDay($: EngineInterface, book: DayBook): Promise<void> {
  try {
    const dir = await stateDir($); if (!dir) return
    let sid = ''; try { sid = await $.session.id() } catch {}
    if (!sid) return
    const file = `${dir}${sep}claude-day-${encodeURIComponent(sid).slice(0, 100)}.json`
    if (!book.loaded) { book.loaded = true; try { book.day = mergeDay(bookDay(book), JSON.parse(await $.fs.read(file))) } catch {} }
    await writeLatest($, file, JSON.stringify(bookDay(book)))
  } catch {}   // 記不了就算了：不能影響 Claude
}

export const register: Register = on => {
  let tools = 0
  const now = () => Date.now() / 1000
  // 子代理和主對話同時工作（2026-11-26 使用者定）：派任務以後主對話照常換動作（桌寵那邊先播滿派任務的一圈）；
  // 主對話這一輪結束、子代理還在跑，就重新派任務；子代理全結束、主對話也閒著，回待機（桌寵先演派任務的收尾）。
  // 子代理的每一步只在主對話閒著時才寫派任務，不然主對話讀檔案、子代理又寫派任務，她會來回切。
  // 子代理 2 分鐘沒動靜（沒收到它的結束事件）就當它結束了
  const subagents = new Map<string, number>()   // agentId → 最後一次動靜（秒）
  let mainBusy = false
  const liveSubagents = () => {
    const t = now()
    for (const [id, ts] of subagents) if (t - ts > 120) subagents.delete(id)
    return subagents.size
  }

  // 今天的成績：記在記憶體裡，一輪結束時寫一次（見上面 Day）
  let book = newBook()
  const dayNow = () => bookDay(book)
  const countTool = (tool: string, input: Record<string, unknown>, failed: boolean, flavor: string, background: boolean) => {
    const d = dayNow()
    d.tools += 1
    if (!failed && !background) d.commits += commitCount(tool, input)
    if (flavor === 'testPass') d.testPass += 1
    else if (flavor === 'testFail') d.testFail += 1
    const t = tool.toLowerCase(), p = input.file_path ?? input.notebook_path
    if (!failed && (t === 'edit' || t === 'write' || t === 'notebookedit') && typeof p === 'string' && p) {
      const h = pathHash(p)
      if (!d.files.includes(h)) { d.files.push(h); if (d.files.length > DAY_FILES_MAX) d.files.shift() }
    }
  }
  on('session.start', async ($, e, next) => {
    mainBusy = false; subagents.clear()
    book = newBook()   // 換了工作階段（/clear）：另起一份，上一份在它的最後一輪結束時寫過了
    void ensurePet($).catch(() => {})
    void identify($).catch(() => {})
    await setState($, { pose: 'idle', event: 'SessionStart', tool: '', ts: now() })
    // usage() 有認得的額度就寫上。一個都沒報時分兩種：
    //   - 走別家介面（Bedrock / Vertex / Foundry / 自訂 ANTHROPIC_BASE_URL）：寫空額度把舊數字清掉，
    //     不然桌寵會一直掛著上次官方賬號的數（2026-11-15）
    //   - 官方賬號剛開工作階段、還沒收到第一個回覆：額度本來就還沒來，不動舊檔。之前這裡也清，
    //     結果每開一個新工作階段額度就消失，要等第一個回覆才回來（2026-12-09 改）
    // 讀不到（拋錯）就不動
    try {
      const q = quotaOf((await $.session.usage()).rateLimits ?? [])
      if (q) await post(() => write($, 'claude-quota.json', q))
      else if (await thirdPartyProvider($)) await post(() => write($, 'claude-quota.json', NO_QUOTA))
    } catch {}
    return next(e)
  })

  on('prompt.submit', async ($, e, next) => {
    void ensurePet($).catch(() => {})
    void identify($).catch(() => {})   // 外掛在工作階段中途才載入（沒收到 session.start）時在這裡補問
    tools = 0
    mainBusy = true
    lastSaid = ''
    await setState($, { pose: 'listening', event: 'UserPromptSubmit', tool: '', ts: now() })
    return next(e)
  })

  on('tool.call', async ($, e, next) => {
    const detail = async (): Promise<Partial<State>> => {
      const flags = await detailFlags($)
      if (!flags.on) return {}
      // 完整模式、主對話裡 Claude 先說了一句新的話：這次說她那句，之後的工具呼叫照舊說在做什麼
      if (flags.full && !e.agentId) {
        try {
          const rows = await $.session.messages({ last: 8 })
          const said = 'deny' in rows ? '' : narrationOf(rows)
          if (said && said !== lastSaid) { lastSaid = said; return { detail: said } }
        } catch {}
      }
      try { const d = detailOf(e.tool, e as unknown as Record<string, unknown>, flags.full); return d ? { detail: d } : {} } catch { return {} }
    }
    // 子代理自己的工具呼叫：主對話還在等它，她繼續派任務，不跟著它的每一步換成看書、工作（換來換去會閃），
    // 也不算進「一輪用了多少次工具」。子代理在背景跑時主對話的 Agent 呼叫馬上就返回，靠這裡把派任務續上（2026-11-24）
    const input = e as unknown as Record<string, unknown>
    // 工具做完：成沒成功、是哪一種指令（背景跑的指令這時還沒結果，不算）
    const outcome = (r: Awaited<ReturnType<typeof next>>) => {
      const failed = 'deny' in r && r.deny !== undefined ? true : r.isError === true
      const res = (r as { result?: unknown }).result as Record<string, unknown> | undefined
      const background = !failed && !!res && typeof res === 'object' && (!!res.backgroundTaskId || res.interrupted === true)
      let flavor = ''
      try { flavor = background ? '' : workFlavor(e.tool, input, failed) } catch {}
      return { failed, flavor, background }
    }
    if (e.agentId) {
      subagents.set(String(e.agentId), now())
      if (isBookkeeping(e.tool)) return next(e)
      if (!mainBusy) await setState($, { pose: 'delegating', event: 'PreToolUse', tool: e.tool, ts: now() }, detail)
      const r = await next(e)
      try { const o = outcome(r); countTool(e.tool, input, o.failed, o.flavor, o.background) } catch {}   // 子代理的工具也算進今天的成績，但她不換台詞
      return r
    }
    if (isBookkeeping(e.tool)) return next(e)   // 記帳類工具：她照舊做手上的事
    tools += 1
    if (e.tool.toLowerCase() === 'askuserquestion') await notify($, 'waiting')
    await setState($, { pose: poseForTool(e.tool), event: 'PreToolUse', tool: e.tool, ts: now() }, detail)
    const r = await next(e)
    const { failed, flavor, background } = outcome(r)
    try { countTool(e.tool, input, failed, flavor, background) } catch {}
    await setState($, { pose: failed ? 'oops' : 'thinking', event: 'PostToolUse', tool: e.tool, ts: now(), ...(flavor ? { flavor } : {}) })
    return r
  })

  on('turn.complete', async ($, e, next) => {
    if (e.agentId) {   // 子代理做完：不慶祝、不發「完成」通知，主對話接著幹；最後一個做完、主對話也閒著，回待機
      subagents.delete(String(e.agentId))
      if (!mainBusy && liveSubagents() === 0) await setState($, { pose: 'idle', event: 'SubagentsDone', tool: '', ts: now() })
      void saveDay($, book)
      return next(e)
    }
    const r = await next(e)
    const secs = typeof e.durationMs === 'number' && e.durationMs > 0 ? Math.round(e.durationMs / 1000) : 0
    const pose = e.reason === 'answer' ? (tools >= BIG_JOB_TOOLS || secs >= PROUD_TURN_S ? 'proud' : 'happy') : e.reason === 'aborted' ? 'surprised' : 'oops'
    const long = e.reason === 'answer' && secs >= LONG_TURN_S ? { secs } : {}
    tools = 0
    mainBusy = false
    const d = dayNow()
    d.turns += 1; d.work += secs; d.longest = Math.max(d.longest, secs)
    void saveDay($, book)
    const running = liveSubagents()
    if (running > 0) {   // 主對話這一輪完了、子代理還在跑：先演完成（after），再重新派任務
      const ts = now()
      await setState($, { pose: 'delegating', event: 'Stop', tool: '', ts, after: pose, afterTs: ts, ...long })
    } else await setState($, { pose, event: 'Stop', tool: '', ts: now(), ...long })
    // 子代理還在背景跑時還沒輪到你：不發「完成」通知。它們跑完時 Claude Code 會叫醒主對話再跑一輪，
    // 那一輪的 Stop 才通知（DeskShardling 10db749）。背景的指令沒有結束事件可看，只能算子代理
    if (e.reason === 'answer') { if (running === 0) await notify($, 'complete') }
    else if (e.reason !== 'aborted') await notify($, 'error')
    return r
  })

  // 要你授權 / MCP 要你填表：只認真的彈到你面前的那一刻
  on('classic.Notification', async ($, e, next) => {
    const kind = String(e.notification_type ?? '').toLowerCase()
    if (kind === 'permission_prompt' || kind === 'elicitation_dialog') {
      await setState($, { pose: 'asking', event: 'Notification', tool: '', ts: now() })
      await notify($, 'waiting')
    }
    return next(e)
  })

  // 壓縮上下文：只管主對話；手動 /compact 壓完這一輪就結束了，得自己收尾
  on('session.compact', async ($, e, next) => {
    const shown = (e.trigger === 'manual' || e.trigger === 'auto') && !e.agentId
    if (shown) await setState($, { pose: 'compact', event: 'PreCompact', tool: '', ts: now() })
    const r = await next(e)
    if (shown) await setState($, e.trigger === 'manual'
      ? { pose: 'happy', event: 'Stop', tool: '', ts: now() }
      : { pose: 'thinking', event: 'PostCompact', tool: '', ts: now() })
    return r
  })

  on('session.measure', async ($, e, next) => {
    try {
      const q = quotaOf(e.rateLimits.map(l => ({ kind: l.kind, percentUsed: l.percentUsed, resetsAt: l.resetsAt })))
      if (q) await post(() => write($, 'claude-quota.json', q))
    } catch {}
    return next(e)
  })
}
