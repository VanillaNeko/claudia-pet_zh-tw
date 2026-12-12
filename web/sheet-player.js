// Sprite sheet loading, playback, and canvas transitions.
// 新動畫的第一幀顯示出來時通知一下：點選 Q 彈等它（照 dsh-pet：壓的是點選動畫的首幀，不是舊畫面）
const sheetShownWaiters = []
function whenSheetShown(cb, timeout) {
  const w = { cb, timer: setTimeout(() => { const i = sheetShownWaiters.indexOf(w); if (i >= 0) { sheetShownWaiters.splice(i, 1); cb() } }, timeout) }
  sheetShownWaiters.push(w)
  return () => { const i = sheetShownWaiters.indexOf(w); if (i >= 0) { sheetShownWaiters.splice(i, 1); clearTimeout(w.timer) } }
}
function sheetShown() { for (const w of sheetShownWaiters.splice(0)) { clearTimeout(w.timer); w.cb() } }
function sheetPlace(cv, dpr) {
  const b = $('body'), S = b.offsetHeight * 638 / 640 / SHEET.charH   // 靜態待機立繪裡人物約佔立繪高的 638/640
  const w = SHEET.w * S, h = SHEET.h * S
  cv.style.width = w + 'px'; cv.style.height = h + 'px'
  cv.style.left = (b.offsetWidth / 2 - SHEET.centerX * S) + 'px'
  cv.style.top = (b.offsetHeight - SHEET.feetY * S) + 'px'
  if (cv.tagName === 'VIDEO') return   // 影片按樣式寬高顯示，不設畫素尺寸
  const W = Math.max(1, Math.round(w * dpr)), H = Math.max(1, Math.round(h * dpr))
  if (cv.width !== W || cv.height !== H) { cv.width = W; cv.height = H }
}
function sheetDraw(s = sheet) {
  if (!s?.img) return
  const dpr = window.devicePixelRatio || 1
  if (s.layoutVersion !== sheetLayoutVersion || s.dpr !== dpr) {
    sheetPlace(s.canvas, dpr)
    s.layoutVersion = sheetLayoutVersion
    s.dpr = dpr
  }
  if (s.video) return   // 影片自己出畫面
  const ctx = s.canvas.getContext('2d'), c = s.frame % SHEET.cols, r = Math.floor(s.frame / SHEET.cols)
  const w = s.img.width / SHEET.cols, h = SHEET.h * w / SHEET.w
  ctx.clearRect(0, 0, s.canvas.width, s.canvas.height)
  ctx.imageSmoothingEnabled = true; ctx.imageSmoothingQuality = 'high'
  ctx.drawImage(s.img, c * w, r * h, w, h, 0, 0, s.canvas.width, s.canvas.height)
}
function sheetCanAdvance(s) {
  return !!s?.img && !s.video && (s.frame < s.to || !!s.hold || s.loop || !!s.cycle && s.frame >= s.cycle[1])
}
function sheetStep(s) {
  if (s.holding) {   // 來回播，沒有接縫
    if (s.frame >= s.hold[1]) s.dir = -1; else if (s.frame <= s.hold[0]) s.dir = 1
    s.frame += s.dir
  } else if (s.cycle && s.frame >= s.cycle[1]) s.frame = s.cycle[0]   // 走路的步伐迴圈
  else if (s.frame < s.to) s.frame++
  else if (s.hold) { s.holding = true; s.dir = -1; s.frame-- }
  else s.frame = s.from
  if (s.video) videoSeek(s, s.frame)
}
function stopSheetClock(s) {
  clearTimeout(s.timer)
  s.timer = null
}
function startSheetClock(s, draw) {
  if (!s || s.timer !== null || pageHidden || !sheetCanAdvance(s)) return
  const period = 1000 / ((s.fps || SHEET.fps) * (s.rate || 1))   // 每個動畫可以有自己的幀率（animations[].fps；派任務按 15 幀，2026-11-24）；rate：這一次放快幾倍
  let due = performance.now() + period
  const tick = () => {
    const now = performance.now()
    if (now >= due) {
      // Recover small scheduling slips without replaying a burst after a long stall.
      const elapsed = 1 + Math.floor((now - due) / period)
      due = elapsed > 3 ? now + period : due + elapsed * period
      draw(Math.min(elapsed, 3))
    }
    if (s.timer !== null && sheetCanAdvance(s)) schedule()
    else s.timer = null
  }
  const schedule = () => { s.timer = setTimeout(tick, Math.max(1, Math.ceil(due - performance.now()))) }
  schedule()
}
function sheetTick(steps = 1) {
  const s = sheet
  if (pageHidden || !sheetCanAdvance(s)) return
  auraPulse()   // 和這一幀一起出，不多出一幀
  while (steps-- > 0 && sheetCanAdvance(s)) sheetStep(s)
  sheetDraw()
  if (s.cycle && !s.cycled && s.frame >= s.cycle[0]) { s.cycled = true; s.onCycle?.() }   // 起步動作演完、開始邁步
  if (sheet === s && !sheetCanAdvance(s)) updateAnimationTimers()
}
// still：這個姿態的靜態圖。動畫淡入、靜態圖淡出之後，把底下藏著的靜態圖換成它，動畫停下時露出來的是對的那張
// a.keepUrl：接著演正在播的這一張（走路收尾、離場動作），不另抽一張
function playSheet(a, still, key = null) {
  const from = a.from ?? 0
  const url = a.keepUrl && sheet?.url && a.urls.includes(sheet.url) ? sheet.url : pick(a.urls)
  const c = char(), name = a.sheets?.find(n => (c?.sheets?.[n] || c?.videos?.[n]) === url)
  // 來回播（hold）影片倒著放會卡：有精靈圖時照舊播精靈圖；只有影片（2026-11-27 起 Claude 角色精靈圖全刪了）也播影片——
  // Claude 的來回播動畫轉碼時已經把倒放那段編進影片，配置裡 animations[].video 把 hold 換成了 cycle
  const video = name && c?.videos?.[name] && (!a.hold || !c.sheets?.[name]) ? c.videos[name] : null
  const asset = url
  // a.rate：這一次放快幾倍（點醒時醒來那段放 2 倍，2026-11-27 使用者定），幀號照舊按 fps 算
  const s = { key, url, asset, from, to: a.to ?? (a.frames ?? SHEET.frames) - 1, fps: a.fps, rate: a.rate || 1, hold: a.hold, loop: !!a.loop, cycle: a.cycle, cycled: false, onCycle: null,
    frame: from, dir: 1, holding: false,
    canvas: sheetCanvases.find(c => c !== sheetFront), img: null, timer: null }
  if (video) return playVideo(a, s, video, still)
  // 還是正在播的這張圖（已經解碼好）：沿用這塊畫布和這份圖，直接跳到新的起點接著播。
  // 原來每次都重新讀、重新解碼（約 0.3 秒，畫面停在半路）再交叉淡入，走路收尾、睡醒、收起零食、點選重播時看著是卡一下、疊個重影再換掉（2026-11-07 使用者反饋向左跑收尾生硬）
  const prev = sheet
  if (prev?.img && prev.asset === asset && prev.key === key && sheetFront === prev.canvas && !prev.cancelLoad) {
    // 收尾時跳到迴圈裡最像的那一幀（exit.jump）：換到另一塊畫布上畫、兩塊交叉淡入，不硬切——
    // 派任務的小人一直在跑，最像的幀也和當前幀差相鄰兩幀的三倍，硬切會閃一下（2026-11-26）。兩塊畫布共用這份解好的圖，不重新解碼
    if (a.fadeJump) {
      const img = prev.img
      prev.img = null   // 交給新的這份；淡出的那塊只留最後畫出來的畫面
      fadeOut(prev)
      sheet = s; s.img = img
      clearTimeout(sheetReleaseTimer)
      sheetDraw()
      s.canvas.classList.add('on'); prev.canvas.classList.remove('on')
      sheetFront = s.canvas
      updateAnimationTimers()
      sheetShown()
      if (still) setTimeout(() => { if (sheet === s) showImage(still, true) }, 450)
      setTimeout(() => { if (fading === prev) { endFade(); prev.canvas.width = 1; prev.canvas.height = 1 } }, 220)
      return
    }
    stopSheetClock(prev); prev.cancelLoad?.()
    Object.assign(s, { canvas: prev.canvas, img: prev.img, layoutVersion: prev.layoutVersion, dpr: prev.dpr })
    prev.img = null   // 交給新的這份，別在 disposeSheet 裡關掉
    sheet = s
    clearTimeout(sheetReleaseTimer)
    sheetDraw()
    updateAnimationTimers()
    sheetShown()
    if (still) setTimeout(() => { if (sheet === s) showImage(still, true) }, 450)
    return
  }
  // 新圖解碼時舊動作照常播，等新首幀畫好再凍結舊動作並淡出。
  if (prev?.img && sheetFront === prev.canvas) fadeOut(prev)
  else disposeSheet()
  if (fading && fading.canvas === s.canvas) endFade()   // 新圖要畫到這塊畫布上：淡出的那個先停
  sheet = s
  updateAnimationTimers()
  clearTimeout(sheetReleaseTimer)
  const loaded = img => {
    if (sheet !== s) { img.close?.(); return }
    s.cancelLoad = null
    s.img = img
    sheetDraw()
    const old = sheetFront
    const outgoing = fading
    if (outgoing) stopSheetClock(outgoing)
    s.canvas.classList.add('on'); if (old && old !== s.canvas) old.classList.remove('on')
    sheetFront = s.canvas
    document.documentElement.classList.add('sheet-on')
    updateAnimationTimers()
    sheetShown()
    if (still) setTimeout(() => { if (sheet === s) showImage(still, true) }, 450)
    if (outgoing) setTimeout(() => {
      if (fading !== outgoing) return
      endFade()
      outgoing.canvas.width = 1; outgoing.canvas.height = 1
    }, 220)
  }
  const failed = () => {
    if (sheet !== s) return
    window.chrome?.webview?.postMessage({ imageError: s.url })
    // 讀不到：不退回靜態立繪，改播待機動畫（只試一次，待機本身也讀不到就停在原來的畫面）
    const idle = !s.fallback && anim('idle')
    if (idle && idle.urls.some(u => u !== s.url)) { const k = { ...idle, urls: idle.urls.filter(u => u !== s.url) }; playSheet(k, null); sheet.fallback = true; return }
    stopSheet()
  }
  s.cancelLoad = loadSheet(s.asset, loaded, s.asset === s.url ? failed : () => {
    if (sheet !== s) return
    s.asset = s.url
    s.cancelLoad = loadSheet(s.url, loaded, failed)
  })
}

