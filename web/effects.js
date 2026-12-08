// Claudia 特效（來自 CrossPet）：每個狀態身邊的小動畫（SVG + SMIL），surroundings(pose) 返回 SVG 片段
// 畫布比立繪寬一圈，特效畫在人物周圍的留白裡（畫布座標）
const CW = 580
const CH = 560
const AW = 374
const AH = 420
const AX = (CW - AW) / 2 // 103
const AY = CH - AH - 22 // 118
const INK = '#4a2418'

const HEAD = { x: AX + 187, y: AY + 20 }
const loop = 'repeatCount="indefinite"'

// ---- 背景光暈：每個狀態一種顏色 ----
const AURA                                 = {
  idle: ['#ffd9b0', 0.35], listening: ['#ffb27a', 0.45], thinking: ['#9ec5ff', 0.45], reading: ['#ffe08a', 0.5],
  writing: ['#ffd38a', 0.45], running: ['#9be7b4', 0.45], searching: ['#a6e3ff', 0.45], delegating: ['#d7c4ff', 0.45],
  happy: ['#fff08a', 0.6], proud: ['#ffd54a', 0.6], oops: ['#ff9b9b', 0.5], surprised: ['#e8e2f0', 0.3],
  annoyed: ['#ffc4b0', 0.4], puffed: ['#ff9f86', 0.5], redhot: ['#ff4a2a', 0.75], sulk: ['#bcc0d6', 0.35], dizzy: ['#d8cfff', 0.45],
  coaxed: ['#ffc9de', 0.45], forgiven: ['#ffc9de', 0.55],
  pat: ['#ffb6c8', 0.6], sleeping: ['#7f8fd1', 0.45], tired: ['#c9c2b8', 0.45], hum: ['#ffd0e6', 0.45],
  stretch: ['#ffe0b8', 0.35], yawn: ['#d8d0f0', 0.4], drawing: ['#ffd6e8', 0.45],
  asking: ['#c9d4ff', 0.5], update: ['#ffe7a3', 0.55],
}
// ---- 小部件（畫布座標） ----
const fadeLoop = (dur        , begin        ) =>
  `<animate attributeName="opacity" values="0;1;1;0" keyTimes="0;0.15;0.75;1" dur="${dur}" begin="${begin}" ${loop}/>`
const rise = (dur        , begin        , dy        , dx = 0) =>
  `<animateTransform attributeName="transform" type="translate" values="0 0;${dx} ${dy}" dur="${dur}" begin="${begin}" ${loop} additive="sum"/>`
const star = (x        , y        , s        , begin        , color = '#f5c542', dur = '1.2s') =>
  `<path transform="translate(${x} ${y}) scale(${s})" d="M0 -12 L3 -3 L12 0 L3 3 L0 12 L-3 3 L-12 0 L-3 -3Z" fill="${color}" opacity="0"><animate attributeName="opacity" values="0;1;0" dur="${dur}" begin="${begin}" ${loop}/></path>`
const heart = (x        , y        , s        , begin        ) =>
  `<g transform="translate(${x} ${y}) scale(${s})" opacity="0"><path d="M0 4 C-6 -4 -14 2 0 12 C14 2 6 -4 0 4Z" fill="#ff6b81" stroke="#fff" stroke-width="1.5"/>${fadeLoop('2.2s', begin)}${rise('2.2s', begin, -60, 10)}</g>`
const note = (x        , y        , ch        , begin        , color = '#d9822b') =>
  `<g transform="translate(${x} ${y})" opacity="0"><text font-size="38" fill="${color}" stroke="#fff" stroke-width="2" paint-order="stroke" font-family="serif">${ch}</text>${fadeLoop('2.6s', begin)}${rise('2.6s', begin, -60, 16)}</g>`
const mark = (x        , y        , ch        , color        , size = 54) =>
  `<text x="${x}" y="${y}" font-size="${size}" font-weight="900" fill="${color}" stroke="#fff" stroke-width="4" paint-order="stroke" font-family="sans-serif">${ch}<animateTransform attributeName="transform" type="translate" values="0 0;0 -8;0 0" dur="0.9s" ${loop}/></text>`
const sweat = (x        , y        ) =>
  `<path d="M0 0 C-8 12 -8 22 0 22 C8 22 8 12 0 0Z" fill="#8fd3ff" stroke="#4aa3d8" stroke-width="2"><animateTransform attributeName="transform" type="translate" values="${x} ${y};${x} ${y + 18};${x} ${y}" dur="1.6s" ${loop}/></path>`

// 思考雲朵，裡面三個點依次亮
const thoughtCloud = (() => {
  const x = 470, y = 58
  const cloud = `<path d="M${x - 50} ${y + 18} a22 22 0 0 1 10 -40 a28 28 0 0 1 50 -10 a24 24 0 0 1 40 18 a20 20 0 0 1 -6 38 z" fill="#fff" stroke="${INK}" stroke-width="3"/>`
  const tail = `<circle cx="${x - 62}" cy="${y + 38}" r="8" fill="#fff" stroke="${INK}" stroke-width="3"/><circle cx="${x - 74}" cy="${y + 54}" r="5" fill="#fff" stroke="${INK}" stroke-width="3"/>`
  const dots = [0, 1, 2].map(i => `<circle cx="${x - 22 + i * 22}" cy="${y + 2}" r="6" fill="#5b8def" opacity="0.2"><animate attributeName="opacity" values="0.2;1;0.2" dur="1.2s" begin="${i * 0.3}s" ${loop}/></circle>`).join('')
  return `<g>${tail}${cloud}${dots}<animateTransform attributeName="transform" type="translate" values="0 0;0 -5;0 0" dur="2.4s" ${loop}/></g>`
})()

// 讀書：左側飄起的字元和書頁
const floatingGlyphs = ['A', 'あ', '{ }', '∑', '文'].map((g, i) =>
  `<g transform="translate(${14 + (i % 2) * 30} ${330 - i * 6})" opacity="0"><text font-size="${24 + (i % 3) * 4}" style="fill: var(--glyph, #b5651d); stroke: var(--glyph-stroke, none); stroke-width: 1.2px; paint-order: stroke" font-family="serif" font-weight="bold">${g}</text>${fadeLoop('3.5s', `${i * 0.7}s`)}${rise('3.5s', `${i * 0.7}s`, -200, 6)}</g>`,
).join('')


// 跑指令：右上角小終端，一行行打字
const terminal = (() => {
  const x = 430, y = 40
  const lines = ['$ npm test', '✓ 12 passed', '$ git add .'].map((l, i) =>
    `<text x="${x + 10}" y="${y + 30 + i * 18}" font-size="14" fill="${i === 1 ? '#7CFC9A' : '#e8e8e8'}" font-family="monospace" opacity="0">${l}<animate attributeName="opacity" values="0;0;1;1" keyTimes="0;${(i * 0.25).toFixed(2)};${(i * 0.25 + 0.05).toFixed(2)};1" dur="3s" ${loop}/></text>`,
  ).join('')
  return `<g><rect x="${x}" y="${y}" width="130" height="86" rx="8" fill="#262626" stroke="#fff" stroke-width="3"/>` +
    `<circle cx="${x + 12}" cy="${y + 11}" r="4" fill="#ff5f56"/><circle cx="${x + 24}" cy="${y + 11}" r="4" fill="#ffbd2e"/><circle cx="${x + 36}" cy="${y + 11}" r="4" fill="#27c93f"/>${lines}` +
    `</g>`
})()

const magnifier = `<g><circle r="22" fill="#cfefff" fill-opacity="0.55" stroke="${INK}" stroke-width="5"/><circle cx="-7" cy="-7" r="6" fill="#fff" opacity="0.8"/><path d="M15 15 L34 34" stroke="#8b5a2b" stroke-width="8" stroke-linecap="round"/>` +
  `<animateMotion path="M470 120 a40 26 0 1 1 1 0" dur="2.6s" ${loop}/></g>`
