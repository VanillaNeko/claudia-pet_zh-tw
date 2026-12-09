// 額度按當前時間重算（QuotaBars.fresh）：過了重置時間算滿、太久沒更新標出多久前，以及在頁面裡畫出來不頂走人物。
// 頁面部分需要 Playwright（NODE_PATH 可指向自帶執行時的 node_modules）和 Microsoft Edge。
const fs = require('fs');
const path = require('path');
const { pathToFileURL } = require('url');
const assert = require('assert/strict');
const QuotaBars = require('../web/quota-bars.js');
const root = path.resolve(__dirname, '..');

const now = 1_800_000_000;
const sample = {
  text: '5小時 剩餘 93% ｜ 本週 剩餘 36% · 06:00 重置', low: false,
  bars: [{ label: '5小時', left: .93, reset: now + 14000 }, { label: '本週', left: .36, reset: now + 7200 }],
};

// 剛寫的：數字照舊，不加備註
let q = QuotaBars.fresh(sample, now, now - 60);
assert.match(q.text, /^5hr 已用 7% ｜ 7d 已用 64% · \d{1,2}:\d\d 重置$/);   // 照 Claude 的樣子顯示用了多少
assert.match(q.line, /^5hr 7% \d{1,2}:\d\d ｜ 7d 64% \d{1,2}:\d\d$/);   // 併成一行：照額度條每格寫（名字、已用、重置時間）
assert.equal(q.note, undefined);
assert.equal(q.low, false);

// 本週過了重置時間：本週算滿、標已重置；重置時間改標在剩下的 5 小時視窗上
q = QuotaBars.fresh(sample, now + 7300, now - 60);
assert.match(q.text, /^5hr 已用 7% · \d{1,2}:\d\d 重置 ｜ 7d 已重置$/);
assert.match(q.line, /^5hr 7% \d{1,2}:\d\d ｜ 7d 0% 已重置$/);
assert.equal(q.bars[1].left, 1);
assert.equal(q.bars[1].resetDone, true);
const rows = QuotaBars.of(q, now + 7300).rows;
assert.deepEqual(rows.map(r => [r.pct, r.when]).at(-1), [0, '已重置']);   // 過了重置時間：已用 0%

// 全部過了重置時間
q = QuotaBars.fresh(sample, now + 15000, now);
assert.equal(q.text, '5hr 已重置 ｜ 7d 已重置');
assert.equal(q.line, '5hr 0% 已重置 ｜ 7d 0% 已重置');
assert.equal(q.low, false);

// 快用完：剩餘 ≤ 10% 算緊張；那個視窗一重置就不再緊張
const tight = { text: 'x', low: true, bars: [{ label: '5小時', left: .08, reset: now + 600 }, { label: '本週', left: .5, reset: now + 86400 * 3 }] };
assert.equal(QuotaBars.fresh(tight, now, now).low, true);
assert.equal(QuotaBars.fresh(tight, now + 700, now).low, false);
assert.match(QuotaBars.fresh(tight, now + 700, now).text, /7d 已用 50% · (Sun|Mon|Tue|Wed|Thu|Fri|Sat)\. 重置$/);   // 7 天內：英文星期縮寫
assert.match(QuotaBars.fresh(tight, now + 700, now).line, /7d 50% (Sun|Mon|Tue|Wed|Thu|Fri|Sat)\.$/);

// 資料舊了不另標「多久前的資料」（2026-12-09 拿掉）
assert.equal(QuotaBars.fresh(sample, now, now - 3600).note, undefined);
// 沒有 bars 的舊資料：原樣
assert.deepEqual(QuotaBars.fresh({ text: 'a' }, now, now - 3600), { text: 'a' });
assert.equal(QuotaBars.fresh(null, now, now), null);
// 額度條按已用填充：剩餘 93% → 條 7%，緊張（已用 ≥ 90%）的那一行標 low；過了重置算 0%
const usedRows = QuotaBars.of({ text: 'x', bars: [{ label: '5小時', left: .93, reset: now + 600 }, { label: '本週', left: .08 }] }, now).rows;
assert.deepEqual(usedRows.map(r => [r.pct, r.level]), [[7, 'ok'], [92, 'low']]);
assert.equal(QuotaBars.of({ text: 'x', bars: [{ label: '5小時', left: .2, reset: now - 1 }] }, now).rows[0].pct, 0);
// 舊外掛寫的「剩餘」文字也換算成已用，新的「已用」原樣
assert.deepEqual(QuotaBars.of({ text: '5小時 剩餘 71% · 00:20 重置 ｜ 本週 已用 4%' }, now).rows.map(r => r.pct), [29, 4]);
console.log('PASS: quota fresh (reset passed, low recompute, no stale note, used-percent bars)');

