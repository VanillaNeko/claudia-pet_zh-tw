// 電腦負載（web/sys-load.js）：兩格的數字和緊張標記、CPU 持續很忙的判斷（要連續、有回差、有冷卻）。
const assert = require('assert/strict');
const SysLoad = require('../web/sys-load.js');

// 三格：取整、夾在 0..100；≥ 90 算緊張；沒數字的那格不畫
assert.deepEqual(SysLoad.rows(42.4, 90), [
  { key: 'cpu', label: 'CPU', pct: 42, level: 'ok' },
  { key: 'mem', label: 'RAM', pct: 90, level: 'low' },
]);
assert.deepEqual(SysLoad.rows(null, 120).map(r => [r.key, r.pct]), [['mem', 100]]);   // CPU 第一秒還沒得比
assert.deepEqual(SysLoad.rows(-3, undefined).map(r => [r.key, r.pct]), [['cpu', 0]]);
assert.deepEqual(SysLoad.rows(null, null), []);
assert.deepEqual(SysLoad.rows(10, 20, 95.4).at(-1), { key: 'disk', label: 'Disk', pct: 95, level: 'low' });

// 很忙：≥ 90 連續 10 秒才算；外殼數字不變就不送，所以按時間算
const w = new SysLoad.HotWatch();
w.update(95, 0);
assert.equal(w.due(9_999), false);
assert.equal(w.due(10_000), true);
// 在 80..90 之間來回跳不重新計時（回差）；掉到 80 以下才重來
const h = new SysLoad.HotWatch();
h.update(92, 0); h.update(85, 4_000); h.update(91, 6_000);
assert.equal(h.due(10_000), true);
h.update(70, 11_000);
assert.equal(h.due(30_000), false);
h.update(95, 30_000);
assert.equal(h.due(39_000), false);
assert.equal(h.due(40_000), true);
// 只升到 85（沒過 90）：不算
const m = new SysLoad.HotWatch();
m.update(85, 0);
assert.equal(m.due(60_000), false);
// 說過一次：10 分鐘內不再說，之後還忙就再說
w.fired(10_000);
assert.equal(w.due(11_000), false);
assert.equal(w.due(10_000 + 10 * 60_000), true);
// 關掉 / 沒數字：清掉計時
w.update(null, 700_000);
assert.equal(w.due(800_000), false);
w.update(99, 800_000); w.reset();
assert.equal(w.due(900_000), false);

// 兩行：CPU / 記憶體、系統碟 / 網路；網路是速度（KB/s 進來），只寫數字、不寫「/s」
assert.deepEqual(SysLoad.lines(1, 2, 3, 10, 20).map(l => l.map(r => r.key)), [['cpu', 'mem'], ['disk', 'net']]);
assert.deepEqual(SysLoad.lines(1, 2, null, null, null).map(l => l.map(r => r.key)), [['cpu', 'mem']]);
assert.deepEqual(SysLoad.lines(null, null, null, 0, 0).map(l => l.map(r => r.key)), [['net']]);
assert.deepEqual(SysLoad.lines(null, null, null, null, null), []);
assert.deepEqual([0, 85.4, 999, 1000, 1228.8, 10240, 1048576 * 1.5].map(SysLoad.speed), ['0KB', '85KB', '999KB', '1.0MB', '1.2MB', '10MB', '1.5GB']);
assert.deepEqual(SysLoad.lines(5, 6, 3, 1228.8, 85)[1], [{ key: 'disk', label: 'Disk', pct: 3, level: 'ok' }, { key: 'net', label: 'Net', down: '1.2MB', up: '85KB' }]);
console.log('PASS: sys load (rows, lines, speed, level, hot watch hold/hysteresis/cooldown)');

// 頁面：只是數字變了就原地改（元素不重建、不重報能點的區域），格子多了少了才重建
(async () => {
  let chromium;
  try { ({ chromium } = require('playwright')); } catch { console.log('SKIP: page checks (no Playwright)'); return; }
  const path = require('path'), { pathToFileURL } = require('url');
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 380, height: 362 } });
    const errors = []; page.on('pageerror', e => errors.push(e.message));
    await page.goto(pathToFileURL(path.resolve(__dirname, '../web/index.html')).href);
    const r = await page.evaluate(() => {
      const el = $('sysload'), html = () => el.innerHTML;
      const fresh = (...a) => { const d = document.createElement('div'); SysLoad.render(d, SysLoad.lines(...a)); return d.innerHTML; };
      const out = {};
      setSysLoadMode(true); setSysLoad(10, 20, 3, 5, 6);
      const nodes = [...el.querySelectorAll('*')];
      let quotaRedraws = 0; const old = renderQuota; renderQuota = () => { quotaRedraws++; old(); };
      setSysLoad(95, 21, 4, 1228.8, 85);
      out.kept = [...el.querySelectorAll('*')].every((n, i) => n === nodes[i]);
      out.same = html() === fresh(95, 21, 4, 1228.8, 85);
      out.low = !!el.querySelector('.cpu.low'); out.redraws = quotaRedraws;
      setSysLoad(10, 21, 4, 5, 6); out.back = html() === fresh(10, 21, 4, 5, 6);
      setSysLoad(10, 21, null, 5, 6); out.lessCells = el.querySelectorAll('.sl').length; out.redrawsAfter = quotaRedraws;
      setSysLoadMode(false); out.off = [el.children.length, el.className];
      setSysLoadMode(true); setSysLoad(1, 2, 3, 4, 5); out.again = el.querySelectorAll('.sl').length; out.cls = el.className;
      return out;
    });
    assert.deepEqual(r, { kept: true, same: true, low: true, redraws: 0, back: true, lessCells: 3, redrawsAfter: 1, off: [0, ''], again: 4, cls: 'bars' });
    assert.deepEqual(errors, []);
    console.log('PASS: sys load page (numbers update in place, cells rebuild only when they change)');
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
