// 動畫動作（claude-pet 動作包，2026-11-27 起只有 .webm 影片；精靈圖播放器另用頁面裡畫的小圖測）：播放、對齊、睡覺來回播、再見的幀段；有動畫的姿態沒有靜態圖，省電 / 減少動畫照樣播，讀不到改播待機動畫。
// Requires Playwright (NODE_PATH may point to the bundled runtime's node_modules).
const { chromium } = require('playwright')
const fs = require('fs')
const path = require('path')
const { pathToFileURL } = require('url')
const assert = require('assert/strict')
const root = path.resolve(__dirname, '..')
const dir = path.join(root, 'characters/claude')
const url = f => pathToFileURL(f).href

// 和 Store.Manifest 同一套規則：檔名去掉 -2、-3 是姿態名；anim\ 裡是精靈圖
function manifest() {
  const info = JSON.parse(fs.readFileSync(path.join(dir, 'character.json'), 'utf8').replace(/^﻿/, ''))
  info.poses = {}
  for (const f of fs.readdirSync(dir).filter(f => /\.(webp|png)$/i.test(f)).sort()) {
    const stem = f.replace(/\.[^.]+$/, '')
    if (['portrait', 'portrait-card', 'avatar'].includes(stem)) continue
    if (stem === 'idle-blink') { info.blink = url(path.join(dir, f)); continue }
    if (stem === 'idle') info.blinkBase = url(path.join(dir, f))
    ;(info.poses[stem.split('-')[0]] ||= []).push(url(path.join(dir, f)))
  }
  info.sheets = {}
  for (const f of fs.readdirSync(path.join(dir, 'anim')).filter(f => f.endsWith('.webp')))
    info.sheets[f.replace(/\.webp$/, '')] = url(path.join(dir, 'anim', f))
  info.videos = {}   // 2026-11-27 起 Claude 角色的動畫只有影片（精靈圖全刪了）
  for (const f of fs.readdirSync(path.join(dir, 'anim')).filter(f => f.endsWith('.webm')))
    info.videos[f.replace(/\.webm$/, '')] = url(path.join(dir, 'anim', f))
  return { characters: { claude: info } }
}

