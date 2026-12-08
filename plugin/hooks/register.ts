import type { EngineInterface, Register } from 'claude-code'

// Claudia × Claude Code
// 把工作階段裡發生的事寫成幾個小檔案，Claudia（桌寵）每 0.3 秒讀一次：
//   claude-state.json     現在在幹什麼（聽你說、思考、讀檔案、跑指令、完成、出錯、等你回答……）
//   claude-session-*.json  每個工作階段獨立寫自己的狀態
//   claude-quota.json     5 小時 / 每週額度（session.measure 推來的）
// 工作階段開始、你發訊息時順便看一眼桌寵在不在，不在就叫她出來（交給 claudia-pet.exe --ensure，見 app/src/Ensure.cs）。
// 只寫本機的狀態檔案，不改 Claude 的行為，出錯也不影響工作階段。改自 CrossPet 的 Claude Code mod（MIT）。

// Windows 有 USERPROFILE、用反斜槓；Linux 版（linux/）用 HOME 和斜槓。兩邊的桌寵讀的都是 ~/.claudia/state
let dir: string | undefined
let sep = '\\'
async function stateDir($: EngineInterface): Promise<string | undefined> {
  if (dir) return dir
  const custom = await $.env.get('CLAUDIA_STATE_DIR')
  // 不放 AppData：Claude 商店版會把那裡新建的檔案重定向走（見 app/src/Store.cs）
  const profile = await $.env.get('USERPROFILE')
  const home = profile ? undefined : await $.env.get('HOME')
  if (!profile && home) sep = '/'
  dir = custom || (profile ? `${profile}\\.claudia\\state` : home ? `${home}/.claudia/state` : undefined)
  return dir
}
async function write($: EngineInterface, file: string, data: unknown): Promise<void> {
  const d = await stateDir($)
  if (!d) return
  await $.fs.write(`${d}${sep}${file}`, typeof data === 'string' ? data : JSON.stringify(data))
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

type State = { pose: string; event: string; tool: string; ts: number; after?: string; afterTs?: number; detail?: string }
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
      sid && write($, `claude-session-${encodeURIComponent(sid)}.json`, { sid, pose, event, ts }),
    ])
  } catch {}   // 寫不了就算了：不能影響 Claude
}

// Durable per-session notifications avoid losing a short-lived state between pet polls.
let noticeSequence = 0
function notify($: EngineInterface, kind: 'complete' | 'error' | 'waiting'): Promise<void> {
  return post(() => writeNotice($, kind))
}
async function writeNotice($: EngineInterface, kind: 'complete' | 'error' | 'waiting'): Promise<void> {
  try {
    const d = await stateDir($); if (!d) return
    let sid = 'default'; try { sid = await $.session.id() } catch {}
    const file = `${d}${sep}claude-notify-${encodeURIComponent(sid).slice(0, 100)}.json`
    let events: { id: string; kind: string; ts: number }[] = []
    try { events = JSON.parse(await $.fs.read(file)).events || [] } catch {}
    const ts = Date.now() / 1000
    events = events.filter(e => ts - e.ts < 120).slice(-31)
    events.push({ id: `${sid}:${Date.now()}:${++noticeSequence}`, kind, ts })
    await $.fs.write(file, JSON.stringify({ events }))
  } catch {} // Notification failure must never affect a Claude session.
}

// 叫她出來：claudia-pet.exe（Linux 是 ~/.local/bin/claudia-pet）--ensure 自己判斷（已經在跑、你剛從選單退出過就不開），並用獨立程序開啟，不會跟著這個工作階段一起被關掉。
// 一分鐘內最多看一次；不等它跑完，失敗也不影響 Claude
let lastEnsure = 0
async function ensurePet($: EngineInterface): Promise<void> {
  if (Date.now() - lastEnsure < 60_000) return
  lastEnsure = Date.now()
  const local = await $.env.get('LOCALAPPDATA')
  const home = local ? undefined : await $.env.get('HOME')
  const exe = (await $.env.get('CLAUDIA_EXE'))
    || (local ? `${local}\\Programs\\claudia-pet\\claudia-pet.exe` : home ? `${home}/.local/bin/claudia-pet` : '')
  if (!exe || !(await $.fs.exists(exe))) return
  await $.process.run([exe, '--ensure'], { timeoutMs: 10_000 })
}

// 記帳類工具：只是 Claude 自己整理待辦、找工具、跟子代理傳話，不算在幹活。不換動作、不顯示氣泡、不算進「一輪用了多少次工具」
const BOOKKEEPING = new Set(['toolsearch', 'todowrite', 'sendmessage', 'subagenthandback', 'listagents', 'taskstop', 'schedulewakeup'])
export const isBookkeeping = (tool: string) => BOOKKEEPING.has(tool.toLowerCase())