// 讀一張精靈圖交給 done（ImageBitmap 或 <img>，都能 drawImage）；讀不到調 fail。
// 每張 5120×5400，解碼一張約 0.3 秒：用 <img> 時解碼發生在第一次畫上畫布的時候，網頁幀迴圈整個停住約 0.3 秒
// （實測 290–345 ms，拖曳起步換「被拎起來」時會頓一下）。先 fetch 成 Blob 再 createImageBitmap，解碼在背景執行緒，
// 主執行緒只剩第一次畫時約 75 ms 的上傳（2026-11-06）。畫出來的畫素一樣。
// 拿不到時退回 <img>：測試裡的 file:// 地址、讀失敗、4 秒還沒解完（頁面在背景時解碼可能一直不返回，所以 <img> 也只用 onload 不用 decode()）
function loadSheet(url, done, fail) {
  const controller = new AbortController()
  const { signal } = controller
  let timer = null, img = null, blob = null, objectUrl = null
  const releaseUrl = () => {
    if (objectUrl) URL.revokeObjectURL(objectUrl)
    objectUrl = null
  }
  const viaImg = () => {
    if (signal.aborted) return
    clearTimeout(timer)
    controller.abort()
    if (blob) objectUrl = URL.createObjectURL(blob)
    blob = null
    img = new Image()
    img.onload = () => { releaseUrl(); done(img) }
    img.onerror = () => { releaseUrl(); fail() }
    img.src = objectUrl || url
  }
  if (window.createImageBitmap && /^https:/.test(url)) {
    timer = setTimeout(viaImg, 4000)
    fetch(url, { signal })
      .then(r => {
        if (!r.ok) throw new Error(r.status)
        return r.blob()
      })
      .then(data => {
        if (signal.aborted) return
        blob = data
        return createImageBitmap(data)
      })
      .then(bitmap => {
        clearTimeout(timer)
        if (!bitmap) return
        if (signal.aborted) bitmap.close()
        else done(bitmap)
      }, viaImg)
  } else viaImg()
  return () => {
    clearTimeout(timer)
    controller.abort()
    if (img) {
      img.onload = img.onerror = null
      img.removeAttribute('src')
    }
    releaseUrl()
  }
}
// 舊動作在接班首幀未就緒時繼續播；交接後只保留最後畫出來的畫面。
let fading = null
function advanceFadingSheet(steps) {
  if (pageHidden) return
  while (steps-- > 0 && sheetCanAdvance(fading)) sheetStep(fading)
  sheetDraw(fading)
}
function fadeOut(s) {
  endFade()
  stopSheetClock(s); s.cancelLoad?.()
  fading = s
  startSheetClock(s, advanceFadingSheet)
}
function endFade(canvas = null) {
  const f = fading
  if (!f || (canvas && f.canvas !== canvas)) return
  fading = null; stopSheetClock(f); if (f.video) f.canvas.pause(); else f.img?.close?.(); f.img = null
  if (f.video) trimVideos()   // 淡出完了：它那段影片可以按快取規則扔了
}
function disposeSheet() {
  if (!sheet) return
  stopSheetClock(sheet)
  sheet.cancelLoad?.()
  if (sheet.video) sheet.canvas.pause(); else sheet.img?.close?.()
  sheet = null
}
function stopSheet() {
  if (sheet?.img && sheetFront === sheet.canvas) { fadeOut(sheet); sheet = null }
  else disposeSheet()
  if (!sheetFront && !document.documentElement.classList.contains('sheet-on')) { updateAnimationTimers(); return }
  if (fading) stopSheetClock(fading)
  for (const c of [...sheetCanvases, ...sheetVideos]) c.classList.remove('on')
  sheetFront = null
  document.documentElement.classList.remove('sheet-on')
  updateAnimationTimers()
  clearTimeout(sheetReleaseTimer)
  sheetReleaseTimer = setTimeout(() => { if (!sheet) { endFade(); for (const c of sheetCanvases) { c.width = 1; c.height = 1 } } }, 220)
}

