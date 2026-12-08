// 補幀翻頁（character.json 的 frames）：幀圖都在、按順序翻、停在最後一張、換姿態即停、減少動畫只顯示第一張、
// 8 秒隨機換圖不插手、碰邊整套播完回到待機。需要 Playwright（NODE_PATH 可指向自帶執行時的 node_modules）和 Microsoft Edge。
const { chromium } = require('playwright');
const fs = require('fs'), path = require('path'), assert = require('assert/strict');
const { pathToFileURL } = require('url');
const dir = path.resolve(__dirname, '../characters/claude');
const info = JSON.parse(fs.readFileSync(path.join(dir, 'character.json'), 'utf8'));

// 靜態檢查：每個圖名都有檔案，姿態歸類（檔名 - 之前）和 frames 的鍵一致，時長個數對得上
for (const [pose, f] of Object.entries(info.frames)) {
  assert.ok(f.seq.length >= 2, `${pose}: frames need at least two images`);
  assert.ok(f.ms.length === f.seq.length - 1 || (f.loop && f.ms.length === f.seq.length), `${pose}: ms count`);
  for (const name of f.seq) {
    assert.ok(fs.existsSync(path.join(dir, name + '.webp')), `${pose}: missing ${name}.webp`);
    assert.equal(name.split('-')[0], pose, `${name} would not be grouped under ${pose}`);
  }
}
// 碰邊每段停留要夠翻完
const Tumble = require('../web/tumble.js');
for (const steps of Object.values(Tumble.STEPS)) for (const [pose, ms] of steps) {
  const f = info.frames[pose]; if (!f) continue;
  const total = f.ms.reduce((a, b) => a + b, 0);
  assert.ok(ms >= total + 300, `${pose}: step ${ms} ms leaves under 300 ms on the last frame (${total})`);
}
console.log('PASS: frames config (files, grouping, timings vs tumble steps)');

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    for (const reduced of [false, true]) {
      const page = await browser.newPage({ viewport: { width: 380, height: 362 }, reducedMotion: reduced ? 'reduce' : 'no-preference' });
      const errors = [];
      page.on('pageerror', e => errors.push(e.message));
      await page.goto(pathToFileURL(path.resolve(__dirname, '../web/index.html')).href);
      const m = JSON.parse(JSON.stringify(info)); m.poses = {};
      for (const file of fs.readdirSync(dir).filter(f => f.endsWith('.webp'))) {
        const key = file.replace('.webp', '').split('-')[0];
        (m.poses[key] ||= []).push(pathToFileURL(path.join(dir, file)).href);
      }
      m.sheets = {};
      for (const file of fs.readdirSync(path.join(dir, 'anim')).filter(f => f.endsWith('.webp')))
        m.sheets[file.replace('.webp', '')] = pathToFileURL(path.join(dir, 'anim', file)).href;
      m.videos = {};   // 2026-11-27 起 Claude 角色的動畫只有影片
      for (const file of fs.readdirSync(path.join(dir, 'anim')).filter(f => f.endsWith('.webm')))
        m.videos[file.replace('.webm', '')] = pathToFileURL(path.join(dir, 'anim', file)).href;
      await page.evaluate(m => { init({ characters: { claude: m } }); setCharacter('claude', true); setBehavior({ idleEnabled: false, clickBounce: false }) }, m);
      await page.waitForTimeout(500);
      // 記下每次換圖
      await page.evaluate(() => {
        window.shown = []
        const orig = showImage
        showImage = (url, instant) => { window.shown.push([decodeURIComponent(url).split('/').pop().replace('.webp', ''), Math.round(performance.now())]); return orig(url, instant) }
      });
      const shown = () => page.evaluate(() => window.shown.map(s => s[0]));
      const clear = () => page.evaluate(() => { window.shown = [] });

      await clear();
      await page.evaluate(() => setPose('fallen'));
      if (reduced) {
        await page.waitForTimeout(1500);
        // 減少動畫時照樣翻頁（Linux 桌面關掉 GTK 動畫時 WebKitGTK 會報減少動畫，2026-11-23）
        assert.deepEqual(await shown(), ['fallen-1', 'fallen', 'fallen-m1', 'fallen-2'], 'reduced motion: frames still flip');
      } else {
        assert.equal(await page.evaluate(() => document.documentElement.classList.contains('flipping')), true);
        await page.waitForTimeout(1500);
        const log = await page.evaluate(() => window.shown);
        assert.deepEqual(log.map(s => s[0]), ['fallen-1', 'fallen', 'fallen-m1', 'fallen-2'], 'fallen frames in order');
        const gaps = log.slice(1).map((s, i) => s[1] - log[i][1]);
        assert.ok(Math.abs(gaps[0] - 300) < 120 && Math.abs(gaps[1] - 700) < 150 && Math.abs(gaps[2] - 200) < 120, `fallen frame timing ${gaps}`);
        // 換幀不留重影：任何時刻最多一張圖不透明度在 0 和 1 之間
        await page.evaluate(() => setPose('idle'));
        await page.waitForTimeout(500);
        const ghost = await page.evaluate(async () => {
          setPose('fallen'); let worst = 0
          for (const t0 = performance.now(); performance.now() - t0 < 1400;) {
            await new Promise(r => requestAnimationFrame(r))
            const mid = [imgA, imgB].filter(i => { const o = +getComputedStyle(i).opacity; return o > .05 && o < .95 }).length
            worst = Math.max(worst, mid)
          }
          return worst
        });
        assert.equal(ghost, 0, 'frames cross-faded during flip (ghosting)');
        await page.waitForTimeout(1200);
        await clear();
        // 停在最後一張：再等也不換
        await page.waitForTimeout(1200);
        assert.equal((await shown()).length, 0, 'last frame held');
        // 8 秒隨機換圖不插手
        await page.evaluate(() => { poseSince = Date.now() - 20000 });
        await page.waitForTimeout(2300);
        assert.equal((await shown()).length, 0, 'random 8 s switcher skipped a flip pose');
        // 換姿態立刻停翻頁
        await clear();
        await page.evaluate(() => setPose('bonk'));
        await page.waitForTimeout(200);
        await page.evaluate(() => setPose('stagger'));
        await page.waitForTimeout(1300);
        assert.deepEqual(await shown(), ['bonk', 'stagger', 'stagger-m1', 'stagger-2', 'stagger-m2', 'stagger-3'], 'switching pose stopped the bonk flip');
        assert.equal(await page.evaluate(() => getComputedStyle(active).transitionDuration), '0s', 'flip frames cut without cross-fade');
        await page.evaluate(() => setPose('idle'));
        assert.equal(await page.evaluate(() => document.documentElement.classList.contains('flipping')), false);

        // 迴圈翻頁原來用派任務測；2026-11-23 派任務換成動畫後，已經沒有迴圈翻頁的姿態了，這段刪掉
        // 碰邊整套：碰底邊、抽中搖晃 → 站不穩三張 → 趴地兩張 → 直接站回待機（不演爬起）
        await clear();
        await page.evaluate(() => { tumblePolicy.hits = 6; tumblePolicy.throwStarted(); tumblePolicy.random = (r => () => r.shift() ?? .5)([0, .9]) });
        await page.evaluate(() => { setMotionActive(true); tumbleHit({ edge: 'bottom', impactY: 900, phase: 'fly' }); setMotionActive(false) });
        await page.waitForFunction(() => pose === 'idle' && !tumble, null, { timeout: 8000 });
        const seq = (await shown()).filter((s, i, a) => s !== a[i - 1]);
        assert.deepEqual(seq.slice(0, 8), ['stagger', 'stagger-m1', 'stagger-2', 'stagger-m2', 'stagger-3', 'faceplant', 'faceplant-m1', 'faceplant-2'], `tumble frames ${seq}`);
        assert.ok(!seq.some(s => s.startsWith('getup')), 'no getup frames any more');
        // 站起來的伸展等站著的那段顯示出來才做（2026-11-27），最多等 0.35 秒
        await page.waitForFunction(() => $('impact').getAnimations().length > 0, null, { timeout: 1000 });
        // 飛行中撞頭：第一張停到飛行結束，停穩後才往後翻
        await page.waitForTimeout(800); await clear();
        await page.evaluate(() => { tumblePolicy.hits = 6; tumblePolicy.throwStarted(); tumblePolicy.random = () => 0; setMotionActive(true); tumbleHit({ edge: 'top', impactY: 900, phase: 'fly' }) });
        await page.waitForTimeout(1500);
        assert.deepEqual(await shown(), ['bonk'], 'bonk first frame held while still flying');
        await page.evaluate(() => setMotionActive(false));
        await page.waitForTimeout(1500);
        assert.deepEqual((await shown()).filter((s, i, a) => s !== a[i - 1]).slice(0, 6), ['bonk', 'bonk-m0', 'bonk-m1', 'bonk-2', 'bonk-m2', 'bonk-3'], 'bonk flips on after landing');
        // 還沒到地上時點她（2026-11-27 使用者定）：踉蹌時點 → 一趴下就扶，不等趴滿 1.7 秒；飛著撞頭時點 → 一落地就回去
        await page.waitForTimeout(2500); await clear();
        await page.evaluate(() => { tumblePolicy.hits = 6; tumblePolicy.throwStarted(); tumblePolicy.random = (r => () => r.shift() ?? .5)([0, .9]) });
        await page.evaluate(() => { setMotionActive(true); tumbleHit({ edge: 'bottom', impactY: 900, phase: 'fly' }); setMotionActive(false) });
        const helped = await page.evaluate(async () => {
          handleClick('pat')
          const t0 = performance.now(), wanted = !!tumble?.helpWanted, during = pose
          while (tumble && performance.now() - t0 < 5000) await new Promise(r => setTimeout(r, 20))
          return { wanted, during, ms: performance.now() - t0, pose }
        });
        assert.equal(helped.during, 'stagger'); assert.ok(helped.wanted, 'click while staggering is remembered');
        assert.ok(helped.ms < 2300, `helped up soon after lying down (${Math.round(helped.ms)} ms)`);
        assert.ok((await shown()).includes('faceplant'), 'she still lies down before being helped up');
        await page.waitForTimeout(800); await clear();
        const bonkHelp = await page.evaluate(() => {
          tumblePolicy.hits = 6; tumblePolicy.throwStarted(); tumblePolicy.random = () => 0
          setMotionActive(true); tumbleHit({ edge: 'top', impactY: 900, phase: 'fly' })
          handleClick('pat'); const still = !!tumble
          setMotionActive(false)
          return { still, after: !!tumble }
        });
        assert.deepEqual(bonkHelp, { still: true, after: false }, 'bonk clicked mid-flight ends as soon as she lands');
      }
      assert.deepEqual(errors, []);
      await page.close();
    }
    console.log('PASS: flip playback (order, timing, hold, pose switch, reduced motion, random switcher, full tumble)');
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
