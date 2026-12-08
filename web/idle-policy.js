;(function(root) {
  // clawd 之後是動畫小動作的分組（發呆 / 魔法 / 偷吃零食 / Claude 梗 / 才藝 / 玩耍 / 吃喝 / 時令 / 手工 / 走路），
  // 具體動作由網頁按角色的 animations 展開，經 context.extra 傳進來
  const actions = ['hum', 'stretch', 'yawn', 'clawd', 'fidget', 'magic', 'snack', 'claude', 'talent', 'play', 'food', 'season', 'craft', 'walk']
  const intervals = { quiet: 90000, normal: 45000, lively: 20000 }
  const normalize = s => ({ enabled: s?.idleEnabled !== false,
    frequency: Object.hasOwn(intervals, s?.idleFrequency) ? s.idleFrequency : 'normal',
    actions: [...actions] })   // 2026-11-07 起不再讓使用者挑組，所有動作都參與隨機
  const delay = (settings, random = Math.random()) => intervals[settings.frequency] * (.8 + .4 * random)
  function candidates(settings, context) {
    if (!settings.enabled || context.hidden || context.moving || context.working || context.multi || context.farewell || context.clicking) return []
    if (!['idle', 'tired'].includes(context.pose)) return []
    return [...settings.actions.filter(a => context.available.includes(a) && (a !== 'yawn' || context.quiet >= 180000)), ...(context.extra || [])]
  }
  const api = { normalize, delay, candidates }
  root.IdlePolicy = api
  if (typeof module !== 'undefined') module.exports = api
})(typeof window !== 'undefined' ? window : globalThis)
