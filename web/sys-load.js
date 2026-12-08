// 電腦負載：名牌下面一行 CPU / 記憶體（外殼每秒取樣、數字變了才調 setSysLoad，見 app/src/Pet.SysLoad.cs），
// 以及 CPU 持續很忙時讓她偶爾說一聲（HotWatch）。取樣方法照 DeskShardling：CPU 是整機和最忙核心 x 0.75 的較大者、5 秒平均
;(function (root) {
  const HIGH = 90   // 已用 ≥ 90% 算緊張：百分比標紅（同額度條）

  const clampPct = v => (v == null || !isFinite(v) ? null : Math.max(0, Math.min(100, Math.round(+v))))
  // 兩格：CPU、記憶體；沒數字的那格不畫，兩格都沒有返回空陣列
  function rows(cpu, mem) {
    return [['cpu', 'CPU', clampPct(cpu)], ['mem', '記憶體', clampPct(mem)]]
      .filter(([, , pct]) => pct !== null)
      .map(([key, label, pct]) => ({ key, label, pct, level: pct >= HIGH ? 'low' : 'ok' }))
  }
  // 文字樣式：「CPU 42% ｜ 記憶體 71%」
  const text = list => list.map(r => `${r.label} ${r.pct}%`).join(' ｜ ')

  // 畫進名牌下面那一行（只在瀏覽器裡用）。style 跟著額度顯示走：'bars' 短條 / 'text' 文字
  function render(el, list, style) {
    const span = (cls, t) => { const s = document.createElement('span'); s.className = cls; if (t != null) s.textContent = t; return s }
    el.replaceChildren(...list.map(r => {
      const cell = span(`sl ${r.key} ${r.level}`)
      if (style === 'bars') {
        const track = span('sltrack'), fill = document.createElement('i')
        fill.style.width = r.pct + '%'
        track.append(fill)
        cell.append(span('sll', r.label), track, span('slp', r.pct + '%'))
      } else cell.append(span('sll', r.label + ' '), span('slp', r.pct + '%'))
      return cell
    }))
  }

  // CPU 持續很忙：≥ ON% 連續 HOLD 毫秒算「很忙」，降到 OFF% 以下才算過去（中間來回跳不重新計時）；
  // 說過一次後 COOLDOWN 內不再說。外殼只在數字變了才送，所以按時間判斷（due），不按收到幾次
  class HotWatch {
    constructor({ on = 90, off = 80, hold = 10_000, cooldown = 10 * 60_000 } = {}) {
      Object.assign(this, { on, off, hold, cooldown })
      this.since = null; this.firedAt = -Infinity
    }
    update(cpu, now) {
      if (cpu == null || cpu < this.off) this.since = null
      else if (cpu >= this.on && this.since === null) this.since = now
    }
    due(now) { return this.since !== null && now - this.since >= this.hold && now - this.firedAt >= this.cooldown }
    fired(now) { this.firedAt = now }
    reset() { this.since = null }
  }

  const api = { HIGH, rows, text, render, HotWatch }
  root.SysLoad = api
  if (typeof module !== 'undefined') module.exports = api
})(typeof window !== 'undefined' ? window : globalThis)