// 查資料：左上角一個小瀏覽器視窗，搜尋框打字、結果一行行出來
const browser = (() => {
  const x = 22, y = 40
  const results = [0, 1, 2].map(i =>
    `<g opacity="0"><rect x="${x + 10}" y="${y + 46 + i * 15}" width="${[96, 78, 88][i]}" height="5" rx="2.5" fill="${i === 0 ? '#5b8def' : '#c9ced6'}"/>` +
    `<rect x="${x + 10}" y="${y + 53 + i * 15}" width="${[70, 84, 60][i]}" height="3" rx="1.5" fill="#e3e6eb"/>` +
    `<animate attributeName="opacity" values="0;0;1;1" keyTimes="0;${(0.3 + i * 0.15).toFixed(2)};${(0.36 + i * 0.15).toFixed(2)};1" dur="3.2s" ${loop}/></g>`,
  ).join('')
  return `<g><rect x="${x}" y="${y}" width="118" height="96" rx="9" fill="#fff" stroke="${INK}" stroke-width="2.5"/>` +
    `<path d="M${x} ${y + 9} a9 9 0 0 1 9 -9 h100 a9 9 0 0 1 9 9 v9 h-118z" fill="#eef1f5"/>` +
    `<circle cx="${x + 10}" cy="${y + 9}" r="3" fill="#ff5f56"/><circle cx="${x + 20}" cy="${y + 9}" r="3" fill="#ffbd2e"/><circle cx="${x + 30}" cy="${y + 9}" r="3" fill="#27c93f"/>` +
    `<rect x="${x + 8}" y="${y + 24}" width="102" height="14" rx="7" fill="#f4f6f9" stroke="#c9ced6" stroke-width="1.5"/>` +
    `<circle cx="${x + 17}" cy="${y + 31}" r="3.2" fill="none" stroke="#8a93a0" stroke-width="1.5"/><path d="M${x + 19.5} ${y + 33.5} l3 3" stroke="#8a93a0" stroke-width="1.5" stroke-linecap="round"/>` +
    `<rect x="${x + 26}" y="${y + 29}" width="0" height="4" rx="2" fill="#8a93a0"><animate attributeName="width" values="0;52;52" keyTimes="0;0.28;1" dur="3.2s" ${loop}/></rect>` +
    `${results}</g>`
})()
const confetti = Array.from({ length: 10 }, (_, i) => {
  const x = i < 5 ? 14 + i * 18 : 486 + (i - 5) * 18
  const colors = ['#ff6b81', '#ffd54a', '#5b8def', '#7ed957', '#ff9f43']
  return `<rect x="${x}" y="-10" width="9" height="14" rx="2" fill="${colors[i % 5]}" opacity="0"><animate attributeName="opacity" values="0;1;1;0" dur="2.4s" begin="${(i % 5) * 0.35}s" ${loop}/><animateTransform attributeName="transform" type="translate" values="0 0;${(i % 2 ? 1 : -1) * 8} 300" dur="2.4s" begin="${(i % 5) * 0.35}s" ${loop}/></rect>`
}).join('')

// 被戳：頭邊彈出一個「!」小氣泡（只彈一次），三道短衝擊線閃一下就消失
const pokeBurst = (() => {
  const x = 452, y = 104
  const once = (begin        , dur        ) => `begin="${begin}" dur="${dur}" fill="freeze"`
  const bubble = `<g transform="translate(${x} ${y})"><g transform="scale(0)">` +
    `<path d="M-22 -18 h44 a10 10 0 0 1 10 10 v18 a10 10 0 0 1 -10 10 h-30 l-10 10 l2 -10 h-6 a10 10 0 0 1 -10 -10 v-18 a10 10 0 0 1 10 -10z" fill="#fff" stroke="${INK}" stroke-width="2.5"/>` +
    `<text x="0" y="10" text-anchor="middle" font-size="28" font-weight="900" fill="#ff7a45" font-family="sans-serif">!</text>` +
    `<animateTransform attributeName="transform" type="scale" values="0;1.18;1" keyTimes="0;0.6;1" ${once('0s', '0.35s')}/></g></g>`
  const lines = [[-46, -30, -34, -20], [-52, -6, -38, -6], [-46, 18, -34, 8]].map(([x1, y1, x2, y2]) =>
    `<line x1="${x + x1}" y1="${y + y1}" x2="${x + x2}" y2="${y + y2}" stroke="${INK}" stroke-width="3" stroke-linecap="round" opacity="0">` +
    `<animate attributeName="opacity" values="0;1;1;0" keyTimes="0;0.15;0.6;1" ${once('0s', '0.7s')}/></line>`).join('')
  return bubble + lines
})()

const moonStars = `<path d="M90 60 a30 30 0 1 0 30 40 a24 24 0 1 1 -30 -40z" fill="#ffe9a8" stroke="#d9b35a" stroke-width="2"/>` +
  star(150, 40, 0.6, '0s', '#fff3c4', '2.4s') + star(480, 70, 0.8, '0.8s', '#fff3c4', '2.4s') + star(520, 150, 0.5, '1.6s', '#fff3c4', '2.4s')
const zz = `<g font-family="sans-serif" font-weight="900" fill="#e8a33d" stroke="#fff" stroke-width="3" paint-order="stroke">` +
  `<g transform="translate(420 140)" opacity="0"><text font-size="30">z</text>${fadeLoop('3s', '0s')}${rise('3s', '0s', -60, 20)}</g>` +
  `<g transform="translate(445 120)" opacity="0"><text font-size="42">Z</text>${fadeLoop('3s', '1.5s')}${rise('3s', '1.5s', -60, 20)}</g></g>`

// 額度低：一個快沒電的電池
const battery = `<g transform="translate(450 70)"><rect width="70" height="34" rx="6" fill="#fff" stroke="${INK}" stroke-width="3"/><rect x="70" y="10" width="7" height="14" rx="2" fill="${INK}"/>` +
  `<rect x="5" y="5" width="12" height="24" rx="2" fill="#ff5f56"><animate attributeName="opacity" values="1;0.2;1" dur="1.2s" ${loop}/></rect></g>`
const gloom = [0, 1, 2, 3].map(i => `<line x1="${248 + i * 22}" y1="${AY - 62}" x2="${248 + i * 22}" y2="${AY - 22 + (i % 2) * 8}" stroke="#8b86a8" stroke-width="4" stroke-linecap="round" opacity="0.6"/>`).join('')

// 伸懶腰：頭頂幾顆暖色小光點慢慢升起、淡出（取代原來的弧線）
const stretchGlow = [0, 1, 2, 3].map(i =>
  `<g transform="translate(${208 + i * 52} ${96 + (i % 2) * 10})" opacity="0">` +
  `<path d="M0 -7 L1.8 -1.8 L7 0 L1.8 1.8 L0 7 L-1.8 1.8 L-7 0 L-1.8 -1.8Z" fill="#ffcf8a"/>` +
  `${fadeLoop('2.8s', `${i * 0.5}s`)}${rise('2.8s', `${i * 0.5}s`, -36)}</g>`).join('')
const yawnBubble = `<g transform="translate(440 140)" opacity="0"><text font-size="34" fill="#9a8fd0" font-family="sans-serif" font-weight="bold">~♡</text>${fadeLoop('3s', '0s')}${rise('3s', '0s', -40, 10)}</g>`


// ---- 小卡片動畫（和小終端同一套樣式：圓角視窗 + 紅黃綠三點，內容在動） ----
const winFrame = (x        , y        , w        , h        , dark         , accent = '') =>
  `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="9" fill="${dark ? '#262626' : '#fff'}" stroke="${dark ? '#fff' : INK}" stroke-width="${dark ? 3 : 2.5}"/>` +
  (dark ? '' : `<path d="M${x} ${y + 9} a9 9 0 0 1 9 -9 h${w - 18} a9 9 0 0 1 9 9 v9 h-${w}z" fill="${accent || '#eef1f5'}"/>`) +
  `<circle cx="${x + 12}" cy="${y + 10}" r="3.5" fill="#ff5f56"/><circle cx="${x + 23}" cy="${y + 10}" r="3.5" fill="#ffbd2e"/><circle cx="${x + 34}" cy="${y + 10}" r="3.5" fill="#27c93f"/>`
// 小卡片（終端、瀏覽器、編輯器……）不浮動：上下飄時每幀落在半個畫素上，裡面的小字、細線會閃、起鋸齒，清晰更要緊
const floatY = (dur = '2.4s', amp = 4) =>
  `<animateTransform attributeName="transform" type="translate" values="0 0;0 ${-amp};0 0" dur="${dur}" ${loop}/>`
