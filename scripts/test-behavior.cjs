const assert = require('assert/strict');
const fs = require('fs');
const { stripTypeScriptTypes } = require('node:module');
const idle = require('../web/idle-policy.js');
const ClickSequence = require('../web/click-sequence.js');
const MotionMood = require('../web/motion-mood.js');
let settled=0, timerId=0; const moodTimers=new Map();
const mood=new MotionMood(()=>settled++,(fn,delay)=>{assert.ok(delay>=800&&delay<=1200);moodTimers.set(++timerId,fn);return timerId;},id=>moodTimers.delete(id),()=>.5);
mood.begin();mood.mark(true);assert.equal(moodTimers.size,0);mood.end();
const oldMoodTimer=moodTimers.get(mood.timer);mood.begin();oldMoodTimer();assert.equal(settled,0);
mood.end();moodTimers.get(mood.timer)();assert.equal(settled,1);assert.equal(mood.pending,true);
assert.deepEqual(mood.take(),{afterWork:true});assert.equal(mood.pending,false);
mood.begin();mood.mark();mood.end();mood.setHidden(true);assert.equal(mood.timer,null);
mood.setHidden(false);moodTimers.get(mood.timer)();assert.equal(settled,2);mood.clear();
let completed = 0, active = false; const finishes = [];
const clicks = new ClickSequence(done => { finishes.push(done); return () => {}; }, on => { active = on; });
clicks.play(() => completed++, true);
assert.equal(completed, 1, 'bounce delayed the click'); assert.equal(active, true);
clicks.play(() => completed++, true); clicks.play(() => completed++, true);
finishes[0](); assert.equal(completed,3,'rapid taps lost or duplicated their interaction effects'); assert.equal(active,true);
finishes.at(-1)(); assert.equal(completed,3,'bounce completion replayed a click'); assert.equal(active,false);
clicks.play(() => completed++,true); const canceled=finishes.at(-1); clicks.cancel(); canceled();
assert.equal(completed,4,'canceled bounce replayed a click');
clicks.play(()=>completed++,false); assert.equal(completed,5,'disabled animation delayed normal interaction');
const defaults = idle.normalize({});
const context = { pose: 'idle', quiet: 200000, available: ['hum','stretch','yawn','clawd'] };
assert.equal(idle.candidates(defaults, context).length, 4);
for (const key of ['hidden','moving','working','multi','farewell','clicking'])
  assert.deepEqual(idle.candidates(defaults, { ...context, [key]: true }), [], `idle interrupted ${key}`);
