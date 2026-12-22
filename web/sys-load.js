// 電腦負載：名牌下面兩行，第一行 CPU / 記憶體，第二行系統碟 / 網路（外殼每秒取樣、數字變了才調 setSysLoad，見 app/src/Pet.SysLoad.cs），
// 以及 CPU 持續很忙時讓她偶爾說一聲（HotWatch）。CPU 是整機負載、2 秒平均，跟工作管理員對得上；
// 系統碟是 I/O 使用時間（同工作管理員「磁碟」那欄，不是容量）；網路是實體網卡收 / 送速度加總，只顯示數字不畫條（2026-12-09）
;(function (root) {
  const HIGH = 90   // 已用 ≥ 90% 算緊張：百分比標紅（同額度條）

  const clampPct = v => (v == null || !isFinite(v) ? null : Math.max(0, Math.min(100, Math.round(+v))))
  const pctRow = (key, label, v) => {
    const pct = clampPct(v)
    return pct === null ? null : { key, label, pct, level: pct >= HIGH ? 'low' : 'ok' }
  }
  // 三格百分比：CPU、記憶體（標 RAM）、系統碟（標 Disk，同工作管理員英文版的叫法）；標籤用英文短寫省寬度（2026-12-09）；沒數字的那格不畫，都沒有返回空陣列
  const rows = (cpu, mem, disk) => [pctRow('cpu', 'CPU', cpu), pctRow('mem', 'RAM', mem), pctRow('disk', 'Disk', disk)].filter(Boolean)

  // 速度短寫（輸入 KB/s）：不到 1000 寫整數 KB，再上去 MB（10 以下一位小數），再上去 GB；不寫「/s」，省底欄寬度（2026-12-09）
  function speed(kb) {
    kb = Math.max(0, +kb || 0)
    if (kb < 1000) return `${Math.round(kb)}KB`
    const mb = kb / 1024
    if (mb < 10) return `${mb.toFixed(1)}MB`
    if (mb < 1000) return `${Math.round(mb)}MB`
    return `${(mb / 1024).toFixed(1)}GB`
  }
  const netRow = (down, up) => (down == null || up == null || !isFinite(down) || !isFinite(up) ? null
    : { key: 'net', label: 'Net', down: speed(down), up: speed(up) })

  // 兩行：[CPU, 記憶體]、[系統碟, 網路]；空的行拿掉
  const lines = (cpu, mem, disk, down, up) =>
    [rows(cpu, mem), [pctRow('disk', 'Disk', disk), netRow(down, up)].filter(Boolean)].filter(l => l.length)

  // 畫進名牌下面（只在瀏覽器裡用）：每行一個 .slline，百分比畫短條，網路只寫數字。
  // 每秒都會來：格子沒增減時只改變了的字、條長和顏色，不重建元素。返回 true = 重建過（格子變了）
  const shapeOf = lineList => lineList.map(l => l.map(r => r.key).join()).join('/')
  function update(el, lineList) {
    const text = (n, t) => { if (n.textContent !== t) n.textContent = t }
    const cells = el.querySelectorAll('.sl')
    lineList.flat().forEach((r, i) => {
      const c = cells[i]
      if (r.key === 'net') { text(c.children[1], '↓' + r.down); text(c.children[2], '↑' + r.up); return }
      const cls = `sl ${r.key} ${r.level}`, fill = c.children[1].firstChild, width = r.pct + '%'
      if (c.className !== cls) c.className = cls
      if (fill.style.width !== width) fill.style.width = width
      text(c.children[2], width)
    })
  }
  function render(el, lineList) {
    const shape = shapeOf(lineList)
    if (el.dataset.shape === shape) { update(el, lineList); return false }
    el.dataset.shape = shape
    const span = (cls, t) => { const s = document.createElement('span'); s.className = cls; if (t != null) s.textContent = t; return s }
    const cell = r => {
      if (r.key === 'net') {
        const c = span('sl net')
        c.append(span('sll', r.label), span('sld', '↓' + r.down), span('slu', '↑' + r.up))
        return c
      }
      const c = span(`sl ${r.key} ${r.level}`)
      const track = span('sltrack'), fill = document.createElement('i')
      fill.style.width = r.pct + '%'
      track.append(fill)
      c.append(span('sll', r.label), track, span('slp', r.pct + '%'))
      return c
    }
    el.replaceChildren(...lineList.map(l => { const d = document.createElement('div'); d.className = 'slline'; d.append(...l.map(cell)); return d }))
    return true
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

  const api = { HIGH, rows, lines, speed, render, HotWatch }
  root.SysLoad = api
  if (typeof module !== 'undefined') module.exports = api
})(typeof window !== 'undefined' ? window : globalThis)
