// Claude 額度條：每個額度視窗一行，顯示已用比例及重置時間。
// 2026-11-07 使用者定：照 Claude 自己的樣子顯示「用了多少」（原來顯示剩餘），條統一用 Claude 橙；資料裡照舊存剩餘比例 left（外掛寫的、錢袋檔位都用它）
;(function (root) {
  const LOW_LEFT = 10   // 剩餘 ≤ 10%（已用 ≥ 90%）算緊張
  // 已用 ≥ 90% 算緊張（low，百分比標紅），其餘 ok；條都是橙色
  const level = used => (used >= 100 - LOW_LEFT ? 'low' : 'ok')
  // 重置時間短寫：24 小時內「3:40」（小時不補零），7 天內「週一」，再遠「10/26」，按本機時區
  const WEEK = '日一二三四五六'
  function shortWhen(sec, nowSec) {
    const d = new Date(sec * 1000), ahead = sec - nowSec
    if (ahead < 86400) return `${d.getHours()}:${String(d.getMinutes()).padStart(2, '0')}`
    if (ahead < 7 * 86400) return `周${WEEK[d.getDay()]}`
    return `${d.getMonth() + 1}/${d.getDate()}`
  }

  const pctOf = left => Math.max(0, Math.min(100, Math.round((+left || 0) * 100)))   // 剩餘百分比
  const usedOf = left => 100 - pctOf(left)
  function barRow(b, label, nowSec) {
    if (b.resetDone || (b.reset && b.reset <= nowSec)) return { kind: 'bar', label, pct: 0, level: 'ok', when: '已重置' }   // 過了重置時間、還沒新資料：算沒用
    const pct = usedOf(b.left)
    return { kind: 'bar', label, pct, level: level(pct), when: b.reset ? shortWhen(b.reset, nowSec) : null }
  }

  const SEG = /^(.+?) (剩餘|已用) (\d+)%(?: · (\S+) 重置)?(.*)$/   // 舊外掛寫「剩餘」，新的寫「已用」
  function fromText(q) {
    let note = null
    const rows = String(q.text).split(/\s*｜\s*/).filter(Boolean).map(seg => {
      const m = SEG.exec(seg)
      if (!m) return { kind: 'text', text: seg, low: !!q.low }
      const [, label, kind, p, when, tail] = m
      const t = tail.trim().replace(/^·\s*/, '')
      if (t) note = t   // 保留文本資料附帶的說明
      const pct = kind === '剩餘' ? 100 - Math.min(100, +p) : Math.min(100, +p)
      return { kind: 'bar', label, pct, level: level(pct), when: when || null }
    })
    return { rows, note }
  }

  function of(q, nowSec) {
    if (!q || !q.text) return null
    const r = Array.isArray(q.bars) && q.bars.length ? { rows: q.bars.map(b => barRow(b, b.label, nowSec)), note: null } : fromText(q)
    if (!r.rows.some(x => x.kind === 'bar')) return null   // 一根條都沒有：整塊照舊按文字樣式畫
    if (q.note) r.note = q.note
    return r
  }

  // 畫進名牌下面的小窗（只在瀏覽器裡用）
  function render(el, result) {
    const div = (cls, text) => { const d = document.createElement('div'); if (cls) d.className = cls; if (text != null) d.textContent = text; return d }
    const span = (cls, text) => { const s = document.createElement('span'); s.className = cls; if (text != null) s.textContent = text; return s }
    const timed = result.rows.some(r => r.when)   // 有一行帶重置時間就每行都留出那一格，幾根條才對得齊
    // 都沒有重置時間時每行只有三格：網格也只給三列，不然下一行的名字會擠到這一行末尾（CSS 預設是四列）
    if (!timed) el.style.gridTemplateColumns = 'auto 1fr auto'
    el.replaceChildren(...result.rows.map(r => {
      if (r.kind === 'text') return div(r.low ? 'low' : '', r.text)
      const row = div('qbar ' + r.level)
      const track = span('qtrack'), fill = document.createElement('i')
      fill.style.width = r.pct + '%'
      track.append(fill)
      row.append(span('ql', r.label), track, span('qp', r.pct + '%'))
      if (timed) row.append(span('qt', r.when || ''))
      return row
    }))
    if (result.note) el.append(div('qnote', result.note))
  }

  // 額度只在 Code 工作階段收到回覆時更新（Chat 裡的對話外掛收不到），所以網頁按當前時間再算一遍：
  // 過了重置時間的視窗算沒用、標「已重置」；用得最多的那個才帶重置時間（同外掛 quotaOf）；
  // 資料超過 STALE_MIN 分鐘沒更新，加一行「多久前的資料」。at 是 claude-quota.json 的修改時間（秒）。
  const STALE_MIN = 20
  const pad = n => String(n).padStart(2, '0')
  function resetText(sec, nowSec) {
    const d = new Date(sec * 1000)
    return sec - nowSec < 86400 ? `${pad(d.getHours())}:${pad(d.getMinutes())}` : `${d.getMonth() + 1}/${d.getDate()}`
  }
  function ageText(at, nowSec) {
    const min = Math.floor((nowSec - at) / 60)
    if (!(at > 0) || min < STALE_MIN) return null
    if (min < 60) return `${min} 分鐘前的資料`
    if (min < 24 * 60) return `${Math.floor(min / 60)} 小時前的資料`
    const d = new Date(at * 1000)
    return `${d.getMonth() + 1}/${d.getDate()} 的資料`
  }
  function fresh(q, nowSec, at) {
    if (!q) return q
    const note = ageText(at, nowSec)
    if (!Array.isArray(q.bars) || !q.bars.length) return note ? { ...q, note } : q
    const bars = q.bars.map(b => (b.reset && b.reset <= nowSec ? { label: b.label, left: 1, resetDone: true } : b))
    const live = bars.filter(b => !b.resetDone)
    const top = live.length ? live.reduce((a, b) => (b.left < a.left ? b : a)) : null
    const text = bars.map(b => {
      if (b.resetDone) return `${b.label} 已重置`
      let piece = `${b.label} 已用 ${usedOf(b.left)}%`
      if (b === top && b.reset) piece += ` · ${resetText(b.reset, nowSec)} 重置`
      return piece
    }).join(' ｜ ')
    const out = { ...q, text, bars, low: !!top && pctOf(top.left) <= LOW_LEFT }
    if (note) out.note = note
    return out
  }

  const api = { level, shortWhen, of, render, fresh, ageText, STALE_MIN }
  root.QuotaBars = api
  if (typeof module !== 'undefined') module.exports = api
})(typeof window !== 'undefined' ? window : globalThis)
