// Requires Playwright (NODE_PATH may point to the bundled runtime's node_modules).
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');
const { pathToFileURL } = require('url');
const assert = require('assert/strict');
const root = path.resolve(__dirname, '..');
(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    await page.addInitScript(() => {
      window.messages = [];
      window.chrome = { webview: { postMessage: m => window.messages.push(m) } };
    });
    await page.goto(pathToFileURL(path.join(root, 'web/settings.html')).href);
    const state = { version: 'test', size: 1, textSize: 1, textLinked: true, physicsEnabled: true,
      idleEnabled: true, idleFrequency: 'normal',
      clickBounce: true,
      notifyResults: true, notifyWaiting: true, notifyBackgroundOnly: true,
      ceilingBounce: true, physics: { gravity: 1400, throwPower: 1, restitution: .72, groundFriction: 3, elasticity: .12 },
      physicsRanges: JSON.parse(fs.readFileSync(path.join(root, 'web/physics.json'), 'utf8')) };
    await page.evaluate(s => { setState(s); showTab('physics'); }, state);
    for (const width of [388, 420, 528, 760]) {
      await page.setViewportSize({ width, height: 660 });
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false, `overflow at ${width}`);
      assert.equal(await page.locator('[data-physics]:visible').count(), 5);
    }
    await page.locator('#restitution').fill('0.85');
    await page.locator('#restitution').dispatchEvent('change');
    assert.ok(await page.evaluate(() => messages.some(m => m.key === 'restitution' && m.value === .85)));
    await page.evaluate(s => setState({ ...s, physicsEnabled: false }), state);
    assert.equal(await page.locator('#gravity').isDisabled(), true);
    await page.locator('#resetPhysics').click();
    assert.ok(await page.evaluate(() => messages.some(m => m.cmd === 'resetPhysics')));
    await page.setViewportSize({ width: 528, height: 760 });
    await page.evaluate(s => setState(s), state);
    await page.screenshot({ path: path.join(root, 'build/physics-settings.png'), fullPage: true });
    await page.emulateMedia({ colorScheme: 'dark' });
    await page.screenshot({ path: path.join(root, 'build/physics-settings-dark.png'), fullPage: true });
    // 2026-11-27 重排成 6 頁：額度並進外觀、日常並進互動；舊名字（記住的上次那頁）換到新位置
    assert.deepEqual(await page.evaluate(() => [...document.querySelectorAll('#tabs button')].map(b => b.dataset.tab)), ['look', 'physics', 'pets', 'claude', 'general', 'about']);
    assert.deepEqual(await page.evaluate(() => ['quota', 'daily', 'nope'].map(t => { showTab(t); return document.querySelector('#tabs .on').dataset.tab })), ['look', 'physics', 'look']);
    // 多開：每隻一格；「待在桌面上時」所有桌寵共用（2026-11-27），單獨一行放在名單外面，別的頁看不到它
    await page.evaluate(s => { setState({ ...s, deskLayer: 'yield', pets: [{ id: 'main', index: 1, self: true, name: 'claudia', mode: 'claude' }, { id: 'p2', index: 2, name: '', mode: 'desktop' }], maxPets: 5 }); showTab('pets') }, state);
    assert.equal(await page.locator('#deskLayer').isVisible(), true);
    assert.equal(await page.evaluate(() => !!deskLayerSeg.closest('.pet-row')), false, 'desk layer is shared and must sit outside the pet rows');
    // 重新整理好幾次（加一隻、送走兩隻）：列表要跟著變，共用的層級選中狀態跟著最新的（2026-11-27：第二次重新整理起整頁出錯、列表卡住）
    const petRows = () => page.evaluate(() => [...document.querySelectorAll('#pets .pet-row')].map(r => r.dataset.pet))
    const two = [{ id: 'main', index: 1, self: true, name: 'claudia', mode: 'claude' }, { id: 'p2', index: 2, name: '', mode: 'desktop' }]
    await page.evaluate(([s, pets]) => setState({ ...s, deskLayer: 'yield', pets, maxPets: 5 }), [state, [...two, { id: 'p3', index: 3, name: '', mode: 'desktop', online: false }]])
    assert.deepEqual(await petRows(), ['main', 'p2', 'p3'])
    assert.ok((await page.locator('.pet-row[data-pet="p3"]').textContent()).includes('還在出來的路上'))
    assert.equal(await page.locator('.pet-row[data-pet="p3"] .seg .on').textContent(), '桌面上', 'a pet added to the desktop shows the desktop before it reports in')
    await page.evaluate(([s, pets]) => setState({ ...s, deskLayer: 'top', pets, maxPets: 5 }), [state, two.slice(0, 1)])
    assert.deepEqual(await petRows(), ['main'])
    assert.equal(await page.evaluate(() => deskLayerSeg.querySelector('.on')?.dataset.v), 'top', 'desk layer must follow later states')
    await page.evaluate(s => setState({ ...s, pets: [{ id: 'p2', index: 1, self: true, name: '', mode: 'claude' }] }), state)
    assert.deepEqual(await petRows(), ['p2'])
    await page.evaluate(() => showTab('look'));
    assert.equal(await page.locator('#deskLayer').isVisible(), false);
    for (const tab of ['look','pets','claude','general']) {
      await page.evaluate(tab => showTab(tab), tab);
      for (const width of [388,528]) {
        await page.setViewportSize({width,height:760});
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false, `${tab} overflow at ${width}`);
      }
      await page.screenshot({path:path.join(root,`build/${tab}-settings.png`),fullPage:true});
    }
    // 天氣的位置（2026-12-12）：貼座標直接設定，打城市名送去搜尋，結果帶縣市和國家、點一個就設定，「用 IP 判斷」改回自動
    await page.evaluate(s => { setState({ ...s, weather: true, weatherPlace: { manual: false, detected: 'Taipei, Taiwan', search: null } }); showTab('physics'); messages.length = 0 }, state);
    assert.match(await page.locator('#wxPlaceNote').textContent(), /按 IP 判斷（現在判斷是 Taipei, Taiwan）/);
    assert.equal(await page.locator('#wxPlaceAuto').isDisabled(), true);
    await page.fill('#wxPlaceQ', '24.8138， 120.9675'); await page.press('#wxPlaceQ', 'Enter');
    assert.deepEqual(await page.evaluate(() => messages.at(-1)), { cmd: 'set', key: 'weatherPlace', value: JSON.stringify({ name: '24.814, 120.968', lat: 24.8138, lon: 120.9675 }) });
    await page.fill('#wxPlaceQ', '91, 10'); await page.click('#wxPlaceFind');
    assert.equal(await page.evaluate(() => messages.at(-1).key), 'weatherPlace', 'out-of-range coordinates are not sent');
    await page.fill('#wxPlaceQ', 'Hsinchu'); await page.click('#wxPlaceFind');
    assert.deepEqual(await page.evaluate(() => messages.at(-1)), { cmd: 'weatherSearch', q: 'Hsinchu' });
    await page.evaluate(s => setState({ ...s, weather: true, weatherPlace: { manual: true, name: '新竹市', search: { q: 'Hsinchu', results: [
      { name: '新竹市', label: '新竹市 · 台湾', lat: 24.80361, lon: 120.96861 }, { name: '新竹縣', label: '新竹縣 · 台湾', lat: 24.7, lon: 121.1 }] } } }), state);
    assert.match(await page.locator('#wxPlaceNote').textContent(), /手動指定：新竹市/);
    assert.deepEqual(await page.locator('#wxPlaceResults button').allTextContents(), ['新竹市 · 台湾（24.80, 120.97）', '新竹縣 · 台湾（24.70, 121.10）']);
    for (const width of [388, 528]) {
      await page.setViewportSize({ width, height: 760 });
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false, `weather place overflow at ${width}`);
    }
    await page.screenshot({ path: path.join(root, 'build/weather-place-settings.png'), fullPage: true });
    await page.locator('#wxPlaceResults button').first().click();
    assert.deepEqual(JSON.parse(await page.evaluate(() => messages.at(-1).value)), { name: '新竹市', lat: 24.80361, lon: 120.96861 });
    await page.click('#wxPlaceAuto');
    assert.deepEqual(await page.evaluate(() => messages.at(-1)), { cmd: 'set', key: 'weatherPlace', value: '' });
    await page.evaluate(s => setState(s), state);
    await page.evaluate(() => showTab('physics'));
    await page.locator('#idleFrequency [data-v="lively"]').click();
    assert.ok(await page.evaluate(() => messages.some(m => m.key === 'idleFrequency' && m.value === 'lively')));
    assert.equal(await page.locator('[data-idle-action]').count(), 0);
    // 檢查更新（2026-11-28）：「關於」頁顯示新版本和下載頁按鈕，「現在檢查」交給外殼，問完顯示已是最新
    await page.evaluate(s => { setState({ ...s, appVersion: '0.5.1', checkUpdates: true,
      update: { latest: '0.6.0', newer: true, url: 'https://github.com/VanillaNeko/claudia-pet_zh-tw/releases/tag/v0.6.0', checkedAt: 1764300000, checking: false } }); showTab('about') }, state);
    assert.equal(await page.locator('#openRelease').isVisible(), true, 'download button shows for a newer release');
    assert.match(await page.locator('#updateNote').textContent(), /0\.6\.0/);
    assert.equal(await page.locator('[data-key="checkUpdates"]').isChecked(), true);
    await page.evaluate(() => { messages.length = 0 });
    await page.locator('#checkNow').click();
    assert.ok(await page.evaluate(() => messages.some(m => m.cmd === 'action' && m.name === 'checkUpdate')), 'check now goes to the shell');
    assert.equal(await page.locator('#updateNote').textContent(), '正在檢查…');
    assert.equal(await page.locator('#checkNow').isDisabled(), true);
    await page.evaluate(s => setState({ ...s, appVersion: '0.5.1', update: { latest: '0.5.1', newer: false, checkedAt: 1764300100 } }), state);
    assert.match(await page.locator('#updateNote').textContent(), /已是最新/);
    assert.equal(await page.locator('#openRelease').isVisible(), false);
    assert.equal(await page.locator('#checkNow').isDisabled(), false);
    // 外殼關了檢查更新（UpdateCheck.Enabled = false）：只剩當前版本，開關、現在檢查、下載頁都不顯示
    await page.evaluate(s => setState({ ...s, appVersion: '0.5.2', update: { enabled: false, latest: '0.6.0', newer: true, checkedAt: 1764300100 } }), state);
    assert.equal(await page.locator('#currentVersion').textContent(), '0.5.2');
    for (const id of ['#updateAuto', '#checkNow', '#openRelease', '#updateNote']) assert.equal(await page.locator(id).isVisible(), false, id + ' hidden when disabled');
    await page.goto(pathToFileURL(path.join(root, 'web/index.html')).href);
    const squashTable = JSON.parse(fs.readFileSync(path.join(root, 'web/physics.json'), 'utf8')).elasticity   // 外殼隨 setBehavior 發的 Q 彈參考值、上限
    const squashRange = { squashBase: squashTable.default, squashMax: squashTable.max, squashAmount: squashTable.default }
    await page.evaluate(r => setBehavior(r), squashRange)
    const stepCounts = await page.evaluate(() => [60, 144, 240, 319].map(hz => {
      bodyNext = null;
      let count = 0;
      for (let frame = 0; frame < hz * 10; frame++)
        if (bodyTick(frame * 1000 / hz)) count++;
      bodyNext = null;
      return count;
    }));
    assert.deepEqual(stepCounts, [600, 600, 600, 600], 'body clock must average 60 steps per second across refresh rates');
    const info = JSON.parse(fs.readFileSync(path.join(root, 'characters/claude/character.json'), 'utf8'));
    info.poses = {};
    for (const file of fs.readdirSync(path.join(root, 'characters/claude')).filter(f => f.endsWith('.webp'))) {
      const key = file.replace('.webp', '').split('-')[0];
      (info.poses[key] ||= []).push(pathToFileURL(path.join(root, 'characters/claude', file)).href);
    }
    // 和外殼的清單一樣帶上動畫（被動畫替換的姿態已經沒有靜態立繪）
    info.sheets = {};
    for (const file of fs.readdirSync(path.join(root, 'characters/claude/anim')).filter(f => f.endsWith('.webp')))
      info.sheets[file.replace('.webp', '')] = pathToFileURL(path.join(root, 'characters/claude/anim', file)).href;
    info.videos = {};   // 2026-11-27 起 Claude 角色的動畫只有影片
    for (const file of fs.readdirSync(path.join(root, 'characters/claude/anim')).filter(f => f.endsWith('.webm')))
      info.videos[file.replace('.webm', '')] = pathToFileURL(path.join(root, 'characters/claude/anim', file)).href;
    await page.setViewportSize({ width: 380, height: 362 });
    await page.evaluate(info => {
      init({ characters: { claude: info } }); setCharacter('claude', true);
      setQuota('claude', { text: '5小時 剩餘 60% ｜ 本週 剩餘 70%', bars: [{ label: '5小時', left: .6 }, { label: '本週', left: .7 }] });
    }, info);
    await page.waitForTimeout(650);
    await page.waitForFunction(() => sheet?.img && document.documentElement.classList.contains('sheet-on'));   // 待機沒有靜態圖了：等待機動畫畫出來再量
    await page.waitForFunction(() => messages.some(m => m.hitRects));
    await page.evaluate(() => { messages.length = 0; say('測試點選區域'); });
    await page.waitForFunction(() => messages.at(-1)?.hitRects?.length === 3);
    await page.evaluate(() => { messages.length = 0; say(''); setShowQuota(false); });
    await page.waitForFunction(() => messages.at(-1)?.hitRects?.length === 1);
    await page.waitForTimeout(350);
    const updates = await page.evaluate(() => messages.filter(m => m.hitRects).length);
    await page.waitForTimeout(300);
    assert.equal(await page.evaluate(() => messages.filter(m => m.hitRects).length), updates, 'unchanged hit regions were resent');
    await page.evaluate(() => setShowQuota(true));
    await page.waitForFunction(() => messages.at(-1)?.hitRects?.length === 2);
    // 額度和電腦負載都關：沒有底欄，畫布矮 62，人物站在畫布底邊；再開回來底欄回到 62
    const noFoot = await page.evaluate(() => { const r = JSON.parse(setSizes(1, 1, true, false)); return { ...r, shown: getComputedStyle($('foot')).display } });
    assert.deepEqual(noFoot, { w: 380, h: 300, foot: 0, shown: 'none' }, 'foot must collapse when quota and system load are off');
    assert.deepEqual(await page.evaluate(() => JSON.parse(setSizes(1, 1.3, false, false))), { w: 380, h: 317, foot: 0 }, 'bigger text without foot');
    assert.deepEqual(await page.evaluate(() => { const r = JSON.parse(setSizes(1, 1, true, true)); return { ...r, shown: getComputedStyle($('foot')).display } }), { w: 380, h: 362, foot: 62, shown: 'flex' });
    const before = await page.locator('#quota').boundingBox();
    await page.evaluate(() => { setBehavior({ squashAmount: .25 }); landingImpact(1400) });
    await page.waitForTimeout(65);
    const after = await page.locator('#quota').boundingBox();
    assert.deepEqual(after, before, 'impact must not transform quota');
    // Q 彈只上下壓（2026-11-27 照 dsh-pet）：壓到一半時橫向不變、豎向變矮；關掉 Q 彈或幅度為 0 時落地不壓
    const mid = await page.evaluate(() => { const m = new DOMMatrix(getComputedStyle($('impact')).transform); return [m.a, m.d] });
    assert.ok(mid[0] === 1 && mid[1] < 1, `landing squash must be vertical only (${mid})`);
    await page.waitForFunction(() => !impactAnimation || impactAnimation.playState === 'finished');
    for (const b of [{ clickBounce: false }, { clickBounce: true, squashAmount: 0 }]) {
      await page.evaluate(b => { impactAnimation = null; setBehavior(b); landingImpact(3000) }, b);
      assert.equal(await page.evaluate(() => impactAnimation), null, `no landing squash with ${JSON.stringify(b)}`);
    }
    // 落地速度越快壓得越深；幅度跟點選共用
    assert.deepEqual(await page.evaluate(() => { setBehavior({ clickBounce: true, squashAmount: .12 }); return [squashDepth(landingSquash(400)) > squashDepth(landingSquash(1400)), +squashDepth(SQ_SQUASH).toFixed(2)] }), [true, .55]);
    await page.evaluate(() => { setMotionActive(true); setPose('dizzy'); });
    assert.equal(await page.locator('#body').evaluate(el => getComputedStyle(el).animationName), 'none');
    assert.equal(await page.locator('#body').evaluate(el => getComputedStyle(el).transform), 'none');
    assert.equal(await page.locator('#a').evaluate(el => getComputedStyle(el).transitionDuration), '0s');
    assert.equal(await page.locator('#body img.on').count(), 1, 'moving must show just one silhouette');
    await page.evaluate(() => setMotionActive(false));
    assert.equal(await page.locator('#body').evaluate(el => getComputedStyle(el).animationName), 'dizzy');
    await page.waitForFunction(() => bodyAnimations.size > 0);
    const frozen = await page.evaluate(() => {
      const [animation] = bodyAnimations.keys();
      setPageHidden(true);
      return animation.currentTime;
    });
    await page.waitForTimeout(150);
    assert.equal(await page.evaluate(() => bodyAnimations.size), 0, 'hidden page retained a body animation clock');
    assert.equal(await page.locator('#body').evaluate(el => el.getAnimations()[0].currentTime), frozen);
    await page.evaluate(() => setPageHidden(false));
    await page.waitForFunction(last => $('body').getAnimations()[0]?.currentTime > last, frozen);
    // Edge-hit poses: an opening move, then a loop that keeps going (they must never freeze).
    for (const [p, intro, loop] of [['bonk','bonk','wince'], ['stagger','stagger','wobble'], ['fallen','plop','breathe'], ['faceplant','flop','breathe']]) {
      await page.evaluate(p => setPose(p, true), p);
      const anim = await page.locator('#body').evaluate(el => ({ name: getComputedStyle(el).animationName, count: getComputedStyle(el).animationIterationCount }));
      assert.equal(anim.name, `${intro}, ${loop}`, p); assert.equal(anim.count, '1, infinite', p);
    }
    // 2026-11-29 Linux（Qt WebEngine）：被指令碼暫停過的 CSS 動畫在類名去掉後還留在身上，換回影片後被時間表推著一直上下抖。
    // 這裡給已取消的動畫設時間，造一個同樣留在身上的（Qt 裡不用這一步也會留下）；換掉類名後要被清掉、人不再變形
    await page.evaluate(() => setPose('stagger', true));
    await page.waitForFunction(() => bodyAnimations.size > 0);
    const stale = await page.evaluate(async () => {
      const el = $('body'), [a] = bodyAnimations.keys();
      el.className = ''; getComputedStyle(el).transform; a.currentTime = 300;
      await new Promise(r => setTimeout(r, 120));
      return { left: el.getAnimations().map(x => x.animationName), clocks: bodyAnimations.size, transform: getComputedStyle(el).transform };
    });
    assert.deepEqual(stale, { left: [], clocks: 0, transform: 'none' }, 'a body loop from the previous pose must not stay on her');
    await page.evaluate(() => {
      petMotion.begin({ id: 99, x: 600, y: 300, downX: 700, downY: 400, px: 700, py: 400, time: 0,
        enabled: true, physics: DshPhysics.DEFAULT_PHYSICS, bounds: { minX: 0, minY: 0, maxX: 1600, maxY: 900 } });
      for (let i = 1; i <= 4; i++) petMotion.pointer({ id: 99, px: 700 + 10 * i, py: 400, time: 8 * i });
    });
    await page.waitForTimeout(50);
    const release = await page.evaluate(() => {
      const p = messages.filter(m => m.motion?.id === 99).at(-1).motion;
      petMotion.end({ id: 99, x: p.x, y: p.y, time: 33 }); return p;
    });
    await page.waitForTimeout(70);
    const flight = await page.evaluate(() => messages.filter(m => m.motion?.id === 99 && m.motion.phase === 'flight').at(-1)?.motion);
    assert.ok(flight && flight.x > release.x + 8, 'real browser rAF did not fling sideways');
    assert.ok(flight.y - release.y < flight.x - release.x, 'horizontal fling fell vertically');
    await page.evaluate(() => petMotion.stop());
    await page.evaluate(() => {
      setBehavior({idleEnabled:true,idleFrequency:'lively'}); idleSettings.actions=['hum'];
      setPose('idle',true); lastActive=Date.now()-200000; idleTick();
    });
    assert.equal(await page.evaluate(()=>pose),'hum');
    await page.evaluate(() => {setBehavior({idleEnabled:false});setPose('idle',true);idleTick();});
    assert.equal(await page.evaluate(()=>pose),'idle');
    const clickStart = await page.locator('#quota').boundingBox();
    // 彈跳只有 0.22 秒：點完馬上在同一次執行裡查（原來等 80 毫秒再查，Windows 上瀏覽器一忙彈跳就演完了，三次掛兩次，2026-11-24）
    const clickState = await page.evaluate(()=>{setBehavior({clickBounce:true,idleEnabled:false});setPose('idle',true);handleClick('pat');
      const q=$('quota').getBoundingClientRect();
      return {pose,bouncing:clickSequence.busy,play:getComputedStyle($('body')).animationPlayState,quota:{x:q.x,y:q.y,width:q.width,height:q.height}};});
    assert.ok(clickState.bouncing && ['pat','pout'].includes(clickState.pose),'reaction should start alongside Q bounce');
    assert.equal(clickState.play,'paused','body sway should pause during the Q bounce');
    assert.deepEqual(clickState.quota,clickStart,'quota moved during the Q bounce');
    await page.waitForFunction(()=>!clickSequence.busy);
    assert.equal(await page.evaluate(()=>{sulking=true;coax=0;setPose('sulk',true);handleClick('pat');handleClick('pat');handleClick('pat');return pose;}),'forgiven','rapid pats no longer coax her immediately');
    await page.evaluate(()=>{handleClick('pat');shownAt=0;applyCharState('claude',{pose:'reading',event:'PreToolUse',tool:'Read',ts:Date.now()/1000});});
    await page.waitForTimeout(280);
    assert.equal(await page.evaluate(()=>pose),'reading','delayed click replaced work state');
    await page.emulateMedia({reducedMotion:'reduce'});
    await page.evaluate(()=>{handleClick('pat');});
    assert.equal(await page.evaluate(()=>clickSequence.busy),true,'Q bounce must ignore the system reduced-motion flag (Linux desktops without animations report it)');
    await page.waitForFunction(()=>!clickSequence.busy);
    await page.waitForFunction(() => active.naturalWidth > 0);
    assert.equal(await page.evaluate(() => typeof setTucked), 'undefined');
    assert.deepEqual(errors, []);
    console.log('PASS: settings layout, quota isolation, motion clarity and real browser rAF horizontal fling');
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