const appear = (from        , to        , dur        ) =>
  `<animate attributeName="opacity" values="0;0;1;1" keyTimes="0;${from.toFixed(2)};${to.toFixed(2)};1" dur="${dur}" ${loop}/>`

// 大活完成：頭頂落下一頂皇冠（回彈一下），金色漸變 + 珍珠尖 + 寶石，高光掃過，周圍小星星閃
const crown = (() => {
  const W = 112, H = 70, x = HEAD.x - W / 2, y = HEAD.y - 88  // 底邊 y≈101，留在頭頂上方
  const body = 'M10 50 L4 14 L31 33 L56 3 L81 33 L108 14 L102 50 Z'
  const defs = `<defs><linearGradient id="cpGold" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#fff4b8"/><stop offset="0.45" stop-color="#ffd54a"/><stop offset="1" stop-color="#e59a00"/></linearGradient>` +
    `<linearGradient id="cpBand" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#ffcf3a"/><stop offset="1" stop-color="#c98200"/></linearGradient>` +
    `<clipPath id="cpClip"><path d="${body}"/><rect x="5" y="46" width="102" height="18" rx="6"/></clipPath></defs>`
  const gem = (cx, cy, r, c) => `<circle cx="${cx}" cy="${cy}" r="${r}" fill="${c}" stroke="${INK}" stroke-width="2.5"/><circle cx="${cx - r * 0.35}" cy="${cy - r * 0.35}" r="${r * 0.32}" fill="#fff" opacity="0.9"/>`
  const pearl = (cx, cy, r) => `<circle cx="${cx}" cy="${cy}" r="${r}" fill="#fffaf0" stroke="${INK}" stroke-width="2.5"/><circle cx="${cx - r * 0.3}" cy="${cy - r * 0.3}" r="${r * 0.35}" fill="#fff"/>`
  const crownArt = `<path d="${body}" fill="url(#cpGold)" stroke="${INK}" stroke-width="3" stroke-linejoin="round"/>` +
    `<path d="M12 46 L8 22 M31 37 L50 14" stroke="#fffbe0" stroke-width="3.5" stroke-linecap="round" fill="none" opacity="0.85"/>` +
    `<rect x="5" y="46" width="102" height="18" rx="6" fill="url(#cpBand)" stroke="${INK}" stroke-width="3"/>` +
    `<path d="M56 18 l10 12 l-10 12 l-10 -12z" fill="#ff5d7a" stroke="${INK}" stroke-width="2.5" stroke-linejoin="round"/><path d="M52 26 l4 -5 l3 4z" fill="#fff" opacity="0.9"/>` +
    gem(26, 55, 5, '#5b8def') + gem(56, 55, 5.5, '#7ed957') + gem(86, 55, 5, '#5b8def') +
    pearl(4, 14, 6) + pearl(56, 3, 7) + pearl(108, 14, 6) +
    `<g clip-path="url(#cpClip)"><rect x="-40" y="-10" width="16" height="90" fill="#fff" opacity="0.7" transform="skewX(-20)">` +
    `<animate attributeName="x" values="-40;-40;150" keyTimes="0;0.55;1" dur="2.4s" begin="0.7s" ${loop}/></rect></g>`
  // 入場：從上面落下來回彈一下；之後輕輕上下浮、左右微晃
  const enter = `<animateTransform attributeName="transform" type="translate" values="0 -70;0 6;0 -2;0 0" keyTimes="0;0.6;0.8;1" dur="0.7s" fill="freeze" additive="sum"/>`
  const sway = `<animateTransform attributeName="transform" type="rotate" values="-3 ${W / 2} ${H};3 ${W / 2} ${H};-3 ${W / 2} ${H}" dur="2.6s" begin="0.7s" ${loop} additive="sum"/>`
  const sparkles = [[-22, 18, 1.1, '0.8s'], [W + 18, 10, 1.2, '1.3s'], [W + 8, 50, 0.8, '1.9s'], [-12, 52, 0.9, '2.3s']]
    .map(([sx, sy, sc, b]) => `<path transform="translate(${sx} ${sy}) scale(0)" d="M0 -12 C1 -3 3 -1 12 0 C3 1 1 3 0 12 C-1 3 -3 1 -12 0 C-3 -1 -1 -3 0 -12Z" fill="#ffd54a" stroke="#fff" stroke-width="2" paint-order="stroke">` +
      `<animateTransform attributeName="transform" type="scale" values="0;${sc};0" dur="1.4s" begin="${b}" ${loop} additive="sum"/></path>`).join('')
  return `<g transform="translate(${x} ${y})">${defs}<g>${enter}<g>${floatY('2s', 5)}<g>${sway}${crownArt}</g>${sparkles}</g></g></g>`
})()

// 聽你說話：聊天卡片，你的訊息滑進來，然後「正在輸入」三個點跳動
const chatCard = (() => {
  const x = 432, y = 36, D = '3s'
  const dots = [0, 1, 2].map(i =>
    `<circle cx="${x + 26 + i * 11}" cy="${y + 66}" r="3.5" fill="#9aa3ad"><animate attributeName="cy" values="${y + 66};${y + 61};${y + 66}" dur="0.9s" begin="${i * 0.15}s" ${loop}/></circle>`).join('')
  return `<g>${winFrame(x, y, 126, 84, false)}` +
    `<g opacity="0"><rect x="${x + 44}" y="${y + 26}" width="72" height="22" rx="11" fill="#5b8def"/><rect x="${x + 54}" y="${y + 34}" width="46" height="5" rx="2.5" fill="#fff" opacity="0.9"/>` +
    `<animate attributeName="opacity" values="0;1;1" keyTimes="0;0.15;1" dur="${D}" ${loop}/><animateTransform attributeName="transform" type="translate" values="20 0;0 0;0 0" keyTimes="0;0.15;1" dur="${D}" ${loop}/></g>` +
    `<g opacity="0"><rect x="${x + 14}" y="${y + 55}" width="46" height="22" rx="11" fill="#eef1f5"/>${dots}${appear(0.3, 0.38, D)}</g>` +
    `</g>`
})()

// 等你回答：選項卡片——上面一行問題，後面三個點一跳一跳（在等你），下面兩個選項，
// 一道藍色高亮在兩個選項之間來回挪（在等你挑），和聊天卡片、小終端同一套畫法
const choiceCard = (() => {
  const x = 432, y = 30, D = '2.8s'
  const dots = [0, 1, 2].map(i =>
    `<circle cx="${x + 94 + i * 9}" cy="${y + 34}" r="3" fill="#9aa3ad"><animate attributeName="cy" values="${y + 34};${y + 30};${y + 34}" dur="0.9s" begin="${i * 0.15}s" ${loop}/></circle>`).join('')
  const option = (oy, w) =>
    `<rect x="${x + 12}" y="${oy}" width="102" height="20" rx="10" fill="#fff" stroke="#d5dbe3" stroke-width="2"/>` +
    `<circle cx="${x + 24}" cy="${oy + 10}" r="5" fill="#fff" stroke="#9aa3ad" stroke-width="2"/>` +
    `<rect x="${x + 36}" y="${oy + 7}" width="${w}" height="6" rx="3" fill="#c9ced6"/>`
  // 高亮：藍邊框 + 選中的小圓點，在兩個選項之間來回挪，每個停一會兒
  const highlight = `<g><rect x="${x + 12}" y="${y + 48}" width="102" height="20" rx="10" fill="#5b8def" fill-opacity="0.14" stroke="#5b8def" stroke-width="2.5"/>` +
    `<circle cx="${x + 24}" cy="${y + 58}" r="2.6" fill="#5b8def"/>` +
    `<animateTransform attributeName="transform" type="translate" values="0 0;0 0;0 26;0 26;0 0" keyTimes="0;0.35;0.5;0.85;1" calcMode="spline" keySplines="0 0 1 1;0.45 0 0.55 1;0 0 1 1;0.45 0 0.55 1" dur="${D}" ${loop}/></g>`
  return `<g>${winFrame(x, y, 126, 104, false, '#eef0fb')}` +
    `<rect x="${x + 12}" y="${y + 30}" width="74" height="7" rx="3.5" fill="#6b4a3a" opacity="0.55"/>${dots}` +
    `${option(y + 48, 58)}${option(y + 74, 46)}${highlight}</g>`
})()

