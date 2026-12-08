// 被扔出去碰到 Claude 視窗邊框：這次演不演、演哪一套（只管判斷，播放在 index.html）
//   - 碰撞速度不到 MIN_SPEED 不算一次碰邊（在地上慢慢滑不算）
//   - 第 n 次碰邊的觸發機率 = n × 50% ÷ 7，第 7 次起封頂 50%；觸發後清零，1 分鐘沒碰過邊也清零
//   - 一次甩出最多觸發一次（throwStarted 時重新允許）
//   - 碰頂邊：撞頭；碰左右邊：撞頭、摔倒、搖晃三套各 1/3；碰底邊：6 成摔倒，4 成搖晃 → 趴地
//     （2026-11-06 起不演爬起：坐著、趴著兩種倒法接不上同一套爬起，倒地演完直接站回去接情緒）
//     （撞頭在撞上那一刻換圖，摔倒和搖晃都等停穩後才演）
;(function(root) {
  const MIN_SPEED = 200, RESET_MS = 60000, FULL_AT = 7, MAX_CHANCE = 0.5
  // 每段停留的毫秒數；撞頭那段從停穩時開始算。每段裡還按 character.json 的 frames 順序翻頁（2026-11-06 補幀），
  // 時長要夠翻完：撞頭 550+700、站不穩 450+450、趴地 800、摔倒 300+900 毫秒後停在最後一張
  const STEPS = {
    bonk: [['bonk', 1900]],
    fallen: [['fallen', 1900]],
    stagger: [['stagger', 1300], ['faceplant', 1700]],
  }
  class TumblePolicy {
    constructor(random = Math.random, now = () => Date.now()) {
      this.random = random; this.now = now
      this.hits = 0; this.lastHit = -Infinity; this.fired = false
    }
    throwStarted() { this.fired = false }
    static chance(n) { return Math.min(n, FULL_AT) * MAX_CHANCE / FULL_AT }
    // edge：'top' / 'bottom' / 'left' / 'right'；speed：碰撞時那個方向的速度（畫素/秒）
    // 返回 null 或要演的那一套：'bonk' / 'fallen' / 'stagger'
    hit(edge, speed) {
      if (this.fired || !(speed >= MIN_SPEED) || !edge) return null
      const t = this.now()
      if (t - this.lastHit > RESET_MS) this.hits = 0
      this.lastHit = t; this.hits++
      if (this.random() >= TumblePolicy.chance(this.hits)) return null
      this.hits = 0; this.fired = true
      if (edge === 'top') return 'bonk'
      const r = this.random()
      if (edge === 'bottom') return r < 0.6 ? 'fallen' : 'stagger'
      return r < 1 / 3 ? 'bonk' : r < 2 / 3 ? 'fallen' : 'stagger'
    }
  }
  TumblePolicy.MIN_SPEED = MIN_SPEED; TumblePolicy.RESET_MS = RESET_MS; TumblePolicy.STEPS = STEPS
  root.TumblePolicy = TumblePolicy
  if (typeof module !== 'undefined') module.exports = TumblePolicy
})(typeof window !== 'undefined' ? window : globalThis)