// ---- 影片動畫（2026-11-25 試驗，照 dsh-pet）----
// anim\ 裡有和精靈圖同名的 .webm（VP9 + 透明通道）時改播影片：幀號照舊（character.json 的 cycle / to / exit 都按幀號寫），
// 換算成時間 = 幀號 ÷ 幀率。影片先整個 fetch 成 blob 再交給 <video>：外殼讀檔案不支援分段讀取，blob 地址才能隨意跳
// （跳回迴圈段開頭要用）。兩個 <video> 輪流用，和精靈圖畫布同一套交叉淡入
// 讀過的影片快取成 blob（2026-11-27 起有上限）：按最近用過的順序排，總大小超過 VIDEO_CACHE_BYTES 就從最久沒用的扔；
// 正在播、正在淡出的那段（掛在 <video> 上的）不扔。扔掉的 blob 地址等沒有 <video> 再用它時才釋放——
// 還掛在 <video> 上就釋放，那個元素之後跳幀會讀不出來。同一段還在讀時再要，等同一次讀取，不重複讀檔案
let VIDEO_CACHE_BYTES = 48 * 1024 * 1024   // 約 25 段；點選反應 5 段預讀也在裡面。測試會改小
const videoCache = new Map()   // 影片地址 → { blob: blob 地址, bytes }，Map 的順序就是最近用過的順序（越靠後越新）
const videoLoading = new Map()   // 影片地址 → 正在等這次讀取的 { done }
const videoRetired = new Set()   // 已經不在快取裡、還沒釋放的 blob 地址
let videoTick = null   // 下一次看幀號的等待：{ v: 掛著 requestVideoFrameCallback 的 <video>，或 null = requestAnimationFrame, id }
// keep：主動預讀（點選反應那幾段），沒人等也要放進快取。別的讀取讀完時如果已經沒人在等（切走了），
// 結果就不放進快取，免得擠掉還會用的片段（2026-11-27 Codex 複審）。外殼整段讀檔案，讀盤本身省不了
function loadVideo(url, done, fail, keep = false) {
  const hit = videoCache.get(url)
  const waiter = { done, cancelled: false, keep }
  if (hit) {
    videoCache.delete(url); videoCache.set(url, hit)   // 挪到最新
    Promise.resolve().then(() => { if (!waiter.cancelled) done(hit.blob) })
    return () => { waiter.cancelled = true }
  }
  const waiting = videoLoading.get(url)
  if (waiting) { waiting.add(waiter); return () => { waiter.cancelled = true } }
  const set = new Set([waiter]); videoLoading.set(url, set)
  const finish = target => { videoLoading.delete(url); for (const w of set) if (!w.cancelled) w.done(target) }
  fetch(url).then(r => { if (!r.ok) throw new Error('HTTP ' + r.status); return r.blob() })
    .then(b => {
      if (![...set].some(w => !w.cancelled || w.keep)) { videoLoading.delete(url); return }   // 沒人要了：不進快取
      const blob = URL.createObjectURL(b); videoCache.set(url, { blob, bytes: b.size }); finish(blob); trimVideos()
    })
    .catch(() => finish(url))   // fetch 讀不了（測試用 file:// 開啟頁面時）：直接把地址交給 <video>，真讀不出來由 <video> 報錯再重讀
  return () => { waiter.cancelled = true }
}
// 這段影片以後不用快取裡的了（出錯要重讀）：從快取裡拿掉，等沒有 <video> 掛著它再釋放
function dropVideo(url) {
  const hit = videoCache.get(url)
  if (hit) { videoCache.delete(url); videoRetired.add(hit.blob) }
  trimVideos()
}
// 現在掛在 <video> 上、還要用的 blob 地址：正在播的和正在淡出的
function videosInUse() {
  const used = new Set()
  for (const s of [sheet, fading]) if (s?.video && s.canvas?.tagName === 'VIDEO' && s.canvas.src) used.add(s.canvas.src)
  return used
}
function trimVideos() {
  const used = videosInUse()
  let total = 0
  for (const e of videoCache.values()) total += e.bytes
  for (const [url, e] of videoCache) {
    if (total <= VIDEO_CACHE_BYTES) break
    if (used.has(e.blob)) continue
    videoCache.delete(url); videoRetired.add(e.blob); total -= e.bytes
  }
  for (const blob of videoRetired) {
    if (used.has(blob)) continue
    // 閒著的那個 <video> 還掛著它：摘下來，下次用這個元素會重新設地址
    if (typeof sheetVideos !== 'undefined') for (const v of sheetVideos) if (v.src === blob) { v.removeAttribute('src'); v.load() }
    URL.revokeObjectURL(blob); videoRetired.delete(blob)
  }
}
function videoTime(s, frame) { return (frame + .02) / (s.fps || SHEET.fps) }
function videoSeek(s, frame) {
  const v = s.canvas
  if (v?.tagName === 'VIDEO' && v.readyState >= 1) v.currentTime = videoTime(s, frame)
}
function videoCanAdvance(s) { return !!s?.video && !!s.img && (s.loop || !!s.cycle || s.frame < s.to) }
// 該播的播、該停的停：當前這段在播就讓它播（藏起來時暫停），淡出中的那段播到淡完，其餘全停
function videoSync() {
  if (typeof sheetVideos === 'undefined') return
  const s = sheet, play = !pageHidden && videoCanAdvance(s) ? s.canvas : null
  for (const v of sheetVideos) {
    if (v === play) v.playbackRate = s.rate || 1
    if (v === play || (!pageHidden && fading?.video && fading.canvas === v)) { if (v.paused) v.play().catch(() => {}) }
    else if (!v.paused) v.pause()
  }
  if (play && videoTick?.v && videoTick.v !== play) videoStopWait()   // 換了 <video>：掛在舊元素上的等它出幀，舊元素停了就永遠等不到
  if (play && !videoTick) videoWait(s, play)
  if (!play) videoStopWait()
}
// 等下一次看幀號。平時用 requestVideoFrameCallback：影片出一幀才叫一次（15–24 次/秒），不像 requestAnimationFrame
// 跟著螢幕每秒 60–144 次（2026-12-09 實測待機時網頁程序約 9% 單核）。快到迴圈段末尾、影片結尾時改回每次重新整理都看：
// 要在最後一幀播完前就跳（不多露一幀），影片放完了也不會再出幀
function videoWait(s, v) {
  const fps = s.fps || SHEET.fps
  const end = Math.min(s.cycle ? s.cycle[1] : s.loop ? s.to : Infinity, isFinite(v.duration) ? v.duration * fps - 1.5 : Infinity)
  if (typeof v.requestVideoFrameCallback === 'function' && (s.frame ?? 0) < end - 1)
    videoTick = { v, id: v.requestVideoFrameCallback(videoLoop) }
  else videoTick = { v: null, id: requestAnimationFrame(videoLoop) }
}
function videoStopWait() {
  if (!videoTick) return
  if (videoTick.v) videoTick.v.cancelVideoFrameCallback(videoTick.id); else cancelAnimationFrame(videoTick.id)
  videoTick = null
}
// 看影片播到哪一幀：到迴圈段末尾跳回開頭，到 to 就停在 to（和精靈圖的 sheetStep 同一套規則）
function videoLoop() {
  videoTick = null
  const s = sheet
  if (!s?.video || !s.img || pageHidden) return
  const v = s.canvas, fps = s.fps || SHEET.fps, t = v.currentTime * fps
  let f = Math.floor(t + 1e-3)
  if (s.cycle && t >= s.cycle[1] + .9) { f = s.cycle[0]; videoSeek(s, f) }   // 最後一幀快放完時就跳，不多露一幀
  else if (s.loop && (t >= s.to + .9 || v.ended)) { f = s.from; videoSeek(s, f) }
  else if (!s.loop && !s.cycle && (f >= s.to || v.ended)) { f = s.to; v.pause(); videoSeek(s, f) }
  if (f !== s.frame) { s.frame = f; auraPulse() }
  if (s.cycle && !s.cycled && s.frame >= s.cycle[0]) { s.cycled = true; s.onCycle?.() }
  if (sheet === s && videoCanAdvance(s)) videoWait(s, v)
  else updateAnimationTimers()
}
function playVideo(a, s, url, still) {
  const prev = sheet
  s.video = true; s.asset = url
  // 還是正在播的這段影片：直接跳到新的起點接著播（離場動作、點選重播）
  if (prev?.video && prev.img && prev.asset === url && prev.key === s.key && sheetFront === prev.canvas && !prev.cancelLoad && !a.fadeJump) {   // fadeJump：換另一個 <video> 交叉淡入，見 playSheet
    Object.assign(s, { canvas: prev.canvas, img: prev.img, layoutVersion: prev.layoutVersion, dpr: prev.dpr })
    prev.img = null
    sheet = s
    clearTimeout(sheetReleaseTimer)
    videoSeek(s, s.from)
    updateAnimationTimers()
    sheetShown()
    if (still) setTimeout(() => { if (sheet === s) showImage(still, true) }, 450)
    return
  }
  if (prev?.img && sheetFront === prev.canvas) fadeOut(prev)
  else disposeSheet()
  s.canvas = sheetVideos.find(v => v !== sheetFront)
  if (fading && fading.canvas === s.canvas) endFade()
  sheet = s
  updateAnimationTimers()
  clearTimeout(sheetReleaseTimer)
  const v = s.canvas
  watchVideoErrors(v)
  const show = () => {
    if (sheet !== s) return
    s.cancelLoad = null
    s.img = v
    sheetDraw()
    const old = sheetFront, outgoing = fading
    v.classList.add('on'); if (old && old !== v) old.classList.remove('on')
    sheetFront = v
    document.documentElement.classList.add('sheet-on')
    updateAnimationTimers()
    sheetShown()
    prefetchVideos()
    if (still) setTimeout(() => { if (sheet === s) showImage(still, true) }, 450)
    if (outgoing) setTimeout(() => { if (fading === outgoing) endFade() }, 220)
  }
  // 讀不出來：重讀這段影片再試（videoTrouble），不退回精靈圖（2026-11-26 使用者定：以後只用影片、精靈圖要刪）
  const failed = () => { if (sheet === s) videoTrouble(s, 'load ' + (v.error ? 'error ' + v.error.code : 'failed')) }
  s.replay = { a, still }   // 出錯重來時用
  s.cancelLoad = loadVideo(url, blob => {
    if (sheet !== s) return
    let done = false
    const ready = () => { if (done) return; done = true; v.removeEventListener('seeked', ready); show() }
    const seek = () => {
      v.removeEventListener('loadeddata', seek)
      if (sheet !== s) return
      if (s.from === 0 && v.currentTime < .5 / (s.fps || SHEET.fps)) return ready()   // 從第 0 幀起：讀出來就是這一幀，不用再跳一次
      v.addEventListener('seeked', ready)
      v.currentTime = videoTime(s, s.from)
      setTimeout(ready, 400)   // 個別情況跳到同一個位置不發 seeked：兜底
    }
    // 上次這個 <video> 出過錯（v.error）：地址一樣也要重新設一遍才會重讀。檔案讀不到時 loadVideo 交回的還是原地址，
    // 原來只比地址，重讀那次什麼都不發生——不出錯也不出畫面，停在空白上，也不會改播待機（2026-11-27 測試裡查到）
    if (v.src !== blob || v.error) { v.src = blob; v.addEventListener('loadeddata', seek) }
    else if (v.readyState >= 2) seek()
    else v.addEventListener('loadeddata', seek)
  }, failed)
}
// ---- 影片出錯、卡住（2026-11-26）----
// 出錯事件掛在 <video> 元素上、按「現在誰在用這個元素」處理：原來掛在某一次播放上，同一段影片接著用（收尾、點選重播）以後
// 再出錯就沒人管，畫面上留著一個解不出畫面的空影片——人不見了、只剩光暈，點她換個動作才回來（Linux 上見過）。
// 處理：重讀這段影片、從出錯的那一幀接著播；連著兩次還不行，改播待機影片；都在記錄檔裡記一筆（外殼收 videoError）。
// 看門狗：正在顯示、該往前播的影片 1.5 秒沒動，也按出錯處理（解碼卡住時不一定報錯）
function watchVideoErrors(v) {   // 第一次用這個 <video> 時掛上（本檔案比 index.html 裡的 sheetVideos 先載入，不能在頂層掛）
  if (v.troubleWatched) return
  v.troubleWatched = true
  v.addEventListener('error', () => {
    const s = sheet?.video && sheet.canvas === v ? sheet : null
    if (s) videoTrouble(s, 'error ' + (v.error?.code ?? '?'))
  })
}
function videoTrouble(s, why) {
  if (sheet !== s || !s.video || s.recovering) return
  const tries = (s.tries || 0) + 1
  window.chrome?.webview?.postMessage({ videoError: `${decodeURIComponent(s.asset.split('/').pop())} ${why}（第 ${tries} 次）` })
  const r = s.replay
  const idle = anim('idle')
  if (tries > 2 || !r) {
    // 兩次都不行：這一段先不播，改播待機影片（待機自己出錯就停在原地，不再迴圈重來）
    if (idle && !idle.urls.includes(s.url)) { s.cancelLoad?.(); sheet = null; playSheet(idle, null); if (sheet) sheet.tries = 0 }
    else s.recovering = true   // 待機自己也不行：停在這一幀，不再讓看門狗一遍遍重來、刷記錄檔
    return
  }
  // 等 0.4 秒再重讀：馬上重讀時解碼器多半還沒緩過來，Linux 上實測三次都在一秒內接連失敗。等的時候畫面停在原處
  s.recovering = true
  s.canvas.pause()
  setTimeout(() => {
    if (sheet !== s) return   // 這期間換了別的動作
    const frame = s.frame
    dropVideo(s.asset)   // 重新讀一遍檔案，不用可能壞掉的那份
    s.cancelLoad?.(); stopSheetClock(s)
    s.img = null   // 舊的這個先留在臺上，新的讀好了淡入時再換下
    sheet = null
    // 直接指定原來那一段：上面已經 sheet = null，keepUrl 看不到正在播的是哪段，一個姿態有好幾段時會抽到別段、從舊幀號接著播（2026-12-12 review）
    const urls = r.a.urls?.includes(s.url) ? [s.url] : r.a.urls
    playSheet({ ...r.a, urls, from: Math.max(r.a.from ?? 0, Math.min(frame, s.to)), keepUrl: true }, r.still, s.key)
    // 起步還沒演完就卡住：等著邁步的那個回撥（走路的 go）跟到重讀的這一份上，不然重讀好了也不會開始走
    if (sheet) { sheet.tries = tries; if (!s.cycled) sheet.onCycle = s.onCycle }
  }, 400)
}
setInterval(() => {
  const s = sheet
  if (!s?.video || !s.img || s.cancelLoad || s.recovering || pageHidden || s.canvas !== sheetFront) { if (s) s.stuckSince = 0; return }
  const v = s.canvas
  if (v.error) return videoTrouble(s, 'error ' + v.error.code)
  if (!videoCanAdvance(s) || v.ended) { s.stuckSince = 0; return }
  // 該播卻停著（剛換上、播放被打斷）：先叫它播，不算卡住——原來按「時間不動」一律當卡住重讀，剛開始播時常誤判（Qt 版實測）
  if (v.paused) { v.play().catch(() => {}); s.stuckSince = 0; return }
  if (v.currentTime !== s.lastTime) { s.lastTime = v.currentTime; s.stuckSince = 0; return }
  if (!s.stuckSince) s.stuckSince = Date.now()
  else if (Date.now() - s.stuckSince > 1500) { s.stuckSince = 0; videoTrouble(s, `stall @${v.currentTime.toFixed(2)}s rs${v.readyState}`) }
}, 500)
// 點選反應的影片先讀進記憶體（待機播起來以後、每個角色一次）：第一次點她也不用臨時讀檔案
let videoPrefetched = null
function prefetchVideos() {
  const c = char()
  if (!c?.videos || videoPrefetched === c) return
  videoPrefetched = c
  setTimeout(() => {
    for (const p of CLICK_POSES) for (const n of c.animations?.[p]?.sheets || []) if (c.videos[n]) loadVideo(c.videos[n], () => {}, () => {}, true)
  }, 1500)
}