// 讀檔案：程式碼檢視器，一條高亮掃描線逐行往下掃
const viewerCard = (() => {
  const x = 432, y = 36
  const cols = ['#c678dd', '#61afef', '#98c379', '#61afef', '#e5c07b', '#98c379', '#c678dd']
  const lines = cols.map((c, i) =>
    `<rect x="${x + 22}" y="${y + 27 + i * 9}" width="${[58, 80, 46, 72, 36, 64, 50][i]}" height="4" rx="2" fill="${c}" opacity="0.85"/>` +
    `<rect x="${x + 9}" y="${y + 27 + i * 9}" width="7" height="4" rx="2" fill="#c9ced6"/>`).join('')
  return `<g>${winFrame(x, y, 126, 96, false)}${lines}` +
    `<rect x="${x + 4}" y="${y + 24}" width="118" height="10" rx="3" fill="#ffd36b" opacity="0.35"><animate attributeName="y" values="${y + 24};${y + 78};${y + 24}" dur="3.2s" ${loop}/></rect>` +
    `</g>`
})()

// 寫檔案：編輯器，程式碼一行行打出來，左邊冒出綠色 +，游標閃
const editorCard = (() => {
  const x = 432, y = 36, D = '3.6s'
  const widths = [70, 54, 84, 40, 66]
  const lines = widths.map((w, i) => {
    const t0 = 0.05 + i * 0.16, t1 = t0 + 0.12
    return `<text x="${x + 9}" y="${y + 33 + i * 11}" font-size="10" fill="#7CFC9A" font-family="monospace" opacity="0">+${appear(t0, t0 + 0.01, D)}</text>` +
      `<rect x="${x + 22}" y="${y + 27 + i * 11}" width="0" height="5" rx="2.5" fill="${['#e5c07b', '#61afef', '#98c379', '#c678dd', '#61afef'][i]}">` +
      `<animate attributeName="width" values="0;0;${w};${w}" keyTimes="0;${t0.toFixed(2)};${t1.toFixed(2)};1" dur="${D}" ${loop}/></rect>`
  }).join('')
  return `<g>${winFrame(x, y, 126, 92, true)}${lines}` +
    `<rect x="${x + 22}" y="${y + 80}" width="6" height="8" fill="#e8e8e8"><animate attributeName="opacity" values="1;0;1" dur="0.8s" calcMode="discrete" ${loop}/></rect>` +
    `</g>`
})()

// 派幫手：任務列表，轉圈的載入依次變成綠色對勾
const taskCard = (() => {
  const x = 432, y = 36, D = '3.6s'
  const rows = [0, 1, 2].map(i => {
    const cy = y + 34 + i * 18, done = 0.3 + i * 0.22
    return `<g><circle cx="${x + 16}" cy="${cy}" r="6" fill="none" stroke="#c9ced6" stroke-width="2.5"/>` +
      `<path d="M${x + 16} ${cy - 6} a6 6 0 0 1 6 6" stroke="#5b8def" stroke-width="2.5" fill="none"><animateTransform attributeName="transform" type="rotate" values="0 ${x + 16} ${cy};360 ${x + 16} ${cy}" dur="0.8s" ${loop}/>` +
      `<animate attributeName="opacity" values="1;1;0;0" keyTimes="0;${done.toFixed(2)};${(done + 0.01).toFixed(2)};1" dur="${D}" ${loop}/></path>` +
      `<g opacity="0"><circle cx="${x + 16}" cy="${cy}" r="7" fill="#3fb950"/><path d="M${x + 12.5} ${cy} l2.5 2.5 l4.5 -5" stroke="#fff" stroke-width="2" fill="none" stroke-linecap="round"/>${appear(done, done + 0.01, D)}</g>` +
      `<rect x="${x + 30}" y="${cy - 3}" width="${[70, 56, 78][i]}" height="5" rx="2.5" fill="#c9ced6"/></g>`
  }).join('')
  return `<g>${winFrame(x, y, 126, 90, false)}${rows}</g>`
})()

// 完成：清單卡片，三個勾依次畫出來
const checklist = (() => {
  const x = 22, y = 40, D = '2.4s'
  const rows = [0, 1, 2].map(i => {
    const cy = y + 34 + i * 18, t0 = 0.1 + i * 0.18
    return `<rect x="${x + 10}" y="${cy - 7}" width="14" height="14" rx="3.5" fill="#fff" stroke="#3fb950" stroke-width="2"/>` +
      `<path d="M${x + 13} ${cy} l3 3.5 l6 -7" stroke="#3fb950" stroke-width="2.8" fill="none" stroke-linecap="round" stroke-dasharray="16" stroke-dashoffset="16">` +
      `<animate attributeName="stroke-dashoffset" values="16;16;0;0" keyTimes="0;${t0.toFixed(2)};${(t0 + 0.12).toFixed(2)};1" dur="${D}" ${loop}/></path>` +
      `<rect x="${x + 32}" y="${cy - 3}" width="${[66, 52, 72][i]}" height="5" rx="2.5" fill="#c9ced6"/>`
  }).join('')
  return `<g>${winFrame(x, y, 118, 90, false, '#e6f6ea')}${rows}</g>`
})()

// 出錯：紅色報錯卡片，抖一抖
const errorCard = (() => {
  const x = 432, y = 36
  return `<g>${winFrame(x, y, 126, 78, false, '#fde2e1')}` +
    `<circle cx="${x + 22}" cy="${y + 40}" r="10" fill="#e5484d"/><path d="M${x + 18} ${y + 36} l8 8 M${x + 26} ${y + 36} l-8 8" stroke="#fff" stroke-width="2.6" stroke-linecap="round"/>` +
    `<rect x="${x + 40}" y="${y + 33}" width="70" height="5" rx="2.5" fill="#e5484d" opacity="0.8"/><rect x="${x + 40}" y="${y + 43}" width="52" height="4" rx="2" fill="#f2a7a9"/>` +
    `<rect x="${x + 14}" y="${y + 60}" width="96" height="4" rx="2" fill="#f2a7a9"/>` +
    `<animateTransform attributeName="transform" type="translate" values="0 0;-4 0;4 0;-3 0;3 0;0 0;0 0" keyTimes="0;0.05;0.1;0.15;0.2;0.25;1" dur="1.6s" ${loop}/></g>`
})()

// 哼歌：迷你播放器，均衡器跳動，進度條往前走
const musicCard = (() => {
  const x = 432, y = 36
  const bars = [0, 1, 2, 3, 4].map(i =>
    `<rect x="${x + 50 + i * 12}" y="${y + 30}" width="7" height="22" rx="2" fill="#e07a9a"><animate attributeName="height" values="${[8, 18, 12, 20, 10][i]};${[20, 8, 22, 10, 18][i]};${[8, 18, 12, 20, 10][i]}" dur="${0.6 + i * 0.08}s" ${loop}/>` +
    `<animate attributeName="y" values="${y + 52 - [8, 18, 12, 20, 10][i]};${y + 52 - [20, 8, 22, 10, 18][i]};${y + 52 - [8, 18, 12, 20, 10][i]}" dur="${0.6 + i * 0.08}s" ${loop}/></rect>`).join('')
  return `<g>${winFrame(x, y, 126, 76, false, '#fde7f0')}` +
    `<rect x="${x + 10}" y="${y + 26}" width="30" height="30" rx="6" fill="#f7c6d8"/><text x="${x + 17}" y="${y + 48}" font-size="18" fill="#c2577f" font-family="serif">♪</text>` +
    `${bars}<rect x="${x + 10}" y="${y + 63}" width="106" height="4" rx="2" fill="#f3d3df"/>` +
    `<rect x="${x + 10}" y="${y + 63}" width="0" height="4" rx="2" fill="#e07a9a"><animate attributeName="width" values="0;106" dur="6s" ${loop}/></rect>` +
    `</g>`
})()