assert.deepEqual(idle.candidates(idle.normalize({ idleEnabled: false }), context), []);
// 舊設定裡存的 idleActions 不再生效：所有動作都參與
assert.equal(idle.candidates(idle.normalize({ idleActions: [] }), context).length, 4);
assert.ok(!idle.candidates(defaults, { ...context, quiet: 1000 }).includes('yawn'));
assert.ok(idle.delay(idle.normalize({idleFrequency:'quiet'}), .5) > idle.delay(defaults, .5));
assert.ok(idle.delay(idle.normalize({idleFrequency:'lively'}), .5) < idle.delay(defaults, .5));
{ // Edge hits: chance n x 50% / 7, capped at 50%; one per throw; reset after a trigger or a quiet minute.
  const Tumble = require('../web/tumble.js');
  let t = 0, rolls = [];
  const tp = new Tumble(() => rolls.length ? rolls.shift() : .99, () => t);
  assert.equal(Tumble.chance(1), .5/7); assert.equal(Tumble.chance(7), .5); assert.equal(Tumble.chance(20), .5);
  assert.equal(tp.hit('left', 199), null); assert.equal(tp.hits, 0, 'slow hit counted');
  for (let i = 1; i <= 3; i++) assert.equal(tp.hit('left', 500), null);
  assert.equal(tp.hits, 3);
  rolls = [Tumble.chance(4) - .001]; assert.equal(tp.hit('top', 500), 'bonk'); assert.equal(tp.hits, 0);
  assert.equal(tp.hit('top', 5000), null, 'second trigger in one throw'); assert.equal(tp.hits, 0);
  tp.throwStarted(); rolls = [0, .59]; assert.equal(tp.hit('bottom', 500), 'fallen');
  tp.throwStarted(); rolls = [0, .6]; assert.equal(tp.hit('bottom', 500), 'stagger');
  for (const [roll, kind] of [[.33, 'bonk'], [.34, 'fallen'], [.66, 'fallen'], [.67, 'stagger']])
    for (const side of ['left', 'right']) { tp.throwStarted(); rolls = [0, roll]; assert.equal(tp.hit(side, 500), kind, `${side} ${roll}`); }
  tp.throwStarted(); tp.hit('right', 500); tp.hit('right', 500); assert.equal(tp.hits, 2);
  t += Tumble.RESET_MS + 1; tp.hit('right', 500); assert.equal(tp.hits, 1, 'count survived a quiet minute');
  assert.deepEqual(Tumble.STEPS.stagger.map(s => s[0]), ['stagger', 'faceplant']);
}
(async () => {
  process.exitCode = 1   // 沒跑到最後（例如 hook 一直沒返回、程序提早結束）就算失敗
  const source = stripTypeScriptTypes(fs.readFileSync(require('path').join(__dirname,'../plugin/hooks/register.ts'),'utf8'));
  // Claude Code 只收字面字串的 $.env.get / $.env.set，不然整個模組載入失敗、所有 hook 都不跑（2026-12-09）
  for (const m of source.matchAll(/\$\.env\.(get|set)\(\s*([^)]*)/g))
    assert.ok(/^(['"`])[^'"`$]*\1/.test(m[2]), `$.env.${m[1]} needs a literal name: ${m[0]}`);
  const { register } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
  const handlers = {}; register((name, fn) => { handlers[name] = fn; });
  const files = new Map(); let sid = 'session-a', seenWrites = 0;
  const env = { USERPROFILE: 'TEST-HOME' };
  const engine = { env: { get: async key => env[key] },
    fs: { exists: async () => false, read: async p => { if (!files.has(p)) throw Error('missing'); return files.get(p); },
      write: async(p,s) => { if (p.endsWith('seen-plugin')) seenWrites++; files.set(p,s) } },
    session: { id: async () => sid, usage: async () => ({ rateLimits: [] }) } };
  const send = (name,e) => handlers[name](engine,e,async e => ({...e,isError:false}));
  const events = () => [...files].filter(([p]) => p.includes('claude-notify-')).flatMap(([,s]) => JSON.parse(s).events);
  const quotaPath = 'TEST-HOME\\.claudia\\state\\claude-quota.json';
  files.set(quotaPath, '{"text":"old"}');
  await send('session.start',{});
  assert.equal(files.get(quotaPath), '{"text":"old"}', 'new official session without limits cleared quota');
  env.ANTHROPIC_BASE_URL = 'https://api.anthropic.com'; await send('session.start',{});
  assert.equal(files.get(quotaPath), '{"text":"old"}', 'official base URL treated as third party');
  env.CLAUDE_CODE_USE_BEDROCK = '1'; await send('session.start',{});
  assert.equal(JSON.parse(files.get(quotaPath)).text, '', 'third-party session kept old quota');
  delete env.CLAUDE_CODE_USE_BEDROCK; delete env.ANTHROPIC_BASE_URL;
  await send('turn.complete',{ reason:'aborted' }); assert.equal(events().length,0);
  await send('session.compact',{ trigger:'manual' }); assert.equal(events().length,0);
  await send('turn.complete',{ reason:'answer' }); assert.equal(events().at(-1).kind,'complete');
  await send('classic.Notification',{ notification_type:'permission_prompt' }); assert.equal(events().at(-1).kind,'waiting');
  await send('tool.call',{ tool:'AskUserQuestion' }); assert.equal(events().at(-1).kind,'waiting');
  await send('turn.complete',{ reason:'error' }); assert.equal(events().at(-1).kind,'error');
  // 子代理還在背景跑：主對話這一輪完了也還沒輪到你，不發「完成」；它跑完、主對話被叫醒再結束一輪時才發
  { const before = events().length
    await send('tool.call',{ tool:'Read', agentId:'bg-1', file_path:'x' })
    await send('turn.complete',{ reason:'answer' }); assert.equal(events().length,before,'completed while a subagent still ran')
    await send('turn.complete',{ reason:'answer', agentId:'bg-1' }); assert.equal(events().length,before)
    await send('turn.complete',{ reason:'answer' }); assert.equal(events().length,before+1); assert.equal(events().at(-1).kind,'complete') }
  sid='session-b'; await send('turn.complete',{ reason:'answer' });
  assert.equal([...files.keys()].filter(p=>p.includes('claude-notify-')).length,2);
  for(let i=0;i<40;i++) await send('turn.complete',{ reason:'answer' });
  assert.ok([...files].filter(([p])=>p.includes('claude-notify-')).every(([,s])=>JSON.parse(s).events.length<=32));
  assert.equal(JSON.parse(files.get('TEST-HOME\\.claudia\\state\\claude-state.json')).noticeV,1);
  const prefix = 'TEST-HOME\\.claudia\\state\\';
  await Promise.all(['concurrent-a', 'concurrent/b'].map(id => {
    const sessionEngine = {...engine, session:{id:async () => id}};
    return handlers['prompt.submit'](sessionEngine, {}, async e => e);
  }));
  for (const id of ['concurrent-a', 'concurrent/b']) {
    const record = JSON.parse(files.get(prefix + 'claude-session-' + encodeURIComponent(id) + '.json'));
    assert.equal(record.sid, id);
    assert.equal(record.pose, 'listening');
  }
  // 心跳檔案（設定頁「上次收到訊息」）最多 30 秒寫一次：上面幾十次狀態寫入只寫了一次（2026-11-27）
  assert.equal(seenWrites, 1, `heartbeat written ${seenWrites} times`);
  // 氣泡說明，精簡模式（預設）：不寫指令參數、搜尋字串和關鍵字（2026-12-09）
  const { detailOf, narrationOf, redact } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
  assert.equal(detailOf('Bash', { command: 'curl -H "Authorization: Bearer sk-secret" https://x' }), '跑 curl');
  assert.equal(detailOf('Bash', { command: 'TOKEN=abc /usr/bin/git push\nsecond line' }), '跑 git');
  assert.equal(detailOf('PowerShell', { command: '& "C:\\Tools\\x.exe" --key=1' }), '跑 x.exe');
  assert.equal(detailOf('Bash', { command: 'npm test', description: 'Run tests' }), 'Run tests');
  assert.equal(detailOf('Grep', { pattern: 'password=hunter2' }), '搜尋檔案內容');
  assert.equal(detailOf('WebSearch', { query: 'my private question' }), '上網查資料');
  assert.equal(detailOf('Read', { file_path: 'C:\\a\\b\\Pet.cs' }), '讀 Pet.cs');
  assert.equal(detailOf('Read', { file_path: '\\\\server\\share\\x.txt' }), '讀 x.txt');
  assert.equal(detailOf('WebFetch', { url: 'not a url' }), '');
  assert.equal(detailOf('mcp__srv__do_thing', {}), 'srv: do_thing');
  // 完整模式：指令含參數、搜尋寫關鍵字，機密遮掉
  assert.equal(detailOf('Bash', { command: 'git status --short' }, true), '跑 git status --short');
  assert.equal(detailOf('Bash', { command: '\n  npm run build\nsecond line' }, true), '跑 npm run build …');
  assert.equal(detailOf('Bash', { command: 'npm test', description: 'Run tests' }, true), 'Run tests：npm test');
  assert.equal(detailOf('PowerShell', { description: 'List files' }, true), 'List files');
  assert.equal(detailOf('Grep', { pattern: 'detailOf', path: 'C:\\a\\plugin' }, true), '搜尋「detailOf」（plugin）');
  assert.equal(detailOf('Grep', { pattern: 'x', glob: '*.ts' }, true), '搜尋「x」（*.ts）');
  assert.equal(detailOf('Grep', {}, true), '搜尋檔案內容');
  assert.equal(detailOf('Grep', { pattern: 'password=hunter2' }, true), '搜尋「password=***」');
  assert.equal(detailOf('WebSearch', { query: 'webview2 bubble' }, true), '查「webview2 bubble」');
  assert.equal(detailOf('Bash', { command: 'x'.repeat(200) }, true).length, 80);
  const leaks = [
    ['curl -H "Authorization: Bearer abcdef123456" https://x', 'abcdef123456'],
    ['TOKEN=abc123 git push', 'abc123'],
    ['export GITHUB_TOKEN="ghp_aaaaaaaaaaaaaaaaaaaaaaaa"', 'ghp_'],
    ['$env:API_KEY = "k-1234"', 'k-1234'],
    ['mysql --password hunter2 -u root', 'hunter2'],
    ['mysql --password=hunter2', 'hunter2'],
    ['Connect -Credential $c -Token s3cr3t', 's3cr3t'],
    ['git clone https://me:pa55@github.com/x/y', 'pa55'],
    ['curl -u admin:pa55 https://x', 'pa55'],
    ['curl "https://x/api?access_token=zzz999&a=1"', 'zzz999'],
    ['echo sk-ant-api03-abcdefghijklmnopqrstuv', 'abcdefghij'],
    ['aws AKIAABCDEFGHIJKLMNOP', 'AKIAABCDEF'],
    ['jwt eyJhbGciOiJIUzI1.eyJzdWIiOiIxMjM0.SflKxwRJSMeKKF2QT4', 'SflKxwRJ'],
    ['xoxb-1234567890-abcdef', '1234567890'],
  ];
  for (const [cmd, secret] of leaks) assert.ok(!redact(cmd).includes(secret), `leaked ${secret}: ${redact(cmd)}`);
  // 不該遮的照舊
  for (const keep of ['git log --author=Takashi', 'npm run design=x', 'git show a1f2981', 'mkdir -p build/out'])
    assert.equal(redact(keep), keep);
  // 一長串沒有空白的字（hex、base64）：遮機密是同步做的，原來 O(n²)，10 萬字卡 7 秒（2026-12-12 實測）
  for (const long of ['echo ' + 'ab12'.repeat(25000), 'x'.repeat(100000), 'a_b.c-'.repeat(17000), 'https://' + 'h'.repeat(100000)]) {
    const t0 = Date.now(); redact(long); const spent = Date.now() - t0;
    assert.ok(spent < 300, `redact took ${spent} ms on ${long.length} chars`);
  }
  // Claude 呼叫工具前說的話（完整模式才用）
  assert.equal(narrationOf([{ role: 'user', text: 'hi' }, { role: 'assistant', text: '先看 **register.ts** 的 `detailOf`。\n\n第二段' }, { role: 'assistant', text: '' }]), '先看 register.ts 的 detailOf。');
  assert.equal(narrationOf([{ role: 'assistant', text: 'old' }, { role: 'user', text: '' }, { role: 'assistant', text: '' }]), '');
  assert.equal(narrationOf([]), '');
  assert.equal(narrationOf([{ role: 'assistant', text: '用 TOKEN=abc123 試試' }]), '用 TOKEN=*** 試試');
  // 看工作內容換台詞：只按指令文字分類，指令本身不寫進狀態（2026-12-09）
  const { workFlavor, mergeDay, commitCount } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
  assert.equal(workFlavor('Bash', { command: 'npm test' }, false), 'testPass');
  assert.equal(workFlavor('Bash', { command: 'npm run test -- --watch=false' }, true), 'testFail');
  assert.equal(workFlavor('Bash', { command: 'cd x && python -m pytest -q' }, false), 'testPass');
  assert.equal(workFlavor('Bash', { command: 'node scripts/test-behavior.cjs' }, true), 'testFail');
  assert.equal(workFlavor('PowerShell', { command: 'pwsh -NoProfile -File scripts/build.ps1' }, false), 'buildPass');
  assert.equal(workFlavor('Bash', { command: 'dotnet build -c Release' }, true), 'buildFail');
  assert.equal(workFlavor('Bash', { command: 'git commit -m "add tests for build"' }, false), 'commit');
  assert.equal(workFlavor('Bash', { command: 'git -C repo commit -am x && git push' }, false), 'push');
  assert.equal(workFlavor('Bash', { command: 'git commit -m x' }, true), '', 'a failed commit gets its own line');
  assert.equal(workFlavor('Bash', { command: 'git status' }, false), '');
  assert.equal(workFlavor('Bash', { command: 'cat makefile.txt' }, false), '');
  assert.equal(workFlavor('Read', { command: 'npm test' }, false), '');
  // commit 數另外數：commit 跟 push 寫在同一行時台詞說 push，commit 照樣算（2026-12-09）
  assert.equal(commitCount('Bash', { command: "git add a && git commit -q -F - <<'EOF'\nmsg\nEOF\ngit push" }), 1);
  assert.equal(commitCount('PowerShell', { command: 'git commit -m a; git -C x commit -m b' }), 2);
  assert.equal(commitCount('Bash', { command: 'git log --grep commit' }), 0);
  assert.equal(commitCount('Read', { command: 'git commit -m a' }), 0);
  {
    sid = 'stats-a'   // 新的一份 register：上面的測試在同一份裡換過工作階段，數已經攢了
    const H = {}; register((name, fn) => { H[name] = fn })
    const go = (name, e, next = async e => ({ ...e, isError: false })) => H[name](engine, e, next)
    const prefix = 'TEST-HOME\\.claudia\\state\\'
    const state = () => JSON.parse(files.get(prefix + 'claude-state.json'))
    const ymd = d => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
    const day = (d = new Date()) => JSON.parse(files.get(prefix + `claude-day-${ymd(d)}-stats-a.json`))
    const fail = async e => ({ ...e, isError: true })
    await go('prompt.submit', {})
    await go('tool.call', { tool: 'Bash', command: 'npm test' }, fail)
    assert.equal(state().flavor, 'testFail'); assert.equal(state().pose, 'oops')
    assert.ok(!files.get(prefix + 'claude-state.json').includes('npm'), 'command text leaked into the state file')
    await go('tool.call', { tool: 'Edit', file_path: 'C:\\r\\a.cs' })
    await go('tool.call', { tool: 'Edit', file_path: 'c:/r/A.cs' })     // 同一個檔案
    await go('tool.call', { tool: 'Write', file_path: 'C:\\r\\b.cs' })
    await go('tool.call', { tool: 'Edit', file_path: 'C:\\r\\c.cs' }, fail)   // 沒改成：不算
    await go('tool.call', { tool: 'Bash', command: 'git commit -m "x"' })
    assert.equal(state().flavor, 'commit')
    await go('tool.call', { tool: 'Read', file_path: 'C:\\r\\a.cs' })
    assert.equal(state().flavor, undefined)
    await go('tool.call', { tool: 'Glob', pattern: '*', agentId: 'sub1' })   // 子代理的工具也算
    await go('turn.complete', { reason: 'answer', agentId: 'sub1' })
    await go('turn.complete', { reason: 'answer', durationMs: 200_000 })
    assert.equal(state().secs, 200); assert.equal(state().pose, 'happy')
    let d = day()
    assert.deepEqual([d.turns, d.tools, d.files.length, d.commits, d.testFail, d.work, d.longest], [1, 8, 2, 1, 1, 200, 200])
    assert.ok(!JSON.stringify(d).includes('a.cs'), 'file names leaked into the day file')
    await go('prompt.submit', {})
    await go('tool.call', { tool: 'Bash', command: 'git add . && git commit -m y && git push' })
    assert.equal(state().flavor, 'push')
    await go('tool.call', { tool: 'Bash', command: 'git commit -m z' }, fail)   // 沒 commit 成：不算
    await go('turn.complete', { reason: 'answer', durationMs: 400_000 })
    assert.equal(state().pose, 'proud', 'a 5-minute turn is a big job')
    await go('turn.complete', { reason: 'answer', durationMs: 20_000 })
    assert.equal(state().secs, undefined, 'short turns carry no duration')
    // 同一個工作階段換了程序接著用：檔案裡今天的數加回來，改過的檔案去重
    const again = {}; register((name, fn) => { again[name] = fn })
    await again['tool.call'](engine, { tool: 'Edit', file_path: 'C:\\r\\a.cs' }, async e => ({ ...e, isError: false }))
    await again['turn.complete'](engine, { reason: 'answer', durationMs: 60_000 }, async e => e)
    d = day()
    assert.deepEqual([d.turns, d.tools, d.files.length, d.commits, d.work, d.longest], [4, 11, 2, 2, 680, 400])
    // 過了午夜接著用：另起一份，前一天的還在（最近 7 天要用）
    {
      const RealDate = globalThis.Date, before = day()
      globalThis.Date = class extends RealDate { constructor(...a) { a.length ? super(...a) : super(RealDate.now() + 86400_000) } }
      try { await again['turn.complete'](engine, { reason: 'answer', durationMs: 90_000 }, async e => e) } finally { globalThis.Date = RealDate }
      assert.deepEqual(day(), before, "yesterday's record was overwritten after midnight")
      const next = day(new Date(Date.now() + 86400_000))
      assert.deepEqual([next.turns, next.work], [1, 90])
    }
    // 別天的檔案不加
    assert.equal(mergeDay({ day: '2026-12-10', turns: 1, tools: 0, work: 0, longest: 0, commits: 0, testPass: 0, testFail: 0, files: [] }, d).turns, 1)
  }
  // 工作階段卡片上的專案名：只寫工作目錄的資料夾名，不寫完整路徑
  {
    const withCwd = { ...engine, session: { ...engine.session, id: async () => 'proj-a', cwd: async () => 'C:\\work\\secret\\my-proj' } }
    await handlers['prompt.submit'](withCwd, {}, async e => e)
    await handlers['tool.call'](withCwd, { tool: 'Read', file_path: 'x' }, async e => ({ ...e, isError: false }))
    const rec = JSON.parse(files.get(prefix + 'claude-session-proj-a.json'))
    assert.equal(rec.project, 'my-proj')
    assert.ok(!JSON.stringify(rec).includes('secret'), 'the full working directory leaked into the session file')
  }
  // 寫檔卡住（防毒、網路磁碟）時 hook 不能跟著卡：最多等一下就放行
  {
    const hung = { ...engine, fs: { ...engine.fs, write: () => new Promise(() => {}) } };
    const t0 = Date.now();
    await handlers['tool.call'](hung, { tool: 'Read', file_path: 'a.cs' }, async e => ({ ...e, isError: false }));
    const spent = Date.now() - t0;
    assert.ok(spent < 2000, `tool.call waited ${spent} ms on a hung write`);
  }
  // 寫檔卡得比 JOB_MS 還久、最後還是寫進去了：佇列不等它，後面的先寫好；它晚到不能把舊狀態蓋回去（2026-12-12 實測停在 listening）。
  // 另外載一份模組：上面那筆永遠卡住的寫入還掛在原來那份的佇列上
  {
    const fresh = await import('data:text/javascript;base64,' + Buffer.from(source + '\n// late-write').toString('base64'));
    const h = {}; fresh.register((name, fn) => { h[name] = fn; });
    const disk = new Map(); let stall = true;
    const slow = { ...engine, session: { ...engine.session, id: async () => 'late' },
      fs: { ...engine.fs, read: async p => { if (!disk.has(p)) throw Error('missing'); return disk.get(p) },
        write: (p, s) => {
          if (stall && p.endsWith('claude-state.json')) { stall = false; return new Promise(r => setTimeout(() => { disk.set(p, s); r() }, 5800)) }
          disk.set(p, s); return Promise.resolve()
        } } };
    await h['prompt.submit'](slow, {}, async e => e);
    await h['tool.call'](slow, { tool: 'Read', file_path: 'a.cs' }, async e => ({ ...e, isError: false }));
    await h['turn.complete'](slow, { reason: 'answer' }, async e => e);
    await new Promise(r => setTimeout(r, 6500));
    const st = JSON.parse(disk.get(prefix + 'claude-state.json'));
    assert.equal(st.event, 'Stop', `late write put back ${st.pose}/${st.event}`);
    assert.equal(JSON.parse(disk.get(prefix + 'claude-session-late.json')).event, 'Stop');
  }
  // Claude Code 載入外掛前先掃原始碼（$ 只能傳給頂層函式、$.env.get 只收字面字串……），不合規矩整個模組不載入、所有 hook 都不跑，
  // 上面的測試看不出來（2026-12-09 就這樣壞過一次）。找得到 Claude Code（PATH 裡的 claude，或 VS Code 擴充套件自帶的）就跑一次它的檢查
  {
    const { spawnSync } = require('child_process'), path = require('path'), os = require('os');
    const candidates = [process.env.CLAUDE_CLI, 'claude'];
    try {
      const ext = path.join(os.homedir(), '.vscode', 'extensions');
      for (const d of fs.readdirSync(ext).filter(d => d.startsWith('anthropic.claude-code-')).sort().reverse())
        candidates.push(path.join(ext, d, 'resources', 'native-binary', process.platform === 'win32' ? 'claude.exe' : 'claude'));
    } catch {}
    let checked = false;
    for (const cli of candidates.filter(Boolean)) {
      const r = spawnSync(cli, ['plugin', 'validate', path.join(__dirname, '..', 'plugin')], { encoding: 'utf8', timeout: 120000 });
      if (r.error) continue;
      assert.equal(r.status, 0, 'claude plugin validate failed:\n' + (r.stdout || '') + (r.stderr || ''));
      checked = true; break;
    }
    console.log(checked ? 'PASS: claude plugin validate' : 'SKIP: claude plugin validate (no Claude Code CLI found)');
  }
  process.exitCode = 0
  console.log('PASS: idle controls, notification queues and retention, independent writes from concurrent sessions');
})().catch(e=>{console.error(e); process.exitCode=1;});