;(async () => {
  const m = manifest()
  // 配置裡引用的動畫都在 anim\ 裡；2026-11-27 起只有影片，精靈圖全刪了（存檔在本機，git 歷史裡也有）
  for (const [p, a] of Object.entries(m.characters.claude.animations))
    for (const n of a.sheets) assert.ok(m.characters.claude.videos[n], `${p} 用的 ${n}.webm 不在 anim 裡`)
  assert.deepEqual(Object.keys(m.characters.claude.sheets), [], 'anim 裡不該再有精靈圖（2026-11-27 使用者定：只用影片）')
  // 被動畫替換的姿態（2026-11-18 起連待機也算）一律不留靜態立繪
  const replaced = ['idle', 'thinking', 'writing', 'running', 'compact', 'sleeping', 'happy', 'surprised', 'pat', 'bye', 'hum', 'stretch', 'yawn', 'sorry', 'tired', 'clawd',
    'fest_spring', 'fest_lantern', 'fest_dragonboat', 'fest_midautumn', 'fest_halloween', 'fest_christmas']
  for (const p of replaced) assert.ok(m.characters.claude.animations[p], `${p} 要有動畫`)
  // 2026-11-18 使用者定：有動畫的姿態，靜態立繪全部移出專案（待機 idle.webp、眨眼幀也不留，程式看待機動畫識別角色）
  assert.ok(!m.characters.claude.blink, '眨眼幀 idle-blink 應已移出')
  for (const p of Object.keys(m.characters.claude.animations)) assert.ok(!m.characters.claude.poses[p], `${p} 已經有動畫，舊靜態立繪應已移出`)
  for (const f of ['avatar.webp', 'portrait.webp', 'portrait-card.webp']) assert.ok(!fs.existsSync(path.join(dir, f)), `${f} 沒用到，應已移出`)
  // 幀數不滿 120 的兩張，配置裡要把結束幀寫對
  assert.equal(m.characters.claude.animations.qingtuan.to, 93); assert.equal(m.characters.claude.animations.fest_newyear.to, 118)   // 元旦裡有吃糖葫蘆（2026-11-10 起）

  const browser = await chromium.launch({ channel: 'msedge', headless: true })
  try {
    const page = await browser.newPage({ viewport: { width: 580, height: 640 } })
    const errors = []
    page.on('pageerror', e => errors.push(e.message))
    await page.addInitScript(() => { window.messages = []; window.chrome = { webview: { postMessage: msg => window.messages.push(msg) } } })
    await page.goto(url(path.join(root, 'web/index.html')))
    await page.evaluate(m => { init(m); setBehavior({ idleEnabled: false }) }, m)
    const state = () => page.evaluate(() => ({ pose, url: sheet?.url ? decodeURIComponent(sheet.url).split('/').pop() : null, frame: sheet?.frame ?? null,
      holding: !!sheet?.holding, on: document.documentElement.classList.contains('sheet-on'), front: !!sheetFront?.classList.contains('on'),
      bodyClass: $('body').className, fx: $('fx').innerHTML.length }))
    const waitSheet = () => page.waitForFunction(() => sheet?.img && document.documentElement.classList.contains('sheet-on'))

    await page.waitForFunction(() => charId === 'claude' && !characterTarget && sheet?.img)
    await page.evaluate(() => { setPageHidden(true); setPose('searching', true) })
    await page.waitForFunction(() => pose === 'searching' && sheet?.img && sheet.to === 67)
    assert.deepEqual(await page.evaluate(() => {
      const frames = [sheet.frame]
      sheet.frame = 66
      sheetStep(sheet); frames.push(sheet.frame)
      sheetStep(sheet); frames.push(sheet.frame)
      show('thinking', true); frames.push(sheet.frame, sheet.to)
      return frames
    }), [0, 67, 42, 68, 96], 'searching must play the opening, repeat the scan and leave through the close')
    await page.evaluate(() => setPose('busy', true))
    await page.waitForFunction(() => pose === 'busy' && sheet?.img && sheet.to === 81)
    assert.deepEqual(await page.evaluate(() => {
      const frames = [sheet.frame, sheet.fps]
      sheet.frame = 80
      sheetStep(sheet); frames.push(sheet.frame)
      sheetStep(sheet); frames.push(sheet.frame)
      sheet.frame = 60
      show('thinking', true); frames.push(sheet.frame, sheet.to, sheet.cycle)
      return frames
    }), [16, 15, 81, 51, 60, 96, null], 'busy must keep turning (cycle 51-81, never standing still) and, when leaving, play on into the standing end')
    await page.evaluate(() => { setPose('idle', true); setPose('busy', true) })
    await page.waitForFunction(() => pose === 'busy' && sheet?.img && sheet.to === 81)   // 精靈圖讀好之後才知道她看哪邊
    assert.deepEqual(await page.evaluate(() => { sheet.frame = 30; demoFocus()
      const r = [demo?.cards.length, demo?.cards.filter(c => c.el.classList.contains('focus')).map(c => c.side).join()]
      setPose('idle', true); r.push(demo); return r }), [2, 'left', null], 'busy from the menu must show two demo cards that light up with her gaze and go away afterwards')
    await page.evaluate(() => { setPose('idle', true); setPose('swamped', true) })
    await page.waitForFunction(() => pose === 'swamped' && sheet?.img && sheet.to === 110)
    assert.equal(await page.evaluate(() => demo?.cards.length), 4, 'swamped from the menu must show four demo cards (three or more sessions)')
    assert.deepEqual(await page.evaluate(() => {
      const r = [sheet.fps, sheet.frame, sheet.cycle.join()]
      sheet.frame = 109; sheetStep(sheet); r.push(sheet.frame); sheetStep(sheet); r.push(sheet.frame)
      sheet.frame = 80; show('thinking', true); r.push(sheet.frame, sheet.to)
      return r }), [24, 0, '73,110', 110, 73, 80, 163], 'swamped must drop the books in, loop the sway 73-110 at 24 fps, and stop before the books fade so it can crossfade out')
    // 道歉（2026-11-25 自制）：鞠躬後在 44-77 保持迴圈；離開時從當前幀接著播完直起身、撓頭、站好（第 162 幀）
    await page.evaluate(() => { setPose('idle', true); setPose('sorry', true) })
    await page.waitForFunction(() => pose === 'sorry' && sheet?.img && sheet.to === 77)
    assert.deepEqual(await page.evaluate(() => {
      const r = [sheet.fps, sheet.frame, sheet.cycle.join()]
      sheet.frame = 77; sheetStep(sheet); r.push(sheet.frame)
      sheet.frame = 60; show('thinking', true); r.push(pose, sheet.frame, sheet.to)
      cancelExit(); return r }), [24, 0, '44,77', 44, 'sorry', 60, 162], 'sorry must bow, hold the bow 44-77 at 24 fps, and on leaving play on through the head scratch to frame 162')
    // 累了（2026-12-21 使用者定）：5 小時 / 本週剩 ≤15% 時第一次一定演，之後每次 1/20；回到 15% 以上重新算；平時是普通一員，也不是待機姿態
    assert.deepEqual(await page.evaluate(() => {
      const saved = quota[charId], seenTier = quotaTierSeen, rand = Math.random, r = [], low = { low: true, bars: [{ label: '5小時', left: .5 }, { label: '本週', left: .12 }] }
      delete tiredShown[charId]; quota[charId] = low
      r.push(restPose(), idleAnimations().includes('tired'))
      Math.random = () => .99; const first = ['hum', 'tired']; r.push(tiredFirst(first), first.join())
      tiredShown[charId] = true
      Math.random = () => .04; r.push(tiredFirst(['hum', 'tired']))
      Math.random = () => .06; r.push(tiredFirst(['hum', 'tired']))
      quotaRaw[charId] = { low: false, bars: [{ label: '5小時', left: .4 }, { label: '花費', left: .05 }] }; applyQuota(charId); r.push(!!tiredShown[charId])
      Math.random = () => .01; const normal = ['hum', 'tired']; r.push(tiredFirst(normal), normal.join())
      Math.random = rand; quota[charId] = saved; delete quotaRaw[charId]; quotaTierSeen = seenTier
      return r }), ['idle', true, true, 'hum', true, false, false, false, 'hum,tired'], 'tired: always on the first drop to 15%, then one in twenty, re-armed above 15%, an ordinary pick otherwise')
    assert.equal(await page.evaluate(() => transientMs('tired') >= 6000 && anim('tired').frames), 100, 'tired plays its 100 frames (15 fps) once')
    await page.evaluate(() => setPose('delegating', true))
    await page.waitForFunction(() => pose === 'delegating' && sheet?.img && sheet.to === 187)
    assert.deepEqual(await page.evaluate(() => {
      const frames = [sheet.frame, sheet.fps]
      sheet.frame = 186
      sheetStep(sheet); frames.push(sheet.frame)
      sheetStep(sheet); frames.push(sheet.frame)
      sheet.frame = 100
      show('thinking', true); frames.push(sheet.frame, sheet.to, sheet.cycle, sheet.fps)
      cancelExit()
      return frames
    }), [0, 24, 187, 58, 179, 239, null, 24], 'delegating (24 fps, 240 frames since 2026-11-26) must summon the helpers, loop 58-187, and on leaving jump to the closest frame near the loop end (exit.jump) and play the close to 239')
    assert.deepEqual(await page.evaluate(() => {
      cancelExit(); exitedFrom = null; clearTimeout(pending); setPose('idle', true); holdUntil = 0; shownAt = 0
      show('delegating', true)
      const r = [pose, holdUntil - Date.now() > 7000]
      show('thinking', true); r.push(pose, !!exiting)
      show('asking', true); r.push(!!exiting && exiting.pose === 'delegating')
      cancelExit(); clearTimeout(pending); holdUntil = 0
      return r
    }), ['delegating', true, 'delegating', false, true], 'delegating from Claude holds through its first loop (other states wait), but asking cuts in at once through the closing segment')
    assert.deepEqual(await page.evaluate(() => {
      showNow('delegating')
      const r = [playThrough('delegating'), sheet.cycle, sheet.to, menuThrough, holdUntil]
      show('thinking', true); r.push(pose, !!exiting)
      return r
    }), [true, null, 239, 'delegating', 0, 'thinking', false], 'delegating from the menu plays the whole clip once, and a Claude state meanwhile switches straight over without the close')
    await page.evaluate(() => setPose('asking', true))
    await page.waitForFunction(() => pose === 'asking' && sheet?.img && sheet.to === 59)
    assert.deepEqual(await page.evaluate(() => {
      const frames = [sheet.frame, sheet.fps]
      sheet.frame = 58
      sheetStep(sheet); frames.push(sheet.frame)
      sheetStep(sheet); frames.push(sheet.frame)
      sheet.frame = 50
      show('thinking', true); frames.push(sheet.frame, sheet.to, sheet.cycle)
      sheetStep(sheet); frames.push(sheet.frame)
      return frames
    }), [0, 15, 59, 40, 50, 119, null, 51], 'asking (15 fps, 120 frames since 2026-11-25) must raise the hand, loop the wave 40-59, and on leaving play on from the current frame to the end')
    // 影片（2026-11-25 起，2026-11-27 起只有影片）：幀號規則不變——播到迴圈段末尾跳回開頭，離開時接著播到收尾最後一幀
    {
      await page.evaluate(() => { setPageHidden(false); setPose('idle', true); setPose('asking', true) })
      await page.waitForFunction(() => pose === 'asking' && sheet?.video && sheet.img && sheetFront === sheet.canvas, null, { timeout: 10000 })
      const loop = await page.evaluate(() => new Promise(done => {
        const seen = { max: 0, wrapped: false, last: 0 }, t0 = performance.now()
        const tick = () => {
          const f = sheet.frame
          seen.max = Math.max(seen.max, f); if (seen.last >= 57 && f <= 42) seen.wrapped = true; seen.last = f
          if (seen.wrapped || performance.now() - t0 > 9000) return done(seen)
          requestAnimationFrame(tick)
        }
        tick()
      }))
      assert.ok(loop.wrapped && loop.max <= 60, `asking video must loop 40-59 (${JSON.stringify(loop)})`)
      // 播到一半出錯（Linux 上見過）：重讀這段影片接著播，不退回精靈圖（2026-11-26）
      await page.evaluate(() => { window.__before = sheet; sheet.canvas.dispatchEvent(new Event('error')) })
      await page.waitForFunction(() => sheet && sheet !== window.__before, null, { timeout: 3000 })   // 等 0.4 秒再重讀
      assert.deepEqual(await page.evaluate(() => [!!sheet?.video, sheet?.tries, pose]),
        [true, 1, 'asking'], 'a video error re-reads the clip and keeps playing it, without falling back to the sprite sheet')
      await page.waitForFunction(() => sheet?.video && sheet.img && sheetFront === sheet.canvas, null, { timeout: 10000 })
      await page.evaluate(() => show('thinking', true))
      await page.waitForFunction(() => sheet?.video && sheet.frame === 119 && sheet.canvas.paused, null, { timeout: 9000 })
      await page.evaluate(() => { cancelExit(); setPose('idle', true) })
    }
    await page.evaluate(() => { setPageHidden(false); setPose('idle', true) })
    await page.evaluate(() => { pose = null; setPose('idle', true) }); await waitSheet()
    let s = await state()
    assert.equal(s.url, '待机呼吸休闲.webm'); assert.ok(s.on && s.front); assert.equal(s.bodyClass, '')
    assert.deepEqual(await page.evaluate(() => [sheet.video, sheet.img.tagName, sheet.img.videoWidth]), [true, 'VIDEO', 640], 'idle plays the 640×360 video (sprite sheets were removed, 2026-11-27)')
    await page.waitForFunction(() => !$('fx').querySelector('svg') && fxFps === 0 && !fxClock && !fxRaf, null, { timeout: 4000 })

    // 換姿勢後 0.22 秒程式會補畫一次特效層（待機沒有特效 = 清空）。塞測試用的 SVG 之前先等它畫完，
    // 不然補畫會把 SVG 清掉，幀率掉回 0（Windows 上時好時壞，失敗位置在兩處之間跳，2026-11-25）；順帶清掉閒置降幀
    await page.waitForTimeout(300)
    await page.evaluate(() => { noteRest(pose); $('fx').innerHTML = '<svg xmlns="http://www.w3.org/2000/svg"><circle r="4"/></svg>' })
    await page.waitForFunction(() => fxFps === 60)
    await page.evaluate(() => setPageHidden(true))
    assert.equal(await page.evaluate(() => fxFps), 0, 'hidden effects should pause')
    await page.evaluate(() => setPageHidden(false))
    await page.waitForFunction(() => fxFps === 60)
    await page.evaluate(() => { $('fx').innerHTML = '' })
    await page.waitForFunction(() => fxFps === 0 && !fxClock && !fxRaf)

    // 對齊：精靈圖裡的腳底（第 321 行）落在人物框底邊，中線（第 325 列）落在人物框中間，人物高和靜態立繪一樣
    const place = await page.evaluate(() => {
      const b = $('body'), cv = sheetFront, S = parseFloat(cv.style.height) / 360
      return { feet: parseFloat(cv.style.top) + 321 * S, center: parseFloat(cv.style.left) + 325 * S, charH: 281 * S, bodyH: b.offsetHeight, bodyW: b.offsetWidth }
    })
    assert.ok(Math.abs(place.feet - place.bodyH) < 1, 'feet not on the bottom edge')
    assert.ok(Math.abs(place.center - place.bodyW / 2) < 1, 'not centred')
    assert.ok(Math.abs(place.charH - place.bodyH * 638 / 640) < 1, 'height differs from the still sprite')

    // 精靈圖播放器本身（時鐘、補幀、縮放、背景暫停）：別的角色還能用精靈圖，Claude 2026-11-27 起只有影片，
    // 所以在頁面裡畫一張 8 列 × 15 行、每幀 64×36 的小圖來測
    await page.evaluate(() => {
      const cv = document.createElement('canvas'); cv.width = 8 * 64; cv.height = 15 * 36
      const g = cv.getContext('2d'); g.fillStyle = '#e8a33d'; g.fillRect(0, 0, cv.width, cv.height)
      char().sheets = { ...char().sheets, '測試精靈圖': cv.toDataURL('image/png') }
      char().animations.__sprite = { sheets: ['測試精靈圖'], loop: true }
      playSheet(anim('__sprite'), null)
    })
    await page.waitForFunction(() => sheet?.img && !sheet.video && sheetFront === sheet.canvas && sheet.timer !== null)
    const steadyLayoutReads = await page.evaluate(() => {
      const place = sheetPlace
      let calls = 0
      sheetPlace = (...args) => { calls++; return place(...args) }
      try {
        for (let i = 0; i < 3; i++) sheetTick()
        return calls
      } finally { sheetPlace = place }
    })
    assert.equal(steadyLayoutReads, 0, 'steady sprite frames recomputed canvas geometry')

    const delayedTick = await page.evaluate(() => {
      const s = sheet
      stopSheetClock(s)
      s.frame = s.from
      const realTimeout = window.setTimeout
      let now = 0, tick
      Object.defineProperty(performance, 'now', { configurable: true, value: () => now })
      window.setTimeout = callback => { tick = callback; return -1 }
      try {
        startSheetClock(s, sheetTick)
        now = 220
        tick()
        const afterDelay = s.frame - s.from
        now = 2000
        tick()
        return [afterDelay, s.frame - s.from - afterDelay]
      } finally {
        window.setTimeout = realTimeout
        delete performance.now
        stopSheetClock(s)
        updateAnimationTimers()
      }
    })
    assert.deepEqual(delayedTick, [2, 3], 'late ticks should recover cadence with bounded catch-up')
    const normalWidth = await page.evaluate(() => {
      $('body').style.height = '85%'
      return sheetFront.width
    })
    await page.waitForFunction(width => sheetFront.width > width && sheet?.img?.width === 512, normalWidth)
    await page.evaluate(() => { $('body').style.height = '' })
    await page.waitForFunction(width => sheetFront.width === width, normalWidth)

    const pausedFrame = await page.evaluate(() => {
      setAura(true)
      setPageHidden(true)
      return sheet.frame
    })
    await page.waitForTimeout(250)
    assert.ok(await page.evaluate(frame => sheet.frame === frame && sheet.timer === null && auraTimer === null, pausedFrame),
      'hidden animation or aura kept running')
    assert.equal(await page.evaluate(() => { setPageHidden(false); return sheet.frame }), pausedFrame, 'resume skipped the paused frame')
    await page.waitForFunction(frame => sheet.frame !== frame, pausedFrame)

    await page.evaluate(() => {
      setPageHidden(true)
      playSheet({ ...anim('__sprite'), to: 2, loop: false }, null)
    })
    await waitSheet()
    assert.ok(await page.evaluate(() => sheet.frame === 0 && sheet.timer === null && auraTimer === null),
      'a sheet loaded while hidden started a timer')
    await page.evaluate(() => setPageHidden(false))
    await page.waitForFunction(() => sheet.frame === 2)
    const held = await page.evaluate(() => ({ spriteStopped: sheet.timer === null, auraRunning: auraTimer !== null, aura: $('aura').style.transform }))
    assert.ok(held.spriteStopped && held.auraRunning, 'the final sprite frame did not hand over to the aura timer')
    await page.waitForFunction(aura => $('aura').style.transform !== aura, held.aura)
    assert.equal(await page.evaluate(() => sheet.frame), 2, 'a completed sheet advanced past the final frame')
    await page.evaluate(() => setAura(false))
    assert.ok(await page.evaluate(() => sheet.timer === null && auraTimer === null), 'hidden aura kept a timer')
    await page.evaluate(() => setAura(true))

    // 動畫姿態不畫我們的特效；臨時狀態停滿整段
    await page.evaluate(() => show('hum', true)); await waitSheet()
    s = await state(); assert.equal(s.url, '悠闲哼歌.webm'); assert.equal(s.fx, 0)
    assert.ok(await page.evaluate(() => transientMs('hum') >= 10000 && transientMs('pat') >= 10000))
    // 不耐煩 2026-11-06 換回 CrossPet 的靜態圖（和鼓臉、紅溫、賭氣一串）；傲嬌生氣的動畫改成點選反應 pout
    assert.ok(await page.evaluate(() => !anim('annoyed') && framesFor('annoyed')[0]?.includes('annoyed') && transientMs('annoyed') === 4500))
    assert.ok(await page.evaluate(() => transientMs('pout') >= 10000))
    await page.evaluate(() => clearTimeout(revertTimer))   // 下面逐個切姿態，別讓哼歌的計時中途把她切回待機
    const pats = new Set()
    for (let i = 0; i < 12; i++) { await page.evaluate(() => { pose = null; setPose('pat', true) }); await waitSheet(); pats.add((await state()).url) }
    assert.ok(pats.size >= 2 && [...pats].every(u => u.startsWith('点击回应-')), 'pat should pick among click reactions')
    // 點選池：摸頭 4 段 + 傲嬌生氣 1 段，每段機會一樣
    const clickPicks = await page.evaluate(() => { const n = { pat: 0, pout: 0 }; for (let i = 0; i < 2000; i++) n[pickClickPose()]++; return n })
    assert.ok(clickPicks.pout > 300 && clickPicks.pout < 520 && clickPicks.pat > 1480, `click pool ${JSON.stringify(clickPicks)}`)
    // 每點一下都從頭重播（照 dsh-pet）：演到一半再點，換一段（或同一段）從第一幀開始，台詞也重來
    // 撞邊、落地用同一條曲線，深度按速度：慢的壓到 0.8，1500 畫素/秒以上壓到 0.55（預設彈性 0.12）
    assert.deepEqual(await page.evaluate(() => [200, 900, 1500, 3000].map(v => +landingSquash(v).toFixed(3))), [.8, .775, .55, .55], 'landing squash depth follows dsh-pet')
    // 點她、右鍵選單換動作：馬上換，不等忙碌把這一圈和收尾演完；Claude 那邊的變化照舊演完收尾
    assert.deepEqual(await page.evaluate(() => {
      setPose('idle', true); setPose('busy', true); sheet.frame = 60
      showNow('happy'); const r = [pose, !!exiting]
      setPose('idle', true); return r }), ['happy', false], 'a click or menu pick must switch right away instead of playing the busy loop out')
    // 點選 Q 彈照 dsh-pet 的 squashScale：從 1 壓到 0.55，再回彈（過沖約 4%）回到 1
    assert.deepEqual(await page.evaluate(() => [0, .45, .8, 1].map(u => +squashScale(u).toFixed(3))), [1, .55, 1.043, 1], 'click squash follows the dsh-pet curve')
    await page.evaluate(() => { clickBounce = false; pose = null; setPose('idle', true); performClick('pat') }); await waitSheet()
    await page.waitForTimeout(1500)
    const before = await page.evaluate(() => ({ frame: sheet.frame, pose }))
    assert.ok(['pat', 'pout'].includes(before.pose) && before.frame > 10, `click reaction playing ${JSON.stringify(before)}`)
    await page.evaluate(() => performClick('pat')); await waitSheet()
    const after = await page.evaluate(() => ({ frame: sheet.frame, pose, said: (clipLines() || linesOf(pose) || []).includes($('bubble').textContent) }))
    assert.ok(after.frame < 6, `click restarted from frame ${after.frame}`)
    assert.ok(after.said, 'restart said a line of the new reaction')
    // 每段點選動畫說它自己的台詞（clipLines），四段摸頭動作不再共用一套摸頭台詞
    const clipSaid = {}
    for (let i = 0; i < 40 && Object.keys(clipSaid).length < 4; i++) {
      const r = await page.evaluate(() => { pose = null; show('pat', true); const n = decodeURIComponent(sheet.url.split('/').pop()).replace('.webm', ''); return [n, $('bubble').textContent] })
      clipSaid[r[0]] = r[1]
    }
    const clipInfo = JSON.parse(fs.readFileSync(path.join(root, 'characters/claude/character.json'), 'utf8')).clipLines
    assert.equal(Object.keys(clipSaid).length, 4, `saw clips ${Object.keys(clipSaid)}`)
    for (const [n, line] of Object.entries(clipSaid)) assert.ok(clipInfo[n]?.includes(line), `${n} said "${line}", not its own line`)
    assert.ok(await page.evaluate(() => { pose = null; show('pout', true); return linesOf('pout').includes($('bubble').textContent) }), 'pout keeps its own lines')
    await page.evaluate(() => { clearTimeout(revertTimer); setPose('idle', true) })

    // 再見從揮手那段開始
    await page.evaluate(() => { pose = null; setPose('bye', true) }); await waitSheet()
    assert.ok((await state()).frame >= 40)
    // 從選單退出時正睡著 / 正在醒：不等收尾，馬上揮手（原來演完收尾再換 bye 會被 farewellLine 擋掉，一下都不揮）
    for (const waking of [false, true]) {
      await page.evaluate(() => { clearTimeout(revertTimer); pose = null; setPose('sleeping', true) }); await waitSheet()
      if (waking) { await page.evaluate(() => performClick('pat')); assert.ok(await page.evaluate(() => !!exiting), 'click on sleeping should start waking') }
      const bye = await page.evaluate(() => { farewell(null, 600000); const r = { pose, exiting: !!exiting }; farewellLine = null; say(''); return r })
      assert.deepEqual(bye, { pose: 'bye', exiting: false }, `farewell while ${waking ? 'waking' : 'asleep'}`)
      await page.evaluate(() => { clearTimeout(revertTimer); $('body').className = ''; pose = null; setPose('idle', true) })
    }

    // 睡覺：入睡後一直睡著，不會醒過來。精靈圖時代在 28～76 幀來回播；影片把倒放那段編了進去，
    // 幀號按 character.json 的 animations.sleeping.video：28～123 往前迴圈，醒過來從 124 起（精靈圖的第 77 幀）
    await page.evaluate(() => { pose = null; setPose('sleeping', true) }); await waitSheet()
    await page.waitForTimeout(7500)
    s = await state(); assert.ok(!s.holding && s.frame >= 28 && s.frame <= 123, `sleeping frame ${s.frame}`)

    // 睡著時點她：先演醒過來（影片第 124 幀往後），演完才回待機，中間不露靜態圖；醒的時候再點不重來
    const wake = await page.evaluate(async () => {
      messages.length = 0; performClick('pat'); performClick('pat')
      const seen = { minFrame: 999, gaps: 0, poseDuring: pose, bubble: $('bubble').textContent }
      for (const t0 = performance.now(); pose === 'sleeping' && performance.now() - t0 < 6000;) {
        await new Promise(r => requestAnimationFrame(r))
        if (pose === 'sleeping' && sheet?.img) seen.minFrame = Math.min(seen.minFrame, sheet.frame)
        if (!document.documentElement.classList.contains('sheet-on')) seen.gaps++
      }
      return { ...seen, pose, bubbleAfter: $('bubble').textContent }
    })
    assert.equal(wake.poseDuring, 'sleeping'); assert.ok(wake.minFrame >= 124, `wake started at ${wake.minFrame}`)
    assert.equal(wake.gaps, 0); assert.equal(wake.pose, 'idle'); assert.equal(wake.bubble, '唔…你回來啦'); assert.equal(wake.bubbleAfter, '唔…你回來啦')
    // 點醒時醒來那段放 2 倍（2026-11-27 使用者定）：原速 43 幀 / 12fps ≈ 3.6 秒，2 倍約 1.8 秒
    await page.evaluate(() => { clearTimeout(revertTimer); pose = null; setPose('sleeping', true) }); await waitSheet()
    const quickWake = await page.evaluate(async () => {
      performClick('pat'); const t0 = performance.now(), rate = sheet?.rate
      while (pose === 'sleeping' && performance.now() - t0 < 6000) await new Promise(r => requestAnimationFrame(r))
      return { rate, ms: performance.now() - t0 }
    })
    assert.equal(quickWake.rate, 2); assert.ok(quickWake.ms < 2800, `click-wake took ${Math.round(quickWake.ms)} ms`)
    // 睡著時 Claude 開始工作：也先醒過來再去工作
    await page.evaluate(() => { clearTimeout(revertTimer); pose = null; setPose('sleeping', true) }); await waitSheet()
    await page.evaluate(() => show('thinking', true))
    assert.equal((await state()).pose, 'sleeping')
    await page.waitForFunction(() => pose === 'thinking', null, { timeout: 6000 })

    // 深睡 / 打盹（2026-12-21）：鍵鼠和 Claude 都 10 分鐘沒動靜才深睡，鍵鼠一動就醒；人在只是 Claude 沒動靜，抽到打盹，到時間自己醒
    const sleepKinds = await page.evaluate(async () => {
      const r = {}, ago = m => Date.now() - m * 60000, rnd = Math.random, wasEnabled = idleSettings.enabled
      idleSettings.enabled = true
      const tick = () => { clearTimeout(revertTimer); cancelExit(); pose = null; setPose('idle', true); idleTick(); return { pose, kind: sleepKind } }
      lastActive = ago(11); lastPresence = ago(11); r.away = tick()
      userPresent(); r.wakingOnInput = { pose, exiting: !!exiting }
      lastActive = ago(11); lastPresence = Date.now(); Math.random = () => 0; r.present = tick(); Math.random = rnd
      r.inputDuringNap = (userPresent(), pose)
      r.napEnd = wakeUp('睡了一下下…') && pose === 'sleeping' && !!exiting
      lastActive = ago(5); lastPresence = Date.now(); Math.random = () => 0; r.recent = tick().pose; Math.random = rnd
      r.chances = [napChance(5 * 60000, new Date(2026, 0, 1, 12)), napChance(15 * 60000, new Date(2026, 0, 1, 12)), napChance(40 * 60000, new Date(2026, 0, 1, 12)),
        napChance(40 * 60000, new Date(2026, 0, 1, 14)), napChance(40 * 60000, new Date(2026, 0, 1, 8))]
      clearTimeout(revertTimer); cancelExit(); pose = null; setPose('sleeping', true); userPresent(); r.menuSleep = pose
      clearTimeout(revertTimer); cancelExit(); pose = null; setPose('idle', true); lastActive = Date.now(); lastPresence = Date.now(); idleSettings.enabled = wasEnabled
      return r
    })
    assert.deepEqual(sleepKinds.away, { pose: 'sleeping', kind: 'deep' }, 'nobody around for 10 min: deep sleep')
    assert.deepEqual(sleepKinds.wakingOnInput, { pose: 'sleeping', exiting: true }, 'input during deep sleep starts waking')
    assert.equal(sleepKinds.present.pose, 'sleeping'); assert.equal(typeof sleepKinds.present.kind, 'number', 'present but Claude quiet: nap')
    assert.equal(sleepKinds.inputDuringNap, 'sleeping', 'input does not end a nap')
    assert.ok(sleepKinds.napEnd, 'nap wakes by itself')
    assert.notEqual(sleepKinds.recent, 'sleeping', 'no nap when Claude was active 5 min ago')
    assert.deepEqual(sleepKinds.chances, [0, .1, .25, .375, .125])
    assert.equal(sleepKinds.menuSleep, 'sleeping', 'sleep picked from the menu is not woken by input')

    // 節日打招呼：節日已經換成動畫（沒有靜態圖），當天第一次見面要演動畫，不能只說台詞；國慶不再打招呼
    const fest = await page.evaluate(async () => {
      const real = festivalOf; localStorage.removeItem('claudia-greeted')
      festivalOf = () => 'spring'; clearTimeout(revertTimer); setPose('idle', true); shownAt = 0
      const greeted = timeGreet('claude', false)
      await new Promise(r => setTimeout(r, 600))
      const out = { greeted, pose, url: sheet?.url ? decodeURIComponent(sheet.url).split('/').pop() : null, again: timeGreet('claude', false) && pose }
      festivalOf = real
      out.national = festivalOf(new Date('2026-10-02T10:00:00'))
      return out
    })
    assert.ok(fest.greeted); assert.equal(fest.pose, 'fest_spring'); assert.equal(fest.url, '舞狮头.webm')
    assert.equal(fest.national, null)
    await page.evaluate(() => { clearTimeout(revertTimer); setPose('idle', true) })

    // 沒有動畫的姿態：靜態立繪 + 原來的晃動和特效
    await page.evaluate(() => setPose('dizzy', true)); await page.waitForTimeout(500)
    s = await state(); assert.equal(s.url, null); assert.equal(s.on, false); assert.equal(s.bodyClass, 'm-dizzy')
    // 多工作階段的左右姿態也是靜態
    await page.evaluate(() => setPose('busy_left', true)); s = await state(); assert.equal(s.on, false)

    // 設定關掉動畫：當前姿態立刻換回靜態；再開啟換回動畫
    await page.evaluate(() => { setPose('thinking', true) }); await waitSheet()
    await page.evaluate(() => setBehavior({ idleEnabled: false, animatedSprites: false }))
    s = await state(); assert.equal(s.url, null); assert.equal(s.on, false); assert.equal(s.bodyClass, 'm-rock')
    await page.evaluate(() => setBehavior({ idleEnabled: false })); await waitSheet()
    assert.equal((await state()).url, '工作状态-思考冒泡.webm')

    await page.evaluate(() => setPose('writing', true)); await waitSheet()
    assert.equal((await state()).url, '写代码.webm')   // 2026-11-10 寫東西只用寫程式碼，輕快記錄給了聽你說

    // 系統要求減少動畫：有動畫的姿態照樣播動畫（2026-11-18 起）
    await page.emulateMedia({ reducedMotion: 'reduce' })
    await page.evaluate(() => { pose = null; setPose('thinking', true) }); await waitSheet()
    assert.equal((await state()).url, '工作状态-思考冒泡.webm')
    await page.emulateMedia({ reducedMotion: 'no-preference' })

    // 拖著她：蓋一層「被拎起來」，鬆手後回到原來的常態動畫；被甩出火氣後不蓋
    await page.evaluate(() => { pose = null; setPose('idle', true) }); await waitSheet()
    await page.evaluate(() => {
      dragSheet({ phase: 'drag' })
      REDUCED_MOTION.dispatchEvent(new Event('change'))
    })
    await page.waitForFunction(() => sheet?.key === 'drag' && sheet.img)
    assert.equal((await state()).url, '被鼠标拖拽悬空反馈.webm')
    // 鬆手（原地放下）：動畫一直蓋著，不露出靜態立繪
    const gap = await page.evaluate(async () => {
      let shown = 0, frames = 0
      dragSheet({ phase: 'end' })
      // 鬆手那一刻：動畫還得蓋著（拖曳時靜態圖的淡入淡出是關掉的，一去掉就是整張露出來）
      if (!document.documentElement.classList.contains('sheet-on') || ![...sheetCanvases, ...sheetVideos].some(c => c.classList.contains('on'))) shown++
      for (const t0 = performance.now(); performance.now() - t0 < 1200; frames++) {
        await new Promise(r => requestAnimationFrame(r))
        if (!document.documentElement.classList.contains('sheet-on') || ![...sheetCanvases, ...sheetVideos].some(c => c.classList.contains('on'))) shown++
      }
      return { shown, frames }
    })
    assert.equal(gap.shown, 0, `still sprite showed in ${gap.shown}/${gap.frames} frames after release`)
    s = await state(); assert.equal(s.pose, 'idle'); assert.equal(s.url, '待机呼吸休闲.webm')
    await page.evaluate(() => { setPose('annoyed', true); dragSheet({ phase: 'drag' }) })
    assert.notEqual(await page.evaluate(() => sheet?.key), 'drag')
    await page.evaluate(() => { clearTimeout(revertTimer); setPose('idle', true) })

    // 偷吃：吃的那段一直迴圈（影片幀號見 animations.snack.video：34～67，倒放已編進影片）；點她接被抓包（影片第 68 幀起 = 精靈圖第 52 幀）
    await page.evaluate(() => show('snack', true)); await waitSheet()
    await page.waitForTimeout(5500)
    s = await state(); assert.ok(!s.holding && s.frame >= 34 && s.frame <= 67, `snack frame ${s.frame}`)
    await page.evaluate(() => performClick('pat')); await waitSheet()
    s = await state(); assert.equal(s.pose, 'snack_caught'); assert.ok(s.frame >= 68)
    await page.evaluate(() => { clearTimeout(revertTimer); setPose('idle', true) })
    // 偷吃沒被抓、自己吃完：先演收起零食（影片第 116 幀往後 = 精靈圖第 100 幀），再回待機
    await page.evaluate(() => show('snack', true)); await waitSheet()
    const snackEnd = await page.evaluate(async () => {
      const seen = { minFrame: 999 }
      for (const t0 = performance.now(); pose === 'snack' && performance.now() - t0 < 14000;) {
        await new Promise(r => requestAnimationFrame(r))
        if (exiting && sheet?.img) seen.minFrame = Math.min(seen.minFrame, sheet.frame)
      }
      return { ...seen, pose }
    })
    assert.equal(snackEnd.pose, 'idle'); assert.ok(snackEnd.minFrame >= 116 && snackEnd.minFrame < 999, `snack exit frame ${snackEnd.minFrame}`)

    // 餘額：第一次拿到額度不演，換檔才演對應錢袋
    await page.evaluate(() => setQuota('claude', { text: 't', low: false, bars: [{ label: '5小時', left: .9 }] }))
    assert.equal((await state()).pose, 'idle')
    await page.evaluate(() => setQuota('claude', { text: 't', low: false, bars: [{ label: '5小時', left: .6 }, { label: '本週', left: .3 }] }))
    await waitSheet(); s = await state(); assert.equal(s.pose, 'quota_count'); assert.equal(s.url, '余额-数金皱眉.webm')
    await page.evaluate(() => { clearTimeout(revertTimer); setPose('idle', true) })
    // 換檔時在工作：不演，閒下來補演現在這一檔（帶台詞）；「完成」還留在氣泡裡時等看過；超過 15 分鐘、回到原來那一檔、額度資料沒了都不補
    assert.deepEqual(await page.evaluate(() => {
      const r = [], q = left => setQuota('claude', { text: 't', low: false, bars: [{ label: '本週', left }] })
      const work = () => { charState.claude = { pose: 'writing', event: 'PreToolUse', ts: Date.now() / 1000 }; setPose('writing', true); cancelExit() }
      const rest = () => { delete charState.claude; clearTimeout(revertTimer); clearTimeout(pending); cancelExit(); setPose('idle', true); say('') }
      const step = () => { playQuotaTier(); r.push(pose) }
      tiredShown.claude = true
      work(); q(.22); r.push(pose); q(.2); step()                       // 工作中跨過 75%：還在寫
      rest(); unseen.set('x', { kind: 'done', ts: Date.now() / 1000, project: 'p' }); step()
      unseen.clear(); say(''); step(); r.push(linesOf('quota_empty').includes($('bubble').textContent), quotaTierDue)
      rest(); step()                                                    // 只補一次
      work(); q(.05); quotaTierDue.at -= QUOTA_LATE_MAX + 1; rest(); step(); r.push(quotaTierDue, quotaTierSeen)
      work(); q(.9); q(.05); rest(); step()                             // 又回到原來那一檔
      work(); q(.9); setQuota('claude', { text: '', low: false, bars: [] }); rest(); step()
      delete tiredShown.claude; q(.3); rest(); quotaTierSeen = 'quota_count'; quotaTierDue = null
      return r }), ['writing', 'writing', 'idle', 'quota_empty', true, null, 'idle', 'idle', null, 'quota_broke', 'idle', 'idle'], 'a quota change missed while working plays once she is free, within 15 minutes')
    // 不用再有新資料：閒下來後幾秒內自己補演
    await page.evaluate(() => { charState.claude = { pose: 'writing', event: 'PreToolUse', ts: Date.now() / 1000 }; setPose('writing', true); cancelExit(); tiredShown.claude = true
      setQuota('claude', { text: 't', low: false, bars: [{ label: '本週', left: .2 }] }); delete charState.claude; setPose('idle', true); cancelExit() })
    await page.waitForFunction(() => pose === 'quota_empty', null, { timeout: 8000 })
    await page.evaluate(() => { delete tiredShown.claude; clearTimeout(revertTimer); quotaRaw.claude = { text: 't', low: false, bars: [{ label: '5小時', left: .6 }, { label: '本週', left: .3 }] }; quotaTierSeen = 'quota_count'; applyQuota('claude'); setPose('idle', true); say('') })

    // 閒置隨機池：按分組展開（測試裡直接限定分組，設定頁已不能挑）；關掉動畫就沒有動畫小動作
    const pool = (groups, animatedSprites = true) => page.evaluate(([g, on]) => { setBehavior({ idleEnabled: true, idleFrequency: 'lively', animatedSprites: on }); idleSettings.actions = g; clearTimeout(idleTimer)
      const extra = Object.entries(char().animations).filter(([p, a]) => a.idle && idleSettings.actions.includes(a.idle) && anim(p)).map(([p]) => p)
      return IdlePolicy.candidates(idleSettings, { pose: 'idle', quiet: 0, extra, available: ['hum'] }) }, [groups, animatedSprites])
    assert.deepEqual((await pool(['magic'])).sort(), ['animals', 'bookspirit', 'butterflies', 'dove', 'flower'])
    const groupOf = g => Object.entries(JSON.parse(fs.readFileSync(path.join(root, 'characters/claude/character.json'), 'utf8')).animations).filter(([, a]) => a.idle === g).map(([p]) => p)
    assert.deepEqual((await pool(['hum', 'fidget'])).sort(), ['hum', ...groupOf('fidget')].sort())
    for (const p of ['look', 'tap', 'cube', 'bubbles', 'nails', 'pen_spin', 'eye_rub']) assert.ok(groupOf('fidget').includes(p), `fidget group lacks ${p}`)
    // 2026-11-07 新加的手工組：開了才有，關了沒有
    assert.deepEqual((await pool(['craft'])).sort(), groupOf('craft').sort()); assert.ok(groupOf('craft').length >= 5)   // 2026-11-09 手工從 12 個減到 5 個
    assert.ok(!(await pool(['play'])).some(p => groupOf('craft').includes(p)))
    // 拆禮物沒有專門的觸發時機，放在玩耍組裡隨機
    assert.ok((await pool(['play'])).includes('update'))
    assert.ok((await pool(['play'])).includes('detective'))   // 2026-11-18 自制「小偵探」，不限時段
    await page.evaluate(() => { setBehavior({ idleEnabled: true }); idleSettings.actions = ['hum'] })
    await page.evaluate(() => { setPose('idle', true); lastActive = Date.now(); idleTick() })
    assert.equal((await state()).pose, 'hum')
    await page.evaluate(() => clearTimeout(revertTimer))
    assert.deepEqual(await pool(['fidget', 'magic', 'snack', 'claude'], false), [])
    await page.evaluate(() => setBehavior({ idleEnabled: false }))

    // 時令：按月份、時段、公曆和農曆日期篩選（農曆用瀏覽器自帶的日曆）
    const at = s => page.evaluate(s => { setBehavior({ idleEnabled: false }); idleSettings.actions = ['food', 'season', 'play']; clearTimeout(idleTimer); return idleAnimations(new Date(s)) }, s)
    let list = await at('2026-08-19T12:30:00')   // 農曆七月初七、夏天、中午
    for (const p of ['qixi', 'rice', 'watermelon', 'fan', 'watergun']) assert.ok(list.includes(p), `${p} missing on 2026-08-19 noon`)
    for (const p of ['dinner', 'snow_step', 'hotpot', 'zhongyuan', 'chongyang', 'laba']) assert.ok(!list.includes(p), `${p} should not be on 2026-08-19 noon`)
    list = await at('2026-10-18T18:00:00')   // 農曆九月初九、秋天、傍晚
    for (const p of ['chongyang', 'chongyanggao', 'rice', 'leaves', 'crab']) assert.ok(list.includes(p), `${p} missing on 2026-10-18 evening`)
    list = await at('2027-01-15T09:00:00')   // 農曆臘月初八、冬天、上午
    // 堆雪人、糖葫蘆、年糕 2026-11-10 起歸元旦，不在隨機裡
    for (const p of ['laba', 'snow_step', 'hand_warmer', 'sweet_potato']) assert.ok(list.includes(p), `${p} missing on 2027-01-15`)
    // 2026-12-12 起用餐時段是 prefer（軟性）：上午也可能吃白飯、火鍋（冬天），只是權重低；飯點高
    assert.ok(list.includes('rice') && list.includes('hotpot'))
    const weights = await page.evaluate(() => ['2027-01-15T09:00:00', '2027-01-15T12:00:00', '2027-01-15T21:00:00'].map(s =>
      ['rice', 'hotpot', 'watermelon'].map(p => idleWeight(char().animations[p], new Date(s)))))
    assert.deepEqual(weights, [[.3, .3, 1], [3, 3, 1], [.3, 3, 1]])
    assert.ok(!(await at('2026-08-19T09:00:00')).includes('hotpot'), 'hotpot keeps its winter months as a hard rule')
    list = await at('2026-04-05T15:00:00'); assert.ok(list.includes('qingtuan') && list.includes('kite'))
    // 2026-11-07 新加的時令 / 吃喝：夏天有刨冰、聽蟬、汽水，冬天有踏雪、烤地瓜、暖手爐
    list = await at('2026-08-19T12:30:00')
    for (const p of ['shaved_ice', 'cicada', 'soda', 'corn', 'sunshade', 'pudding']) assert.ok(list.includes(p), `${p} missing in August`)
    for (const p of ['snow_step', 'sweet_potato', 'hand_warmer', 'snowflake']) assert.ok(!list.includes(p), `${p} should not be in August`)
    list = await at('2027-01-15T09:00:00')
    for (const p of ['snow_step', 'sweet_potato', 'hand_warmer', 'warm_breath', 'snowflake']) assert.ok(list.includes(p), `${p} missing in January`)
    for (const p of ['cicada', 'shaved_ice', 'soda']) assert.ok(!list.includes(p), `${p} should not be in January`)
    // 2026-12-12 跟著天氣：知道天氣時下雨的動作只看下不下雨（不看月份），熱 / 冷只偏權重；不知道或太舊時照月份、權重不變
    const wx = (s, w) => page.evaluate(([s, w]) => { const d = new Date(s); setWeather(w && { ...w, at: d.getTime() - 600e3 })
      setBehavior({ idleEnabled: false }); idleSettings.actions = ['food', 'season', 'play']; clearTimeout(idleTimer)
      const list = idleAnimations(d), weight = p => idleWeight(char().animations[p], d)
      return { umbrella: list.includes('clear_umbrella'), raindrop: list.includes('raindrop'), fan: list.includes('fan'), fanW: weight('fan'), warmW: weight('hand_warmer') } }, [s, w])
    assert.deepEqual(await wx('2026-12-20T15:00:00', null), { umbrella: false, raindrop: false, fan: false, fanW: 1, warmW: 1 })
    assert.deepEqual(await wx('2026-12-20T15:00:00', { rain: true, temp: 12 }), { umbrella: true, raindrop: true, fan: false, fanW: .3, warmW: 3 })
    assert.deepEqual(await wx('2026-04-10T15:00:00', null), { umbrella: true, raindrop: true, fan: false, fanW: 1, warmW: 1 })
    assert.deepEqual(await wx('2026-04-10T15:00:00', { rain: false, temp: 22 }), { umbrella: false, raindrop: false, fan: false, fanW: .3, warmW: .3 })
    assert.deepEqual(await wx('2026-07-10T15:00:00', { rain: false, temp: 33 }), { umbrella: false, raindrop: false, fan: true, fanW: 3, warmW: .3 })
    const stale = await page.evaluate(() => { setWeather({ rain: true, temp: 33, at: Date.now() - 4 * 3600e3 }); return weatherAt() })
    assert.equal(stale, null, 'weather older than 3 hours counts as unknown')
    // 天氣台詞：問候後接的那句（下雨優先、{t} 換成氣溫，普通天氣不接）；下起雨 / 雨停了才排一句，剛知道天氣時不說
    const remarks = await page.evaluate(() => {
      const at = Date.now(), r = w => { weatherNow = w && { ...w, at }; return weatherRemark() }
      return [r(null), r({ rain: false, temp: 22 }), r({ rain: true, temp: 33 }), r({ rain: false, temp: 33.4 }), r({ rain: false, temp: 9.6 }), WEATHER_LINES.wxRain]
    })
    assert.equal(remarks[0], ''); assert.equal(remarks[1], '')
    assert.ok(remarks[5].includes(remarks[2]), remarks[2])
    assert.match(remarks[3], /33/); assert.match(remarks[4], /10/)
    const news = await page.evaluate(() => {
      const at = Date.now(), out = []
      weatherNews = null; weatherNow = null
      setWeather({ rain: true, temp: 20, at }); out.push(weatherNews?.kind ?? null)
      setWeather({ rain: true, temp: 19, at }); out.push(weatherNews?.kind ?? null)
      setWeather({ rain: false, temp: 19, at }); out.push(weatherNews?.kind ?? null)
      setWeather({ rain: true, temp: 19, at }); out.push(weatherNews?.kind ?? null)
      weatherNews = null; setWeather(null); return out
    })
    assert.deepEqual(news, [null, null, 'rainStop', 'rainStart'])
    // 2026-11-10 起這些歸問候：早安=刷牙、中午好=午餐、下午好=咖啡/可可、晚上好=晚餐、晚安=拍枕頭；凌晨不再打招呼。
    // 2026-12-12 起問候的動畫在自己的時段裡也偶爾當隨機動作（權重 0.5，換了姿態名所以不說問候台詞，hidden 不進選單）
    const slotIdle = { toothbrush: 'morning', lunch: 'noon', teatime: 'afternoon', dinner: 'evening', pillow: 'night' }
    const bySlot = await page.evaluate(() => { setBehavior({ idleEnabled: false }); idleSettings.actions = ['fidget', 'food']; clearTimeout(idleTimer)
      return ['2026-11-07T03:00:00', '2026-11-07T08:00:00', '2026-11-07T12:00:00', '2026-11-07T15:00:00', '2026-11-07T19:00:00', '2026-11-07T23:30:00', '2026-11-08T01:30:00']
        .map(s => { const d = new Date(s); return [timeSlot(d), idleAnimations(d)] }) })
    for (const [slot, list] of bySlot)
      for (const [p, own] of Object.entries(slotIdle)) assert.equal(list.includes(p), own === slot, `${p} at ${slot}`)
    const slotAnims = await page.evaluate(() => Object.fromEntries(['toothbrush', 'lunch', 'teatime', 'dinner', 'pillow'].map(p => { const a = char().animations[p]; return [p, [a.sheets, a.weight, a.hidden, !!char().lines?.[p]]] })))
    assert.deepEqual(slotAnims, { toothbrush: [['晨间刷牙'], .5, true, false], lunch: [['吃午餐'], .5, true, false], teatime: [['闻咖啡豆', '冲可可'], .5, true, false],
      dinner: [['吃晚餐'], .5, true, false], pillow: [['拍枕头'], .5, true, false] })
    const greet = await page.evaluate(() => Object.fromEntries(['greet_morning', 'greet_noon', 'greet_afternoon', 'greet_evening', 'greet_night', 'greet_dawn'].map(p => [p, anim(p)?.sheets || null])))
    assert.deepEqual(greet, { greet_morning: ['晨间刷牙'], greet_noon: ['吃午餐'], greet_afternoon: ['闻咖啡豆', '冲可可'], greet_evening: ['吃晚餐'], greet_night: ['拍枕头'], greet_dawn: null })
    // 抽籤：先抽組再抽組裡的，組多了也不會把哼歌擠掉
    const picks = await page.evaluate(() => { setBehavior({ idleEnabled: true, idleFrequency: 'lively' }); idleSettings.actions = ['hum', 'talent', 'play']; clearTimeout(idleTimer)
      const seen = {}; for (let i = 0; i < 600; i++) { setPose('idle', true); clearTimeout(revertTimer); lastActive = Date.now(); recentIdle.length = 0; idleTick(); seen[pose] = (seen[pose] || 0) + 1 }
      clearTimeout(revertTimer); return seen })
    // 2026-12-21 起組的權重 = √(動作數)：hum 1、talent √14、play √23，hum 約 600 × 1/(1+3.74+4.8) ≈ 63
    assert.ok(picks.hum > 30 && picks.hum < 100, `hum picked ${picks.hum}/600`)
    // 最近演過的 3 個不再抽；走路組權重 ×0.5；能抽的都演過了就照常抽
    const recentPick = await page.evaluate(() => {
      const rand = Math.random, r = {}
      recentIdle.length = 0; recentIdle.push('hum'); Math.random = () => 0
      setPose('idle', true); idleTick(); r.notHum = pose; clearTimeout(revertTimer)
      r.recent = [...recentIdle]
      Math.random = rand
      recentIdle.length = 0; setPose('idle', true); return r })
    assert.notEqual(recentPick.notHum, 'hum', 'just-played hum is skipped')
    assert.deepEqual(recentPick.recent, ['hum', recentPick.notHum])
    assert.equal(await page.evaluate(() => WALK_GROUP_WEIGHT), .5)
    await page.evaluate(() => { setBehavior({ idleEnabled: false }); setPose('idle', true) })

    // 走路：起步動作演完（進入步伐迴圈）才讓外殼挪視窗；外殼回 done 就站回去；這邊沒地方走就換方向；奔跑只朝左
    // 螃蟹步身體朝左：只往左走，指定往右不走
    assert.equal(await page.evaluate(() => startWalk('walk_crab', 1)), false)
    await page.evaluate(() => { messages.length = 0; startWalk('walk_crab') })
    await page.waitForFunction(() => messages.some(m => m.walk), null, { timeout: 5000 })
    let walkMsg = await page.evaluate(() => ({ m: messages.find(m => m.walk).walk, frame: sheet.frame, cycled: sheet.cycled }))
    assert.equal(walkMsg.m.dir, -1); assert.ok(walkMsg.m.speed > 0 && walkMsg.m.ms >= 3000); assert.ok(walkMsg.cycled && walkMsg.frame >= 37)
    await page.waitForTimeout(2500)
    s = await state(); assert.ok(s.frame >= 37 && s.frame <= 58, `crab cycle frame ${s.frame}`)
    // 走完：先演收尾（螃蟹步從第 92 幀播到最後），播完才回待機，中間一直是動畫、不露靜態圖
    const outro = await page.evaluate(async () => {
      const keep = { img: sheet.img, canvas: sheet.canvas }
      walkEnded('done')
      // 收尾接著用正在播的這張圖、這塊畫布：不重新讀圖、不交叉淡入（原來會卡一下再淡入，向左跑收尾看著生硬）
      if (sheet.img !== keep.img || sheet.canvas !== keep.canvas || sheet.frame !== 92) throw new Error('outro reloaded the sheet instead of continuing in place: frame ' + sheet.frame)
      const seen = { minFrame: 999, gaps: 0 }
      for (const t0 = performance.now(); pose !== 'idle' && performance.now() - t0 < 5000;) {
        await new Promise(r => requestAnimationFrame(r))
        if (pose === 'walk_crab' && sheet?.img) seen.minFrame = Math.min(seen.minFrame, sheet.frame)
        if (!document.documentElement.classList.contains('sheet-on')) seen.gaps++
      }
      return { ...seen, pose }
    })
    assert.equal(outro.pose, 'idle'); assert.ok(outro.minFrame >= 92, `outro started at ${outro.minFrame}`); assert.equal(outro.gaps, 0)
    await waitSheet(); assert.equal((await state()).url, '待机呼吸休闲.webm')
    // 新圖讀取期間舊動畫繼續播，新首幀接手後舊畫布只淡出、不再換幀（精靈圖播放器，用前面畫的測試小圖再加一張）
    await page.evaluate(() => {
      clearTimeout(revertTimer)
      const cv = document.createElement('canvas'); cv.width = 8 * 64; cv.height = 15 * 36; cv.getContext('2d').fillRect(0, 0, cv.width, cv.height)
      char().sheets['測試精靈圖2'] = cv.toDataURL('image/png'); char().animations.__sprite2 = { sheets: ['測試精靈圖2'], loop: true }
      playSheet(anim('__sprite'), null)
    })
    await page.waitForFunction(() => sheet?.img && !sheet.video && sheetFront === sheet.canvas && sheet.timer !== null && !fading)
    const fadeAdvance = await page.evaluate(async () => {
      const load = loadSheet
      let reveal
      loadSheet = (url, done, fail) => load(url, image => { reveal = () => done(image) }, fail)
      try {
        playSheet(anim('__sprite2'), null)
        const f = fading, from = f.frame
        await new Promise(r => setTimeout(r, 160))
        if (f.frame === from || sheetFront !== f.canvas) return 'old action stopped before handoff'
        for (const start = performance.now(); !reveal && performance.now() - start < 3000;) await new Promise(r => setTimeout(r, 20))
        if (!reveal) return 'new action failed to load'
        reveal()
        const last = f.frame
        await new Promise(r => setTimeout(r, 115))
        return f.frame === last && f.timer === null && sheetFront === sheet.canvas ? 'ok' : 'old action moved after handoff'
      } finally { loadSheet = load }
    })
    assert.equal(fadeAdvance, 'ok')
    await page.waitForFunction(() => !fading, null, { timeout: 3000 })
    await page.evaluate(() => { show('thinking', true); show('writing', true); show('hum', true) })
    await waitSheet()
    // 等到交叉淡入真的結束（原來固定等 260 毫秒，Windows 上解碼慢時淡出還沒收完就查，偶爾失敗，2026-11-25）
    await page.waitForFunction(() => pose === 'hum' && sheet?.img && sheet.canvas === sheetFront && (sheet.video ? sheetFront.classList.contains('on') : sheetFront.width > 1) && !fading, null, { timeout: 3000 })
      .catch(() => { throw new Error('a superseded switch interfered with the final canvas') })
    await page.evaluate(() => { clearTimeout(revertTimer); show('idle', true) }); await waitSheet()
    await page.evaluate(() => { messages.length = 0; startWalk('walk_crab', -1) }); await page.waitForFunction(() => messages.some(m => m.walk))
    await page.evaluate(() => { messages.length = 0; walkEnded('blocked') })   // 左邊沒地方：螃蟹步不往右，換成漂浮踏步往右
    await page.waitForFunction(() => messages.some(m => m.walk)); assert.equal(await page.evaluate(() => messages.find(m => m.walk).walk.dir), 1)
    assert.equal((await state()).pose, 'walk_float')
    await page.evaluate(() => walkEnded('blocked')); assert.equal((await state()).pose, 'idle')   // 兩邊都沒地方：站回去
    await page.evaluate(() => { messages.length = 0; startWalk('run_left') }); await page.waitForFunction(() => messages.some(m => m.walk), null, { timeout: 6000 })
    assert.equal(await page.evaluate(() => messages.find(m => m.walk).walk.dir), -1)
    await page.evaluate(() => { messages.length = 0; walkEnded('blocked') })   // 左邊沒地方：換成能往右走的
    await page.waitForFunction(() => messages.some(m => m.walk), null, { timeout: 6000 })
    s = await state(); assert.equal(s.pose, 'walk_float'); assert.equal(await page.evaluate(() => messages.find(m => m.walk).walk.dir), 1)
    // 走著被點 / 被拖：告訴外殼停下
    await page.evaluate(() => { messages.length = 0; performClick('pat') })
    assert.ok(await page.evaluate(() => messages.some(m => 'walk' in m && m.walk === null)))
    await page.evaluate(() => { clearTimeout(revertTimer); setPose('idle', true); messages.length = 0; startWalk('walk_float', 1) })
    await page.waitForFunction(() => messages.some(m => m.walk), null, { timeout: 6000 })
    await page.evaluate(() => { messages.length = 0; setMotionActive(true) })
    assert.ok(await page.evaluate(() => messages.some(m => 'walk' in m && m.walk === null)))
    await page.evaluate(() => { setMotionActive(false); clearTimeout(revertTimer); setPose('idle', true) })
    // 起步途中影片卡住（看門狗叫 videoTrouble）：重讀出來的新 sheet 要接著等邁步，不然 onCycle 丟了，她原地一直跑（2026-12-12 實測）
    await waitSheet()
    await page.evaluate(() => { messages.length = 0; startWalk('run_left') })
    await page.waitForFunction(() => pose === 'run_left' && sheet?.video && sheet.img && !sheet.cycled)
    await page.evaluate(() => videoTrouble(sheet, 'stall'))
    await page.waitForFunction(() => messages.some(m => m.walk), null, { timeout: 8000 })
      .catch(() => { throw new Error('walk never started after the start-up video was reloaded') })
    await page.evaluate(() => { messages.length = 0; walkEnded('blocked'); stopWalk(); clearTimeout(revertTimer); setPose('idle', true) })
    // 起步途中影片讀不到、改播待機：一步都沒走出去，起步期限到了就收回待機，不一直掛著走路姿態（閒置動作、睡覺都等著它）
    await waitSheet()
    await page.evaluate(() => { messages.length = 0; startWalk('run_left') })
    await page.waitForFunction(() => pose === 'run_left' && sheet?.video && !sheet.cycled)
    await page.evaluate(() => { const w = anim('idle'); playSheet(w, null) })   // 和 sheet-player 讀不到時的退路一樣：姿態不變，換播待機
    await page.waitForFunction(() => pose !== 'run_left', null, { timeout: 8000 })
      .catch(() => { throw new Error('stuck in run_left after the walk animation failed to start') })
    assert.equal(await page.evaluate(() => ({ walking: !!walking, sent: messages.some(m => m.walk) })).then(x => x.walking || x.sent), false)
    await page.evaluate(() => { clearTimeout(revertTimer); setPose('idle', true) })

    // 影片讀不到：報給外殼、隔 0.4 秒重讀，連著三次不行改播待機影片，不露靜態立繪
    await page.evaluate(() => { messages.length = 0; char().videos['被吓一跳'] += '.missing'; pose = null; setPose('surprised', true) })
    await page.waitForFunction(() => messages.filter(x => x.videoError?.includes('.missing')).length >= 3 && sheet?.video && sheet.img && !sheet.url.includes('.missing'), null, { timeout: 10000 })
    assert.equal((await state()).url, '待机呼吸休闲.webm')
    // 精靈圖（別的角色）讀不到：報給外殼，改播待機動畫
    await page.evaluate(() => { messages.length = 0; char().sheets['測試精靈圖'] = 'file:///claudia-missing.webp'; playSheet(anim('__sprite'), null) })
    await page.waitForFunction(() => messages.some(x => x.imageError?.includes('claudia-missing')) && sheet?.img && sheet.fallback)
    assert.equal((await state()).url, '待机呼吸休闲.webm')

    // 影片快取（2026-11-27）：同一段同時要兩次只讀一次；超過上限從最久沒用的扔、扔掉的 blob 地址釋放；正掛在 <video> 上的不扔
    const cache = await page.evaluate(async () => {
      stopSheet(); await new Promise(r => setTimeout(r, 300))
      for (const k of [...videoCache.keys()]) dropVideo(k)
      const realFetch = window.fetch; let reads = 0
      window.fetch = u => { reads++; return realFetch(u) }
      const clip = n => 'data:video/webm;base64,' + btoa(String.fromCharCode(n).repeat(1000))
      const load = u => new Promise(r => loadVideo(u, r, r))
      const budget = VIDEO_CACHE_BYTES; VIDEO_CACHE_BYTES = 2500
      try {
        const [x, y] = await Promise.all([load(clip(65)), load(clip(65))])
        const dedupe = [reads, x === y, x.startsWith('blob:')]
        const b = await load(clip(66))
        sheet = { video: true, canvas: { tagName: 'VIDEO', src: x } }   // 第一段假裝正在播
        await load(clip(67)); await load(clip(68))
        const kept = [...videoCache.keys()].map(k => atob(k.split(',')[1])[0])
        const bGone = await realFetch(b).then(() => false, () => true)   // 扔掉的 blob 地址已經釋放
        sheet = null; trimVideos()
        // 切走了（取消了、沒人等）：讀完不進快取；主動預讀（keep）沒人等也進（2026-11-27）
        VIDEO_CACHE_BYTES = budget
        const abandoned = clip(69), prefetched = clip(70)
        loadVideo(abandoned, () => {}, () => {})()
        loadVideo(prefetched, () => {}, () => {}, true)()
        await new Promise(r => setTimeout(r, 200))
        const skip = [videoCache.has(abandoned), videoCache.has(prefetched), videoLoading.size]
        return { dedupe, kept, bGone, retired: videoRetired.size, skip }
      } finally { window.fetch = realFetch; VIDEO_CACHE_BYTES = budget; sheet = null }
    })
    assert.deepEqual(cache.dedupe, [1, true, true], 'two requests for one clip in flight must share one read')
    assert.deepEqual(cache.kept.sort(), ['A', 'D'], `cache over budget keeps the playing clip and the newest (${cache.kept})`)
    assert.ok(cache.bGone, 'evicted blob URLs must be revoked'); assert.equal(cache.retired, 0)
    assert.deepEqual(cache.skip, [false, true, 0], 'a read nobody waits for any more stays out of the cache; a prefetch goes in')

    assert.deepEqual(errors, [])
    console.log('PASS: video cache, sheet playback, alignment, random click reactions, sleep hold, farewell range, drag overlay, snack caught, quota tiers, idle groups, seasonal/lunar filters, group-balanced picks, walking, no still fallback (reduced motion keeps animating; missing sheet plays idle)')
  } finally { await browser.close() }
})().catch(e => { console.error(e); process.exit(1) })