// 氣泡顯示「正在做什麼」（設定「接入 Claude」頁的開關，桌寵開著時在狀態目錄放 activity-detail 這個檔案）。
// 只寫一句短短的說明：檔案只留檔名、網址只留主機名，指令優先用 Claude 自己寫的 description；對話內容一律不寫
const DETAIL_MAX = 60
let detailOnAt = 0, detailOn = false
async function detailEnabled($: EngineInterface): Promise<boolean> {
  if (Date.now() - detailOnAt < 5000) return detailOn
  detailOnAt = Date.now()
  try { const d = await stateDir($); detailOn = !!d && await $.fs.exists(`${d}${sep}activity-detail`) } catch { detailOn = false }
  return detailOn
}
const baseName = (p: unknown) => typeof p === 'string' ? p.split(/[\\/]/).filter(Boolean).pop() ?? '' : ''
// 指令只留程式名（第一個字、去掉路徑和引號）：指令後面的參數可能帶 token、密碼這類東西，不寫進狀態檔案（2026-12-09）
function commandName(c: unknown): string {
  if (typeof c !== 'string') return ''
  const words = c.trim().split(/\r?\n/)[0].split(/\s+/).map(w => w.replace(/^['"&(]+|['")]+$/g, ''))
  const word = words.find(w => w && !/^[A-Za-z_][A-Za-z0-9_]*=/.test(w)) ?? ''   // 跳過開頭的 FOO=bar
  return baseName(word)
}
function hostOf(u: unknown): string { try { return new URL(String(u)).host } catch { return '' } }
export function detailOf(tool: string, a: Record<string, unknown>): string {
  const t = tool.toLowerCase()
  const s = (v: unknown) => typeof v === 'string' ? v.trim() : ''
  let text = ''
  if (t === 'bash' || t === 'powershell') text = s(a.description) || (commandName(a.command) && `跑 ${commandName(a.command)}`)
  else if (t === 'read') text = baseName(a.file_path) && `讀 ${baseName(a.file_path)}`
  else if (t === 'edit' || t === 'notebookedit') text = baseName(a.file_path ?? a.notebook_path) && `改 ${baseName(a.file_path ?? a.notebook_path)}`
  else if (t === 'write') text = baseName(a.file_path) && `寫 ${baseName(a.file_path)}`
  // 搜尋的字串和上網查的關鍵字可能是私人內容，只說在做什麼
  else if (t === 'grep') text = '搜尋檔案內容'
  else if (t === 'glob') text = s(a.pattern) && `找 ${s(a.pattern)}`
  else if (t === 'websearch') text = '上網查資料'
  else if (t === 'webfetch') text = hostOf(a.url) && `看 ${hostOf(a.url)}`
  else if (t === 'agent' || t === 'task') { const job = [s(a.subagent_type), s(a.description)].filter(Boolean).join('：'); text = job && `派 ${job}` }
  else if (t === 'skill') text = s(a.skill) && `用技能 ${s(a.skill)}`
  else if (t === 'askuserquestion') text = ''   // 問你問題：用她自己「有事問你」的台詞
  else if (t.startsWith('mcp__')) text = tool.split('__').slice(1).join(': ')
  else text = tool
  text = text.replace(/\s+/g, ' ').trim()
  return text.length > DETAIL_MAX ? text.slice(0, DETAIL_MAX - 1) + '…' : text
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

  on('session.start', async ($, e, next) => {
    mainBusy = false; subagents.clear()
    void ensurePet($).catch(() => {})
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
    tools = 0
    mainBusy = true
    await setState($, { pose: 'listening', event: 'UserPromptSubmit', tool: '', ts: now() })
    return next(e)
  })

  on('tool.call', async ($, e, next) => {
    const detail = async (): Promise<Partial<State>> => {
      if (!(await detailEnabled($))) return {}
      try { const d = detailOf(e.tool, e as unknown as Record<string, unknown>); return d ? { detail: d } : {} } catch { return {} }
    }
    // 子代理自己的工具呼叫：主對話還在等它，她繼續派任務，不跟著它的每一步換成看書、工作（換來換去會閃），
    // 也不算進「一輪用了多少次工具」。子代理在背景跑時主對話的 Agent 呼叫馬上就返回，靠這裡把派任務續上（2026-11-24）
    if (e.agentId) {
      subagents.set(String(e.agentId), now())
      if (!mainBusy && !isBookkeeping(e.tool)) await setState($, { pose: 'delegating', event: 'PreToolUse', tool: e.tool, ts: now() }, detail)
      return next(e)
    }
    if (isBookkeeping(e.tool)) return next(e)   // 記帳類工具：她照舊做手上的事
    tools += 1
    if (e.tool.toLowerCase() === 'askuserquestion') await notify($, 'waiting')
    await setState($, { pose: poseForTool(e.tool), event: 'PreToolUse', tool: e.tool, ts: now() }, detail)
    const r = await next(e)
    const failed = 'deny' in r && r.deny !== undefined ? true : r.isError === true
    await setState($, { pose: failed ? 'oops' : 'thinking', event: 'PostToolUse', tool: e.tool, ts: now() })
    return r
  })

  on('turn.complete', async ($, e, next) => {
    if (e.agentId) {   // 子代理做完：不慶祝、不發「完成」通知，主對話接著幹；最後一個做完、主對話也閒著，回待機
      subagents.delete(String(e.agentId))
      if (!mainBusy && liveSubagents() === 0) await setState($, { pose: 'idle', event: 'SubagentsDone', tool: '', ts: now() })
      return next(e)
    }
    const r = await next(e)
    const pose = e.reason === 'answer' ? (tools >= BIG_JOB_TOOLS ? 'proud' : 'happy') : e.reason === 'aborted' ? 'surprised' : 'oops'
    tools = 0
    mainBusy = false
    if (liveSubagents() > 0) {   // 主對話這一輪完了、子代理還在跑：先演完成（after），再重新派任務
      const ts = now()
      await setState($, { pose: 'delegating', event: 'Stop', tool: '', ts, after: pose, afterTs: ts })
    } else await setState($, { pose, event: 'Stop', tool: '', ts: now() })
    if (e.reason === 'answer') await notify($, 'complete')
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