// 大活完成：金獎盃（漸變 + 星星徽章 + 高光掃過），底下一塊深色底座
const trophy = (() => {
  const x = 34, y = 62
  const cup = 'M8 4 H72 V26 C72 46 58 58 40 58 C22 58 8 46 8 26 Z'
  const defs = `<defs><linearGradient id="cpTro" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="#e59a00"/><stop offset="0.35" stop-color="#ffe680"/><stop offset="0.6" stop-color="#ffd54a"/><stop offset="1" stop-color="#d08800"/></linearGradient>` +
    `<clipPath id="cpTroClip"><path d="${cup}"/></clipPath></defs>`
  return `<g transform="translate(${x} ${y})">${defs}<g>` +
    `<path d="M10 10 H0 C-2 30 10 36 18 38 M70 10 H80 C82 30 70 36 62 38" fill="none" stroke="${INK}" stroke-width="7" stroke-linecap="round"/>` +
    `<path d="M10 10 H0 C-2 30 10 36 18 38 M70 10 H80 C82 30 70 36 62 38" fill="none" stroke="#ffcf3a" stroke-width="3.5" stroke-linecap="round"/>` +
    `<path d="${cup}" fill="url(#cpTro)" stroke="${INK}" stroke-width="3" stroke-linejoin="round"/>` +
    `<rect x="4" y="0" width="72" height="9" rx="4.5" fill="#ffe680" stroke="${INK}" stroke-width="3"/>` +
    `<path transform="translate(40 30)" d="M0 -12 L3.5 -4 L12 -3.5 L5.5 2 L7.5 10.5 L0 6 L-7.5 10.5 L-5.5 2 L-12 -3.5 L-3.5 -4Z" fill="#fff6c2" stroke="${INK}" stroke-width="2" stroke-linejoin="round"/>` +
    `<g clip-path="url(#cpTroClip)"><rect x="-30" y="-10" width="12" height="80" fill="#fff" opacity="0.75" transform="skewX(-20)">` +
    `<animate attributeName="x" values="-30;-30;110" keyTimes="0;0.5;1" dur="2.2s" begin="0.4s" ${loop}/></rect></g>` +
    `<path d="M34 58 H46 V68 H34Z" fill="#e0a800" stroke="${INK}" stroke-width="2.5"/>` +
    `<rect x="18" y="67" width="44" height="13" rx="4" fill="#6b4a3a" stroke="${INK}" stroke-width="2.5"/><rect x="30" y="71" width="20" height="5" rx="2" fill="#ffd54a"/>` +
    `${floatY('1.8s', 6)}</g></g>`
})()

// 畫畫：畫板卡片，彩色筆觸一筆筆畫出來，小畫筆跟著走，下面一排調色盤
const easelCard = (() => {
  const x = 432, y = 36, D = '3.6s'
  const strokes = [
    ['M16 64 Q40 30 64 52 T112 40', '#ff8fab', 0.05], ['M18 78 Q50 58 80 74 T114 66', '#7ec8e3', 0.3], ['M30 46 q10 -14 22 0', '#ffd166', 0.55],
  ].map(([d, c, t]) =>
    `<path d="${d}" transform="translate(${x} ${y})" stroke="${c}" stroke-width="5" fill="none" stroke-linecap="round" stroke-dasharray="140" stroke-dashoffset="140">` +
    `<animate attributeName="stroke-dashoffset" values="140;140;0;0" keyTimes="0;${t};${(Number(t) + 0.22).toFixed(2)};1" dur="${D}" ${loop}/></path>`).join('')
  const palette = ['#ff8fab', '#ffd166', '#7ec8e3', '#9be7b4'].map((c, i) =>
    `<circle cx="${x + 20 + i * 14}" cy="${y + 96}" r="5" fill="${c}" stroke="${INK}" stroke-width="1.5"/>`).join('')
  const brush = `<g><path d="M0 0 l14 -14 l4 4 l-14 14z" fill="#c8a06a" stroke="${INK}" stroke-width="1.5"/><path d="M0 0 l-5 5 l3 2z" fill="#ff8fab"/>` +
    `<animateMotion path="M${x + 16} ${y + 64} Q${x + 40} ${y + 30} ${x + 64} ${y + 52} T${x + 112} ${y + 40} M${x + 18} ${y + 78} Q${x + 50} ${y + 58} ${x + 80} ${y + 74} T${x + 114} ${y + 66}" dur="${D}" ${loop}/></g>`
  return `<g>${winFrame(x, y, 126, 108, false, '#fde7f0')}<rect x="${x + 8}" y="${y + 24}" width="110" height="64" rx="4" fill="#fffdf8" stroke="#e5ddd0" stroke-width="1.5"/>` +
    `${strokes}${palette}${brush}</g>`
})()


// ---- 可被角色點名使用的特效（character.json 的 fx 欄位）----
// 大成功但立繪裡已經畫了皇冠：只留幾顆金色閃光，不再疊特效皇冠和獎盃
const fxVictory = star(510, 140, 1.1, '0.4s', '#ffd54a') + star(548, 330, 0.8, '0.2s', '#ffd54a') + star(70, 200, 0.9, '0.8s', '#ffd54a') + star(60, 330, 0.7, '1.1s', '#ffd54a')
// 紅溫：蒸汽從頭頂兩側「噗」地斜著噴出去，邊衝邊脹大再淡掉，左右交替；頭的右上方一個「💢」一鼓一鼓地跳
// 蓬鬆的雲團：先畫一圈帶描邊的圓，再在上面疊一層不帶描邊的白，幾個圓連成一朵沒有內部線條的雲
const cloudBlob = (r) => {
  const parts = [[0, 0, r], [r * 0.8, -r * 0.35, r * 0.75], [-r * 0.8, -r * 0.3, r * 0.7], [r * 0.15, -r * 0.75, r * 0.65]]
  return parts.map(([x, y, rr]) => `<circle cx="${x}" cy="${y}" r="${rr + 2.5}" fill="#b8b0a6"/>`).join('') +   // 淺灰描邊：看起來才是白蒸汽，不是黑點
    parts.map(([x, y, rr]) => `<circle cx="${x}" cy="${y}" r="${rr - 1}" fill="#fff"/>`).join('')
}
const burst = (x, y, dx, dy, r, begin, dur = '1.1s') =>
  `<g opacity="0"><g>${cloudBlob(r)}</g>` +
  `<animate attributeName="opacity" values="0;1;1;0" keyTimes="0;0.12;0.55;1" dur="${dur}" begin="${begin}" ${loop}/>` +
  `<animateTransform attributeName="transform" type="translate" values="${x} ${y};${x + dx} ${y + dy}" keySplines="0.2 0.8 0.3 1" calcMode="spline" keyTimes="0;1" dur="${dur}" begin="${begin}" ${loop}/>` +
  `<animateTransform attributeName="transform" type="scale" additive="sum" values="0.5;1.6" dur="${dur}" begin="${begin}" ${loop}/></g>`
// 「💢」：四道彎弧拼成的十字，紅色，按心跳節奏一鼓一鼓
const vein = (x, y, s, dur = '0.7s') => {
  const arc = (rot) => `<path d="M6 -16 Q4 -6 14 -5" transform="rotate(${rot})" stroke="#e5483b" stroke-width="4.5" fill="none" stroke-linecap="round"/>`
  return `<g transform="translate(${x} ${y})"><g>${[0, 90, 180, 270].map(arc).join('')}` +
    `<animateTransform attributeName="transform" type="scale" values="${s};${s * 1.25};${s};${s * 1.1};${s}" keyTimes="0;0.15;0.35;0.5;1" dur="${dur}" ${loop}/></g></g>`
}
// 座標：人物的頭大約在 y 125～300，左右兩側大約在 x 180 / 400；蒸汽貼著頭頂兩側噴出去
const angerSteam = burst(212, 168, -110, -84, 26, '0s') + burst(368, 162, 112, -86, 27, '0.55s') +
  burst(198, 200, -118, -40, 20, '0.3s') + burst(382, 196, 120, -42, 21, '0.85s') + vein(392, 150, 2.3)
