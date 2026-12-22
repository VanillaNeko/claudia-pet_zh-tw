// 「完成 / 出錯」留到你回來（2026-12-12）：泡泡留著那句直到你回到那個工作階段的視窗、點她、拖她或那個工作階段開始下一輪；
// 多工作階段的卡片也留著。Requires Playwright (NODE_PATH may point to the bundled runtime's node_modules).
const {chromium}=require('playwright');
const fs=require('fs'),path=require('path'),assert=require('assert/strict');
const {pathToFileURL}=require('url');
(async()=>{
  const browser=await chromium.launch({channel:'msedge',headless:true});
  try {
    const page=await browser.newPage({viewport:{width:380,height:362}}), errors=[], posted=[];
    page.on('pageerror',e=>errors.push(e.message));
    await page.goto(pathToFileURL(path.resolve(__dirname,'../web/index.html')).href);
    const dir=path.resolve(__dirname,'../characters/claude');
    const info=JSON.parse(fs.readFileSync(path.join(dir,'character.json'),'utf8'));info.poses={};
    for(const file of fs.readdirSync(dir).filter(f=>f.endsWith('.webp'))){const key=file.replace('.webp','').split('-')[0];(info.poses[key]||=[]).push(pathToFileURL(path.join(dir,file)).href);}
    await page.evaluate(info=>{
      window.posted=[];window.chrome={webview:{postMessage:m=>window.posted.push(m)}};
      init({characters:{claude:info}});
    },info);
    await page.waitForTimeout(650);
    const bubble=()=>page.evaluate(()=>({text:$('bubble').textContent,shown:!$('bubble').classList.contains('hide'),unseen:unseen.size,watching:watchingFront}));
    const reset=()=>page.evaluate(()=>{
      for(const t of [pending,thinkTimer,revertTimer])clearTimeout(t);
      markSeen();for(const k of Object.keys(charState))delete charState[k];sessionStates.clear();if(multi)endMulti();
      setBehavior({idleEnabled:false,clickBounce:false});shownAt=0;setPose('idle',true);say('');window.posted=[];
    });
    // 演完「完成」回待機（就是 show 的 revertTimer 做的事），不等整段動畫
    const settle=()=>page.evaluate(()=>{clearTimeout(revertTimer);setPose(restPose());say('')});
    const now=()=>Date.now()/1000;

    // ---- 一個工作階段，跑在 VS Code 裡 ----
    await reset();
    await page.evaluate(()=>{const ts=Date.now()/1000;
      setSessionStates('claude',[{sid:'a',pose:'reading',event:'PreToolUse',ts:ts-1,project:'proj',host:100,hostExe:'Code.exe'}]);
      applyCharState('claude',{sid:'a',pose:'happy',event:'Stop',ts,secs:420});
      setSessionStates('claude',[{sid:'a',pose:'happy',event:'Stop',ts,project:'proj',host:100,hostExe:'Code.exe'}]);});
    let b=await bubble();
    assert.ok(b.shown&&b.text.includes('7 分鐘'),`long-turn line not shown: ${b.text}`);
    assert.equal(b.unseen,1);assert.equal(b.watching,true);
    assert.deepEqual(await page.evaluate(()=>window.posted.filter(m=>'watchFront' in m)),[{watchFront:true}]);
    const line=b.text;
    await settle();
    b=await bubble();assert.ok(b.shown&&b.text===line,'bubble went away when she went back to idle');
    // 閒著的台詞（睡著、問候、小動作）不換掉它
    await page.evaluate(()=>{setPose('sleeping');say('zZz')});
    b=await bubble();assert.equal(b.text,line,'sleeping replaced the finished line');
    await page.evaluate(()=>setPose('idle',true));
    // 別的視窗、同一個 VS Code 的別的資料夾：不算回來
    await page.evaluate(()=>{userActive(999,'proj - Notepad');userActive(100,'main.c - other - Visual Studio Code')});
    b=await bubble();assert.equal(b.unseen,1,'another window counted as being back');
    // 那個工作階段的 VS Code 視窗：回來了，泡泡收起，不再看輸入
    await page.evaluate(()=>userActive(100,'index.html - proj - Visual Studio Code'));
    b=await bubble();assert.equal(b.unseen,0);assert.equal(b.shown,false,'bubble kept after coming back');assert.equal(b.watching,false);
    // 看過了：同一個狀態再來一次不會又留著
    await page.evaluate(()=>{const s=sessionOf('a');setSessionStates('claude',[{...s}])});
    assert.equal((await bubble()).unseen,0,'a seen turn came back');

    // ---- 終端機裡的工作階段：那個程序的視窗在前景就算 ----
    await reset();
    await page.evaluate(()=>{const ts=Date.now()/1000;
      setSessionStates('claude',[{sid:'t',pose:'happy',event:'Stop',ts,project:'proj',host:200,hostExe:'WindowsTerminal.exe'}]);
      applyCharState('claude',{sid:'t',pose:'happy',event:'Stop',ts});});
    assert.equal((await bubble()).unseen,1);
    await page.evaluate(()=>userActive(200,'Claude Code - something'));
    assert.equal((await bubble()).unseen,0,'terminal window did not count');

    // ---- 啟動前就結束的不算；又開始下一輪就劃掉 ----
    await reset();
    await page.evaluate(()=>setSessionStates('claude',[{sid:'old',pose:'happy',event:'Stop',ts:PAGE_START-30,project:'old'}]));
    assert.equal((await bubble()).unseen,0,'a turn that ended before start-up was kept');
    await page.evaluate(()=>{const ts=Date.now()/1000;
      setSessionStates('claude',[{sid:'n',pose:'happy',event:'Stop',ts,project:'next'}]);
      setSessionStates('claude',[{sid:'n',pose:'listening',event:'UserPromptSubmit',ts:ts+1,project:'next'}]);});
    assert.equal((await bubble()).unseen,0,'a new prompt did not clear it');
    // 下一輪中途的步驟（背景 agent）不劃掉
    await page.evaluate(()=>{const ts=Date.now()/1000;
      setSessionStates('claude',[{sid:'n',pose:'happy',event:'Stop',ts:ts+2,project:'next'}]);
      setSessionStates('claude',[{sid:'n',pose:'reading',event:'PreToolUse',ts:ts+3,project:'next'}]);});
    assert.equal((await bubble()).unseen,1,'a background step cleared it');

    // ---- 好幾個沒看：合成一句；點她全算看過 ----
    await reset();
    await page.evaluate(()=>{const ts=Date.now()/1000;
      setSessionStates('claude',[{sid:'x',pose:'happy',event:'Stop',ts,project:'alpha'},{sid:'y',pose:'oops',event:'Stop',ts,project:'beta'}]);});
    b=await bubble();
    assert.ok(b.shown&&b.text.includes('alpha')&&b.text.includes('beta'),`merged line: ${b.text}`);
    assert.equal(b.text,await page.evaluate(()=>stickyText()),'merged line changed between reads');
    await page.evaluate(()=>handleClick('pat'));
    assert.equal((await bubble()).unseen,0,'clicking her did not count as being back');
    // 拖她也算
    await page.evaluate(()=>setSessionStates('claude',[{sid:'z',pose:'happy',event:'Stop',ts:Date.now()/1000,project:'gamma'}]));
    assert.equal((await bubble()).unseen,1);
    await page.evaluate(()=>petMotion.emit({phase:'drag'}));
    assert.equal((await bubble()).unseen,0);

    // ---- 多工作階段：打勾的卡片留到你回來；只剩它們時交給泡泡 ----
    await reset();
    await page.waitForFunction(()=>Date.now()/1000-PAGE_START>SESSION_DONE_SHOW+1);
    await page.evaluate(()=>{const ts=Date.now()/1000;
      setSessionStates('claude',[
        {sid:'w1',pose:'reading',event:'PreToolUse',ts,project:'one',host:300,hostExe:'Code.exe'},
        {sid:'w2',pose:'writing',event:'PreToolUse',ts,project:'two',host:300,hostExe:'Code.exe'},
        {sid:'d',pose:'happy',event:'Stop',ts:PAGE_START+.5,project:'three',host:300,hostExe:'Code.exe'}]);});
    let m=await page.evaluate(()=>({multi:!!multi,cards:[...multi.cards].map(([sid,c])=>[sid,c.el.classList.contains('done')])}));
    assert.equal(m.multi,true);assert.deepEqual(m.cards,[['w1',false],['w2',false],['d',true]],'old done card went away');
    // 一個做完：只剩一個在忙，卡片不新了就回到一個對話的樣子，泡泡接著留兩個
    await page.evaluate(()=>setSessionStates('claude',[{sid:'w2',pose:'happy',event:'Stop',ts:Date.now()/1000,project:'two',host:300,hostExe:'Code.exe'}]));
    assert.equal(await page.evaluate(()=>!!multi),true,'fresh done card ended multi at once');
    await page.waitForFunction(()=>!multi,null,{timeout:8000});
    b=await bubble();
    assert.ok(b.shown&&b.text.includes('two')&&b.text.includes('three'),`hand-over line: ${b.text}`);
    await page.evaluate(()=>userActive(300,'x - three - Visual Studio Code'));
    b=await bubble();assert.equal(b.unseen,1);assert.ok(b.text.includes('two')&&!b.text.includes('three'),`after seeing one: ${b.text}`);

    // ---- 換衣服冒煙的 0.33 秒裡剛好做完一輪：換好要補演完成、留下提示（原來 charId 是 null，整個 Stop 被丟掉，2026-12-12 實測） ----
    await reset();
    await page.evaluate(()=>{markSeen();const ts=Date.now()/1000;
      applyCharState('claude',{sid:'swap',pose:'writing',event:'PreToolUse',ts:ts-2});
      charId=null;setCharacter('claude');
      setTimeout(()=>applyCharState('claude',{sid:'swap',pose:'happy',event:'Stop',ts:Date.now()/1000}),100);});
    await page.waitForFunction(()=>charId==='claude'&&!characterTarget,null,{timeout:3000});
    assert.deepEqual(await page.evaluate(()=>({pose,unseen:unseen.size,done:!!doneLines.swap})),{pose:'happy',unseen:1,done:true},'Stop during the costume swap was dropped');
    // 冒煙時收到 Stop、但換好之前又開始下一輪：不補演舊的那個完成
    await reset();
    await page.evaluate(()=>{markSeen();const ts=Date.now()/1000;
      charId=null;setCharacter('claude');
      applyCharState('claude',{sid:'swap2',pose:'happy',event:'Stop',ts});
      applyCharState('claude',{sid:'swap2',pose:'listening',event:'UserPromptSubmit',ts:ts+.01});});
    await page.waitForFunction(()=>charId==='claude'&&!characterTarget,null,{timeout:3000});
    assert.notEqual(await page.evaluate(()=>pose),'happy','replayed a Stop that a newer state had replaced');

    // ---- 8 小時後自己收 ----
    await page.evaluate(()=>{for(const u of unseen.values())u.ts-=UNSEEN_MAX;refreshSticky()});
    assert.equal((await bubble()).unseen,0,'kept past 8 hours');

    assert.deepEqual(errors,[]);
    console.log('PASS: finished line kept through idle and sleep, cleared by the session\'s window plus input, terminal hosts, start-up and new-turn rules, background steps, merged lines, click and drag, sticky multi cards and hand-over, 8-hour cap');
  } finally {await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});
