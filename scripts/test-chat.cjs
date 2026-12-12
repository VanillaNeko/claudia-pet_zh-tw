// 聊天視窗（web/chat.html）：回覆的 Markdown 連結、行內程式碼、送出 / 停止按鈕（2026-12-12 實測找到的幾個問題）。
// Requires Playwright (NODE_PATH may point to the bundled runtime's node_modules).
const { chromium } = require('playwright')
const path = require('path')
const { pathToFileURL } = require('url')
const assert = require('assert/strict')
;(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true })
  try {
    const page = await browser.newPage()
    const errors = []
    page.on('pageerror', e => errors.push(e.message))
    // 外殼的 WebView2：網頁 postMessage 給外殼，外殼的訊息從 message 事件進來
    await page.addInitScript(() => {
      window.messages = []
      const target = new EventTarget()
      window.chrome = { webview: { postMessage: m => window.messages.push(m), addEventListener: (t, f) => target.addEventListener(t, f) } }
      window.hostPost = data => target.dispatchEvent(Object.assign(new Event('message'), { data }))
    })
    await page.goto(pathToFileURL(path.resolve(__dirname, '../web/chat.html')).href)
    let id = 0
    // 一則助理回覆：回傳渲染出來的連結（href 和文字）和整段 HTML
    const reply = text => page.evaluate(([id, text]) => {
      hostPost({ type: 'entry', id, kind: 'Assistant', text })
      const el = document.getElementById('e' + id)
      return { html: el?.innerHTML ?? null, text: el?.textContent ?? null, links: [...(el?.querySelectorAll('a') || [])].map(a => ({ href: a.getAttribute('href'), text: a.textContent })) }
    }, [++id, text])

    // 網址裡的 __init__、**、~~ 不當粗體 / 刪除線：原來在連結做好之後才套，href 被改成 <strong>…（Python 連結很常見）
    let r = await reply('看 https://github.com/o/r/blob/main/pkg/__init__.py 這個檔')
    assert.deepEqual(r.links, [{ href: 'https://github.com/o/r/blob/main/pkg/__init__.py', text: 'https://github.com/o/r/blob/main/pkg/__init__.py' }])
    r = await reply('[init](https://a.com/pkg/__init__.py) 和 [x](https://a.com/?q=**x**&y=~~z~~)')
    assert.deepEqual(r.links.map(l => l.href), ['https://a.com/pkg/__init__.py', 'https://a.com/?q=**x**&y=~~z~~'])
    // 連結外面的粗體照常，連結文字裡的粗體也照常
    r = await reply('**粗體** 和 [**重點**](https://a.com) 和 __底線粗體__ 和 ~~刪掉~~')
    assert.ok(/<strong>粗體<\/strong>/.test(r.html) && /<a href="https:\/\/a.com"><strong>重點<\/strong><\/a>/.test(r.html) && /<strong>底線粗體<\/strong>/.test(r.html) && /<del>刪掉<\/del>/.test(r.html), r.html)
    // 粗體包著網址：結尾的 ** 不算進網址
    r = await reply('**https://a.com/x**')
    assert.deepEqual(r.links.map(l => l.href), ['https://a.com/x']); assert.ok(r.html.includes('<strong>'), r.html)

    // 自動連結到全形標點為止：中文句子裡網址後面接「，然後」不算進網址
    r = await reply('請看 https://a.com/x，然後再看 https://b.com/y。也可以（https://c.com/z）、https://d.com/w」')
    assert.deepEqual(r.links.map(l => l.href), ['https://a.com/x', 'https://b.com/y', 'https://c.com/z', 'https://d.com/w'])
    // 英文標點收尾也不算
    r = await reply('see https://a.com/x. and https://b.com/y, ok')
    assert.deepEqual(r.links.map(l => l.href), ['https://a.com/x', 'https://b.com/y'])

    // 原文本身有 U+0000：原來被當成行內程式碼的佔位符，查不到就拋例外、整則不顯示，或換成別段程式碼
    r = await reply('a\u00000\u0000b')
    assert.ok(r.html !== null && r.text.includes('a') && r.text.includes('b'), `NUL reply not rendered: ${r.html}`)
    r = await reply('x `a` \u00001\u0000 `b`')
    assert.equal((r.html.match(/<code>/g) || []).length, 2, r.html)
    assert.ok(r.text.includes('x') && !/<code>b<\/code>.*<code>b<\/code>/.test(r.html), r.html)
    // 行內程式碼照舊：裡面的 * _ [ 不當語法，HTML 只顯示成文字
    r = await reply('用 `__init__ **x** <b>` 和 <script>alert(1)</script>')
    assert.ok(r.html.includes('<code>__init__ **x** &lt;b&gt;</code>') && !r.html.includes('<script'), r.html)
    // 點連結送給外殼的是原來的網址
    await page.evaluate(() => { messages.length = 0 })
    await reply('[init](https://a.com/pkg/__init__.py)')
    await page.click(`#e${id} a`)
    assert.deepEqual(await page.evaluate(() => messages.filter(m => m.type === 'link')), [{ type: 'link', href: 'https://a.com/pkg/__init__.py' }])

    // 送出 / 停止：按鈕寫的就是按下去會做的。Claude 在忙、輸入框是空的才是「停止」，打了字就是送出下一句
    const button = () => page.evaluate(() => $('send').textContent)
    await page.evaluate(() => { messages.length = 0; hostPost({ type: 'busy', on: true }) })
    assert.equal(await button(), '停止')
    await page.fill('#input', '下一句')
    assert.equal(await button(), '送出', 'button still says stop while it would send')
    await page.click('#send')
    assert.deepEqual(await page.evaluate(() => messages.filter(m => m.type === 'send' || m.type === 'stop')), [{ type: 'send', text: '下一句' }])
    assert.equal(await button(), '停止', 'input cleared by sending: back to stop')
    await page.evaluate(() => { messages.length = 0 })
    await page.click('#send')
    assert.deepEqual(await page.evaluate(() => messages.filter(m => m.type === 'send' || m.type === 'stop')), [{ type: 'stop' }])
    await page.fill('#input', '   ')
    assert.equal(await button(), '停止', 'only spaces cannot be sent')
    await page.fill('#input', 'x')
    await page.evaluate(() => hostPost({ type: 'busy', on: false }))
    assert.equal(await button(), '送出')
    await page.fill('#input', '')
    assert.equal(await button(), '送出')

    assert.deepEqual(errors, [])
    console.log('PASS: chat links keep __init__/**/~~ in URLs, autolinks stop at CJK punctuation, NUL in replies, inline code, send/stop button follows what it does')
  } finally { await browser.close() }
})().catch(e => { console.error(e); process.exitCode = 1 })