// 鼓臉：從頭頂往上一小團一小團地冒（左右稍微錯開、輪流），+ 小一點的「💢」
const angerPuff = burst(270, 132, -8, -96, 16, '0s', '1.5s') + burst(312, 128, 10, -100, 15, '0.75s', '1.5s') + vein(390, 150, 1.6, '1.1s')
// 被甩暈：頭頂三顆小星星繞圈
const dizzyStars = [0, 1, 2].map(i => `<g>${star(0, 0, 0.55, `${i * 0.1}s`, '#ffd54a', '2s')}` +
  `<animateMotion path="M290 92 m-70 0 a70 20 0 1 0 140 0 a70 20 0 1 0 -140 0" dur="1.6s" begin="-${(i * 1.6 / 3).toFixed(2)}s" ${loop}/></g>`).join('')
// 碰邊動作（claudia-pet 新加）：撞頭時頭頂轉一圈小星星（比暈乎乎的小、快，繞在舉起的雙手上方）；
// 摔倒、站不穩、趴地著地時腳邊揚起一團灰，只播一次、散開後消失（和 pokeBurst 一樣 fill="freeze"）
const bonkStars = [0, 1, 2].map(i =>
  `<g><path d="M0 -12 L3 -3 L12 0 L3 3 L0 12 L-3 3 L-12 0 L-3 -3Z" transform="scale(1.05)" fill="#ffc81f" stroke="${INK}" stroke-width="1.6" stroke-linejoin="round"/>` +
  `<animateMotion path="M290 96 m-58 0 a58 15 0 1 0 116 0 a58 15 0 1 0 -116 0" dur="1.2s" begin="-${(i * 1.2 / 3).toFixed(2)}s" ${loop}/></g>`).join('')
const landingDust = (() => {
  const once = (dur, begin) => `dur="${dur}" begin="${begin}" fill="freeze"`
  // 一團灰 = 三個疊在一起的圓，從小到大鼓起、往外飄、淡掉
  const cloud = ([x, dx, s, begin]) => `<g transform="translate(${290 + x} 524)" opacity="0">` +
    `<g><g fill="#f6efe8" stroke="#bda896" stroke-width="2.4">` +
    `<circle cx="-14" cy="4" r="15"/><circle cx="12" cy="2" r="17"/><circle cx="0" cy="-10" r="16"/></g>` +
    `<animateTransform attributeName="transform" type="scale" values="${s * .35};${s}" ${once('.9s', begin)}/></g>` +
    `<animateTransform attributeName="transform" type="translate" values="0 0;${dx} -18" additive="sum" ${once('.9s', begin)}/>` +
    `<animate attributeName="opacity" values="0;.95;.8;0" keyTimes="0;.12;.55;1" ${once('.9s', begin)}/></g>`
  return [[-150, -50, 2.1, '0s'], [150, 50, 2.1, '0s'], [-90, -26, 1.6, '.05s'], [90, 26, 1.6, '.05s']].map(cloud).join('')
})()
const named = { victory: fxVictory }

// ---- 按時段 / 節日打招呼的環境特效 ----
// 和角色有關的東西（茶杯、裝扮、道具）都畫在立繪裡；這裡只做氛圍，放在兩側（x<95 或 x>485）和頭頂上方（y<105），不壓人物
const fxOnce = (dur, begin = '0s') => `dur="${dur}" begin="${begin}" fill="freeze"`
// 入場：從透明淡入並輕輕落位
const fxEnter = (dy = 12, dur = '0.7s') =>
  `<animate attributeName="opacity" values="0;1" ${fxOnce(dur)}/><animateTransform attributeName="transform" type="translate" values="0 ${dy};0 0" ${fxOnce(dur)} additive="sum"/>`
// 從上往下飄落的小東西：shape(i) 返回以 (0,0) 為中心的圖形
const fall = (xs, shape, { dur = 4, dy = 300, sway = 14, y0 = -10, spin = 0 } = {}) => xs.map((x, i) => {
  const d = `${(dur + (i % 3) * 0.6).toFixed(1)}s`, b = `${(i * 0.53).toFixed(2)}s`
  return `<g transform="translate(${x} ${y0 + (i % 4) * 18})" opacity="0"><g>${shape(i)}` +
    (spin ? `<animateTransform attributeName="transform" type="rotate" values="0;${spin * (i % 2 ? 1 : -1)}" dur="${d}" begin="${b}" ${loop}/>` : '') +
    `</g>${fadeLoop(d, b)}<animateTransform attributeName="transform" type="translate" values="0 0;${sway} ${dy * 0.5};${-sway / 2} ${dy}" dur="${d}" begin="${b}" ${loop} additive="sum"/></g>`
}).join('')
// 從下往上升起
const ascend = (pts, shape, { dur = 5, dy = -220 } = {}) => pts.map(([x, y], i) => {
  const d = `${(dur + (i % 3) * 0.7).toFixed(1)}s`, b = `${(i * 0.9).toFixed(2)}s`
  return `<g transform="translate(${x} ${y})" opacity="0">${shape(i)}${fadeLoop(d, b)}${rise(d, b, dy, i % 2 ? 10 : -10)}</g>`
}).join('')
const SIDES = [22, 48, 74, 506, 532, 558]

const sunDefs = `<defs><radialGradient id="fxSun" cx="40%" cy="38%" r="65%"><stop offset="0" stop-color="#fff6c8"/><stop offset="0.55" stop-color="#ffd25e"/><stop offset="1" stop-color="#f5a623"/></radialGradient></defs>`
const sun = (x, y, r, raysDur = '14s') => {
  const rays = Array.from({ length: 10 }, (_, i) => {
    const a = i * 36, long = i % 2 === 0
    return `<path d="M0 ${-(r + 8)} L${long ? 5 : 4} ${-(r + (long ? 22 : 16))} L${long ? -5 : -4} ${-(r + (long ? 22 : 16))}Z" transform="rotate(${a})" fill="#ffc94a" stroke="${INK}" stroke-width="1.5" stroke-linejoin="round"/>`
  }).join('')
  return `<g transform="translate(${x} ${y})"><g>${rays}<animateTransform attributeName="transform" type="rotate" values="0;360" dur="${raysDur}" ${loop}/></g>` +
    `<circle r="${r}" fill="url(#fxSun)" stroke="${INK}" stroke-width="2.5"/><ellipse cx="${-r * 0.35}" cy="${-r * 0.4}" rx="${r * 0.28}" ry="${r * 0.18}" fill="#fff" opacity="0.7"/></g>`
}
const fxCloud = (x, y, s, dur, dx) =>
  `<g transform="translate(${x} ${y}) scale(${s})"><path d="M-34 10 a14 14 0 0 1 4 -27 a20 20 0 0 1 36 -6 a16 16 0 0 1 26 13 a12 12 0 0 1 -2 20z" fill="#fff" stroke="${INK}" stroke-width="2.2"/>` +
  `<path d="M-24 4 a10 10 0 0 1 10 -10" stroke="#dfe8f5" stroke-width="3" fill="none" stroke-linecap="round"/>` +
  `<animateTransform attributeName="transform" type="translate" values="0 0;${dx} 0;0 0" dur="${dur}" ${loop} additive="sum"/></g>`

// 早上：右上角太陽昇起，光芒慢慢轉
const fxMorning = `${sunDefs}<g>${sun(520, 72, 26)}${fxEnter(40, '1.4s')}</g>` +
  star(60, 150, 0.7, '0.4s', '#ffd98a', '2.6s') + star(40, 260, 0.5, '1.3s', '#ffd98a', '2.6s')
// 中午：頭頂高處的太陽 + 兩朵飄過的雲
const fxNoon = `${sunDefs}<g>${sun(70, 64, 24, '10s')}${fxEnter(-20, '0.9s')}</g>` +
  `<g>${fxCloud(512, 70, 0.9, '6s', -14)}${fxEnter(0, '1s')}</g><g>${fxCloud(530, 170, 0.6, '7s', 10)}${fxEnter(0, '1.4s')}</g>`
