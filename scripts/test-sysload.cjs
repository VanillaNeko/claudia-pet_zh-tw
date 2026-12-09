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
assert.equal(SysLoad.text(SysLoad.rows(42, 71)), 'CPU 42% ｜ RAM 71%');
assert.deepEqual(SysLoad.rows(10, 20, 95.4).at(-1), { key: 'disk', label: 'Disk', pct: 95, level: 'low' });
assert.equal(SysLoad.text(SysLoad.rows(42, 71, 80)), 'CPU 42% ｜ RAM 71% ｜ Disk 80%');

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
assert.equal(SysLoad.text(SysLoad.lines(5, 6, 3, 1228.8, 85)[1]), 'Disk 3% ｜ Net ↓1.2MB ↑85KB');
console.log('PASS: sys load (rows, lines, speed, level, hot watch hold/hysteresis/cooldown)');