(async () => {
  let chromium;
  try { ({ chromium } = require('playwright')); } catch { console.log('SKIP: page checks (no Playwright)'); return; }
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    await page.addInitScript(() => { window.chrome = { webview: { postMessage() {} } }; });
    await page.goto(pathToFileURL(path.join(root, 'web/index.html')).href);
    const info = JSON.parse(fs.readFileSync(path.join(root, 'characters/claude/character.json'), 'utf8'));
    info.poses = {};
    for (const file of fs.readdirSync(path.join(root, 'characters/claude')).filter(f => f.endsWith('.webp'))) {
      const key = file.replace('.webp', '').split('-')[0];
      (info.poses[key] ||= []).push(pathToFileURL(path.join(root, 'characters/claude', file)).href);
    }
    info.sheets = {};
    for (const file of fs.readdirSync(path.join(root, 'characters/claude/anim')).filter(f => f.endsWith('.webp')))
      info.sheets[file.replace('.webp', '')] = pathToFileURL(path.join(root, 'characters/claude/anim', file)).href;
    info.videos = {};   // 2026-11-27 起 Claude 角色的動畫只有影片
    for (const file of fs.readdirSync(path.join(root, 'characters/claude/anim')).filter(f => f.endsWith('.webm')))
      info.videos[file.replace('.webm', '')] = pathToFileURL(path.join(root, 'characters/claude/anim', file)).href;
    await page.setViewportSize({ width: 380, height: 362 });
    await page.evaluate(info => { init({ characters: { claude: info } }); setCharacter('claude', true); }, info);
    await page.waitForTimeout(400);

    // 人物位置看 #stage 的佈局位置（offsetTop 不受 transform 動畫影響）
    const show = (style, ageMin, resetIn) => page.evaluate(([style, ageMin, resetIn]) => {
      const t = Date.now() / 1000;
      setQuotaStyle(style);
      setQuota('claude', { text: '5小時 剩餘 93% ｜ 本週 剩餘 36% · 06:00 重置', low: false,
        bars: [{ label: '5小時', left: .93, reset: t + 3600 }, { label: '本週', left: .36, reset: t + resetIn }] }, t - ageMin * 60);
      return { text: document.getElementById('quota').innerText, foot: document.getElementById('foot').offsetHeight, bodyTop: document.getElementById('stage').offsetTop };
    }, [style, ageMin, resetIn]);

    for (const style of ['text', 'bars']) {
      const freshView = await show(style, 1, 7200);
      assert.doesNotMatch(freshView.text, /前的資料/, style);
      const stale = await show(style, 90, 7200);
      assert.doesNotMatch(stale.text, /前的資料/, style);   // 舊資料也不標
      assert.equal(stale.bodyTop, freshView.bodyTop, `${style}: old data must not push the character`);
      const reset = await show(style, 90, -10);
      assert.match(reset.text, /已重置/, style);
      assert.doesNotMatch(reset.text, /36%/, style);
      console.log(`  ${style}: foot ${freshView.foot}px`);
    }

    // 每分鐘重算：資料不變，時間一過就自動變成已重置
    await page.evaluate(() => {
      const t = Date.now() / 1000;
      setQuotaStyle('text');
      setQuota('claude', { text: 'x', bars: [{ label: '本週', left: .36, reset: t + 1 }] }, t);
    });
    assert.match(await page.locator('#quota').innerText(), /7d 64%/);
    await page.waitForTimeout(1500);
    await page.evaluate(() => applyQuota('claude'));   // 等同定時器那一下
    assert.match(await page.locator('#quota').innerText(), /7d 0% 已重置/);

    // 換成別的模型：外掛寫空額度（register.ts 的 NO_QUOTA），舊數字和緊張都清掉，兩種樣式都不畫東西
    for (const style of ['text', 'bars']) {
      const cleared = await page.evaluate(style => {
        const t = Date.now() / 1000;
        setQuotaStyle(style);
        setQuota('claude', { text: '5小時 已用 95%', low: true, bars: [{ label: '5小時', left: .05, reset: t + 3600 }] }, t);
        const before = document.getElementById('quota').innerText;
        setQuota('claude', { text: '', low: false, bars: [] }, t);
        return { before, after: document.getElementById('quota').innerText, low: !!quota.claude?.low, tier: quotaTier(quota.claude) };
      }, style);
      assert.match(cleared.before, /95%/, style);
      assert.equal(cleared.after.trim(), '', style);
      assert.equal(cleared.low, false, style);
      assert.equal(cleared.tier, null, style);
    }
    assert.deepEqual(errors, []);
    console.log('PASS: quota page (text/bars no stale note, reset passed, re-evaluate)');
  } finally {
    await browser.close();
  }
})().catch(e => { console.error(e); process.exitCode = 1; });