// 下午：兩側飄落的暖色花瓣
const petal = i => `<path d="M0 -9 C7 -6 7 5 0 9 C-7 5 -7 -6 0 -9Z" fill="${['#ffc1a8', '#ffd7a0', '#f9a98b'][i % 3]}" stroke="${INK}" stroke-width="1.4"/><path d="M0 -6 V6" stroke="#e98e6f" stroke-width="1"/>`
const fxAfternoon = fall(SIDES, petal, { dur: 4.4, dy: 360, sway: 18, spin: 220 })
// 晚上：兩側一閃一閃、慢慢飄的螢火蟲
const firefly = i => `<circle r="9" fill="#fff3b0" opacity="0.35"/><circle r="4" fill="#ffe066" stroke="#d9a21b" stroke-width="1.2"/>`
const fxEvening = ascend([[40, 300], [70, 380], [30, 200], [520, 320], [548, 240], [505, 400]], firefly, { dur: 4.2, dy: -90 })
// 深夜：彎月 + 閃爍的星星 + 偶爾一顆流星
const moonDefs = `<defs><linearGradient id="fxMoon" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#fff8d6"/><stop offset="1" stop-color="#f2cf6b"/></linearGradient></defs>`
const crescent = (x, y, s) => `<g transform="translate(${x} ${y}) scale(${s})"><path d="M0 -30 a30 30 0 1 0 26 45 a24 24 0 1 1 -26 -45z" fill="url(#fxMoon)" stroke="${INK}" stroke-width="2.5" stroke-linejoin="round"/>` +
  `<circle cx="-12" cy="6" r="3" fill="#e8c35a" opacity="0.7"/><circle cx="-6" cy="18" r="2" fill="#e8c35a" opacity="0.7"/></g>`
// 流星：頭沿斜線劃過，尾巴晚一點出發跟著走，所以先拖出一道光、再收短消失（不是一整根線平移）
const shootingStar = (() => {
  const [x0, y0, x1, y1] = [570, 12, 380, 88], t = 'dur="6s" ' + loop
  const kt = 'keyTimes="0;0.6;0.72;1"', ktTail = 'keyTimes="0;0.63;0.76;1"'
  return `<defs><linearGradient id="fxTail" gradientUnits="userSpaceOnUse" x1="${x0}" y1="${y0}" x2="${x1}" y2="${y1}"><stop offset="0" stop-color="#fff3c4" stop-opacity="0"/><stop offset="1" stop-color="#fffbe6"/></linearGradient></defs>` +
    `<line x1="${x0}" y1="${y0}" x2="${x0}" y2="${y0}" stroke="url(#fxTail)" stroke-width="3" stroke-linecap="round">` +
    `<animate attributeName="x2" values="${x0};${x0};${x1};${x1}" ${kt} ${t}/><animate attributeName="y2" values="${y0};${y0};${y1};${y1}" ${kt} ${t}/>` +
    `<animate attributeName="x1" values="${x0};${x0};${x1};${x1}" ${ktTail} ${t}/><animate attributeName="y1" values="${y0};${y0};${y1};${y1}" ${ktTail} ${t}/></line>` +
    `<circle r="3.2" fill="#fff" opacity="0"><animate attributeName="cx" values="${x0};${x0};${x1};${x1}" ${kt} ${t}/><animate attributeName="cy" values="${y0};${y0};${y1};${y1}" ${kt} ${t}/>` +
    `<animate attributeName="opacity" values="0;0;1;0;0" keyTimes="0;0.6;0.62;0.72;1" ${t}/></circle>`
})()
const fxNight = `${moonDefs}<g>${crescent(66, 76, 1)}${fxEnter(16, '1.2s')}</g>` +
  star(140, 36, 0.6, '0s', '#fff3c4', '2.2s') + star(500, 90, 0.8, '0.7s', '#fff3c4', '2.4s') + star(548, 190, 0.5, '1.4s', '#fff3c4', '2s') +
  star(30, 220, 0.5, '1.1s', '#fff3c4', '2.6s') + shootingStar

// 萬聖節：兩側撲扇翅膀的小蝙蝠
const bat = (path, dur, begin) => `<g opacity="0"><g><path d="M0 0 C-6 -10 -14 -12 -22 -6 C-18 -4 -16 0 -18 4 C-12 0 -6 2 0 6 C6 2 12 0 18 4 C16 0 18 -4 22 -6 C14 -12 6 -10 0 0Z" fill="#3b2a3f" stroke="${INK}" stroke-width="1.6" stroke-linejoin="round"/>` +
  `<circle cx="-3" cy="-1" r="1.4" fill="#ffd34d"/><circle cx="3" cy="-1" r="1.4" fill="#ffd34d"/>` +
  `<animateTransform attributeName="transform" type="scale" values="1 1;1 0.35;1 1" dur="0.32s" ${loop}/></g>` +
  `<animate attributeName="opacity" values="0;1" ${fxOnce('0.6s', begin)}/><animateMotion path="${path}" dur="${dur}" begin="${begin}" ${loop}/></g>`
const fxHalloween = bat('M60 120 C20 90 90 60 50 30 C10 0 100 10 70 60 C40 110 100 140 60 120', '5s', '0s') +
  bat('M520 90 C560 60 490 40 530 20 C570 0 480 10 510 60 C540 110 480 120 520 90', '6s', '0.6s') +
  bat('M540 260 C570 230 500 220 530 200 C560 180 500 170 520 230 C540 290 510 290 540 260', '5.5s', '1.2s')
// 聖誕：雪花飄落
const flake = i => `<g transform="scale(${[1, 0.75, 0.9][i % 3]})"><circle r="7" fill="#fff" stroke="#9fb6d6" stroke-width="1.6"/>` +
  `<path d="M0 -5 V5 M-4.3 -2.5 L4.3 2.5 M-4.3 2.5 L4.3 -2.5" stroke="#9fb6d6" stroke-width="1.3" stroke-linecap="round"/></g>`
const fxChristmas = fall([...SIDES, 140, 440, 200, 380], flake, { dur: 5.2, dy: 420, sway: 16, spin: 120 })
// 元旦：兩側煙花一朵朵綻放
const firework = (x, y, color, begin) => {
  const rays = Array.from({ length: 12 }, (_, i) => {
    const a = (i * 30) * Math.PI / 180, x2 = (Math.cos(a) * 34).toFixed(1), y2 = (Math.sin(a) * 34).toFixed(1)
    return `<line x1="${(x2 * 0.35).toFixed(1)}" y1="${(y2 * 0.35).toFixed(1)}" x2="${x2}" y2="${y2}" stroke="${color}" stroke-width="3.2" stroke-linecap="round"/>` +
      `<circle cx="${x2}" cy="${y2}" r="2.6" fill="#fff6c8"/>`
  }).join('')
  return `<g transform="translate(${x} ${y})"><g opacity="0">${rays}<circle r="5" fill="#fff6c8"/>` +
    `<animate attributeName="opacity" values="0;1;1;0" keyTimes="0;0.08;0.5;1" dur="2.4s" begin="${begin}" ${loop}/>` +
    `<animateTransform attributeName="transform" type="scale" values="0.2;1;1.15" keyTimes="0;0.35;1" dur="2.4s" begin="${begin}" ${loop}/></g></g>`
}
const fxNewYear = firework(70, 90, '#ff6b81', '0s') + firework(512, 70, '#ffd54a', '0.8s') + firework(530, 210, '#5b8def', '1.6s') + firework(50, 230, '#7ed957', '1.2s')
// 春節：兩角掛著搖晃的紅燈籠 + 金色閃光
const lanternDefs = `<defs><radialGradient id="fxLantern" cx="40%" cy="35%" r="70%"><stop offset="0" stop-color="#ff8a6b"/><stop offset="0.6" stop-color="#e5352b"/><stop offset="1" stop-color="#b81f1a"/></radialGradient></defs>`
const redLantern = (x, s, begin) => `<g transform="translate(${x} 0) scale(${s})"><g>` +
  `<line x1="0" y1="0" x2="0" y2="34" stroke="${INK}" stroke-width="2"/>` +
  `<rect x="-10" y="32" width="20" height="7" rx="2" fill="#f2c14e" stroke="${INK}" stroke-width="1.6"/>` +
  `<ellipse cx="0" cy="64" rx="30" ry="26" fill="url(#fxLantern)" stroke="${INK}" stroke-width="2.4"/>` +
  `<path d="M-14 42 Q-22 64 -14 86 M0 38 V90 M14 42 Q22 64 14 86" stroke="#9e1915" stroke-width="1.4" fill="none" opacity="0.7"/>` +
  `<ellipse cx="-10" cy="54" rx="6" ry="9" fill="#ffb59e" opacity="0.6"/>` +
  `<rect x="-10" y="88" width="20" height="7" rx="2" fill="#f2c14e" stroke="${INK}" stroke-width="1.6"/>` +
  `<path d="M-5 95 V114 M0 95 V118 M5 95 V114" stroke="#f2c14e" stroke-width="2.4" stroke-linecap="round"/>` +
  `<animateTransform attributeName="transform" type="rotate" values="-6;6;-6" dur="2.6s" begin="${begin}" ${loop}/></g></g>`
const fxSpring = `${lanternDefs}<g>${redLantern(52, 0.95, '0s')}${fxEnter(-30, '0.9s')}</g><g>${redLantern(528, 0.95, '0.6s')}${fxEnter(-30, '1.1s')}</g>` +
  star(60, 230, 0.9, '0.3s', '#ffd54a') + star(520, 250, 1, '0.9s', '#ffd54a') + star(40, 330, 0.6, '1.4s', '#ffd54a') + star(548, 350, 0.7, '0.5s', '#ffd54a')
// 元宵：孔明燈慢慢升起
const skyLantern = i => `<g transform="scale(${[1, 0.8, 0.9][i % 3]})"><ellipse cx="0" cy="4" rx="20" ry="8" fill="#ffd27a" opacity="0.35"/>` +
  `<path d="M-13 -20 Q0 -26 13 -20 L10 12 Q0 15 -10 12Z" fill="#ffb347" stroke="${INK}" stroke-width="2" stroke-linejoin="round"/>` +
  `<path d="M-5 -18 Q-7 -4 -5 10" stroke="#fff1c9" stroke-width="2.4" fill="none" opacity="0.8"/>` +
  `<ellipse cx="0" cy="12" rx="10" ry="2.6" fill="#ffe066" stroke="${INK}" stroke-width="1.4"/></g>`
const fxLantern = ascend([[46, 440], [80, 360], [30, 300], [520, 430], [550, 350], [500, 280]], skyLantern, { dur: 6, dy: -300 })
// 端午：竹葉飄落
const leaf = i => `<path d="M0 -14 C8 -8 8 8 0 14 C-8 8 -8 -8 0 -14Z" fill="${i % 2 ? '#7fbf6a' : '#5ea85a'}" stroke="${INK}" stroke-width="1.5"/><path d="M0 -12 V12" stroke="#3f7d43" stroke-width="1.2"/>`
const fxDragonBoat = fall(SIDES, leaf, { dur: 4.6, dy: 330, sway: 20, spin: 160 })
// 中秋：右上角一輪圓月 + 桂花飄落
const fullMoon = `<defs><radialGradient id="fxFull" cx="42%" cy="40%" r="62%"><stop offset="0" stop-color="#fffbe6"/><stop offset="0.7" stop-color="#ffe49a"/><stop offset="1" stop-color="#f3c85c"/></radialGradient></defs>` +
  `<g transform="translate(512 74)"><circle r="46" fill="#fff3c4" opacity="0.35"/><circle r="34" fill="url(#fxFull)" stroke="${INK}" stroke-width="2.5"/>` +
  `<circle cx="10" cy="-8" r="5" fill="#ecc96b" opacity="0.6"/><circle cx="-10" cy="10" r="3.5" fill="#ecc96b" opacity="0.6"/><circle cx="14" cy="14" r="2.5" fill="#ecc96b" opacity="0.6"/>` +
  `<animate attributeName="opacity" values="0;1" ${fxOnce('1.4s')}/></g>`
const osmanthus = i => `<g fill="#ffb627" stroke="${INK}" stroke-width="1">${[0, 90, 180, 270].map(a => `<ellipse cx="0" cy="-3.6" rx="2.4" ry="3.4" transform="rotate(${a})"/>`).join('')}<circle r="1.6" fill="#fff1b0" stroke="none"/></g>`
const fxMidAutumn = fullMoon + fall([22, 52, 82, 470, 540, 560], osmanthus, { dur: 4.8, dy: 320, sway: 14, spin: 180, y0: 140 })

const GREET_FX = {
  greet_morning: fxMorning, greet_noon: fxNoon, greet_afternoon: fxAfternoon, greet_evening: fxEvening, greet_night: fxNight,
  fest_halloween: fxHalloween, fest_christmas: fxChristmas, fest_newyear: fxNewYear, fest_spring: fxSpring, fest_lantern: fxLantern,
  fest_dragonboat: fxDragonBoat, fest_midautumn: fxMidAutumn,
}
Object.assign(AURA, {
  greet_morning: ['#ffe2a8', 0.5], greet_noon: ['#fff0a8', 0.5], greet_afternoon: ['#ffd2b8', 0.45], greet_evening: ['#ffc98a', 0.5],
  greet_night: ['#9fb0e8', 0.45],
  fest_halloween: ['#ffb36b', 0.5], fest_christmas: ['#cfe6ff', 0.5], fest_newyear: ['#ffe08a', 0.6], fest_spring: ['#ff9b8a', 0.55],
  fest_lantern: ['#ffcf8a', 0.55], fest_dragonboat: ['#a8e0b8', 0.5], fest_midautumn: ['#ffe7a3', 0.55],
})

// 每個姿態周圍的細節
const surroundings = (p      )         => {
  switch (p) {
    case 'idle': return star(80, 180, 0.6, '0s', '#ffc58a', '3s') + star(500, 260, 0.5, '1.5s', '#ffc58a', '3s')
    case 'listening': return chatCard
    case 'asking': return choiceCard
    case 'update': return star(80, 190, 0.9, '0.6s', '#ffd54a') + star(548, 360, 0.8, '0.2s', '#ffd54a')
    case 'thinking': return thoughtCloud
    case 'reading': return viewerCard + floatingGlyphs
    case 'writing': return editorCard
    case 'running': return terminal
    case 'searching': return magnifier + browser
    case 'delegating': return taskCard  // 子任務依次完成；「派出分身」交給立繪表現
    case 'happy': return checklist + confetti + star(500, 170, 1, '0.5s') + star(548, 392, 0.9, '0.3s')
    case 'proud': return trophy + crown + star(510, 140, 1.1, '0.4s', '#ffd54a') + star(548, 330, 0.8, '0.2s', '#ffd54a')
    case 'oops': return errorCard
    case 'surprised': return pokeBurst
    case 'pat': return heart(440, 160, 1.8, '0s') + heart(480, 220, 1.3, '0.7s') + heart(110, 190, 1.5, '1.1s') + heart(90, 280, 1.1, '1.6s')
    case 'sleeping': return moonStars + zz
    case 'tired': return battery + gloom
    case 'hum': return musicCard + note(40, 250, '♪', '0s', '#e07a9a') + note(70, 290, '♫', '1.2s')
    case 'stretch': return stretchGlow
    case 'yawn': return yawnBubble
    case 'drawing': return easelCard
    case 'redhot': return angerSteam
    case 'puffed': return angerPuff
    case 'dizzy': return dizzyStars
    case 'bonk': return bonkStars
    case 'fallen': case 'stagger': case 'faceplant': return landingDust
    case 'coaxed': case 'forgiven': return heart(440, 160, 1.4, '0s') + heart(110, 200, 1.1, '0.8s')
  }
  return GREET_FX[p]
}

// 多工作階段的小卡片：每個對話正在做的事只取主要的那個道具（不帶星星、綵帶這些散在四周的點綴），網頁裁好放進桌寵兩側
const cardProp = (p      )         => {
  switch (p) {
    case 'listening': return chatCard
    case 'asking': return choiceCard
    case 'reading': return viewerCard
    case 'writing': case 'compact': return editorCard
    case 'running': return terminal
    case 'searching': return browser
    case 'delegating': return taskCard
    case 'drawing': return easelCard
    case 'oops': case 'surprised': return errorCard
    case 'happy': case 'proud': return checklist
  }
  return thoughtCloud
}

window.ClaudiaFx = { surroundings, named, cardProp, AURA, CW, CH, AX, AY, AW, AH }
