// The film, as a page that can draw itself at any moment: window.renderAt(seconds). Nothing here runs on a clock,
// so the same moment always draws the same picture, and render.mjs can photograph it frame by frame.
//
// It is given (by render.mjs, through window.init) the narration's timeline, so every change of picture is tied to
// the sentence or the word it belongs to: change narration.json, run narrate.mjs, and the picture follows.
'use strict'

const WX = 80, WY = 124, WW = 1760, WH = 880          // the window a screen of the site is shown in
const PAGE = '#f4f6f9'
let T, S
const imgs = {}
const $ = (id) => document.getElementById(id)
const clamp = (v, a, b) => Math.max(a, Math.min(b, v))
const seg = (t, a, b) => clamp((t - a) / (b - a), 0, 1)
const ease = (p) => (p < 0.5 ? 4 * p * p * p : 1 - Math.pow(-2 * p + 2, 3) / 2)
const out = (p) => 1 - Math.pow(1 - p, 3)
const lerp = (a, b, p) => a + (b - a) * p
const show = (t, from, to, fade = 0.25) => Math.min(seg(t, from, from + fade), 1 - seg(t, to - fade, to))

const scene = (id) => T.scenes.find((s) => s.id === id)
const line = (id, i) => scene(id).lines[i]
const cue = (id, i, words) => { const c = line(id, i).cues[words]; if (c === undefined) throw new Error('no cue ' + words); return c }

// ------------------------------------------------------------------ a screen of the site, with a camera

/** Where the camera looks: the whole page, or the named things on it with some room around them. */
function resolve(focus, shot) {
  const s = S[shot]
  if (!focus || focus === 'page') return { x: 0, y: 0, w: s.w, h: s.w / 2 }
  let u = null
  for (const m of focus.marks) {
    const r = s.marks[m]
    if (!r) continue
    u = u ? { x: Math.min(u.x, r.x), y: Math.min(u.y, r.y), w: Math.max(u.x + u.w, r.x + r.w) - Math.min(u.x, r.x), h: Math.max(u.y + u.h, r.y + r.h) - Math.min(u.y, r.y) } : { ...r }
  }
  if (!u) return { x: 0, y: 0, w: s.w, h: s.w / 2 }
  if (focus.below) u.h += focus.below
  if (focus.above) { u.y -= focus.above; u.h += focus.above }
  const pad = focus.pad ?? 40
  const w = Math.min(s.w, focus.maxW ?? s.w, Math.max(u.w + 2 * pad, (u.h + 2 * pad) * 2, focus.minW ?? 0))
  const h = w / 2
  return { x: clamp(u.x + u.w / 2 - w / 2, 0, s.w - w), y: clamp(u.y + u.h / 2 - h / 2 + (focus.dy ?? 0), 0, Math.max(0, s.h - h)), w, h }
}
// While it rests on something the camera keeps creeping in, a little, so the picture is never quite still.
const drift = (r, p) => ({ x: r.x + r.w * 0.012 * p, y: r.y + r.h * 0.012 * p, w: r.w * (1 - 0.024 * p), h: r.h * (1 - 0.024 * p) })

function camera(cfg, t, shot) {
  const k = cfg.camera
  let i = 0
  for (let j = 0; j < k.length; j++) if (k[j].at <= t) i = j
  const dur = k[i].dur ?? 1.2
  const until = k[i + 1]?.at ?? cfg.end
  const b = drift(resolve(k[i].focus, shot), seg(t, k[i].at + (i ? dur : 0), until))
  if (i === 0) return b
  const a = drift(resolve(k[i - 1].focus, shot), 1)
  const p = ease(seg(t, k[i].at, k[i].at + dur))
  return { x: lerp(a.x, b.x, p), y: lerp(a.y, b.y, p), w: lerp(a.w, b.w, p), h: lerp(a.h, b.h, p) }
}

function draw(ctx, shot, cam, alpha = 1, clip = null) {
  const img = imgs[shot], k = img.naturalWidth / S[shot].w, scale = WW / cam.w
  ctx.save()
  ctx.globalAlpha = alpha
  if (clip) {
    ctx.beginPath()
    ctx.rect((clip.x - cam.x) * scale, (clip.y - cam.y) * scale, clip.w * scale, clip.h * scale)
    ctx.clip()
  }
  ctx.imageSmoothingQuality = 'high'
  ctx.drawImage(img, cam.x * k, cam.y * k, cam.w * k, cam.h * k, 0, 0, WW, WH)
  ctx.restore()
}

/** Draws one of the screen scenes at t: the state the page is in, the camera, the rings, the pointer and the words. */
function drawScreen(cfg, t) {
  $('chip').firstElementChild.textContent = cfg.chip
  $('chip').lastElementChild.textContent = typeof cfg.title === 'function' ? cfg.title(t) : cfg.title
  ;[...$('pips').children].forEach((p, i) => { p.className = cfg.step === i + 1 ? 'on' : (cfg.step ?? 5) > i + 1 ? 'done' : '' })

  const st = cfg.states
  let k = 0
  for (let j = 0; j < st.length; j++) if (st[j].at <= t) k = j
  const cur = st[k], prev = st[k - 1]
  const cam = camera(cfg, t, cur.shot)
  const ctx = $('shot').getContext('2d')
  ctx.fillStyle = PAGE
  ctx.fillRect(0, 0, WW, WH)
  const full = cur.full ?? cur.at, fade = cur.fade ?? 0.18
  if (prev && t < full + fade) {
    draw(ctx, prev.shot, camera(cfg, cur.cut ? cur.at - 0.001 : t, prev.shot))
    // What is typed or chosen appears in its own box first, left to right, the way typing does.
    for (const step of cur.steps ?? []) {
      const p = seg(t, step.from, step.to), r = S[cur.shot].marks[step.mark]
      if (p <= 0 || !r) continue
      const text = Math.min(r.w, step.width ?? r.w)
      const shown = p >= 1 ? r.w + 4 : 10 + text * p
      // A box of several lines fills a line at a time: rows says which part of its height this step is.
      const [y0, y1] = step.rows ?? [0, 1]
      const top = r.y - 2 + (r.h + 4) * y0, tall = (r.h + 4) * (y1 - y0)
      const scale = WW / cam.w
      if (step.clear) {      // the grey hint in an empty box goes as soon as the first letter is typed
        ctx.fillStyle = '#fff'
        ctx.fillRect((r.x + 3 - cam.x) * scale, (r.y + 3 - cam.y) * scale, (r.w - 22) * scale, (r.h - 6) * scale)
      }
      draw(ctx, cur.shot, cam, 1, { x: r.x - 2, y: top, w: shown, h: tall })
      if (p < 1 && step.width) {
        ctx.fillStyle = '#1d2433'
        ctx.fillRect((r.x - 2 + shown - cam.x) * scale, (top + 7 - cam.y) * scale, 2.5, Math.min(tall - 12, 22) * scale)
      }
    }
    if (t >= full) draw(ctx, cur.shot, cam, seg(t, full, full + fade))
  } else draw(ctx, cur.shot, cam)

  const scale = WW / cam.w
  const at = (mark, fx = 0.5, fy = 0.5) => {
    const r = S[cur.shot].marks[mark] ?? (prev && S[prev.shot].marks[mark])
    return r ? { x: (r.x + r.w * fx - cam.x) * scale, y: (r.y + r.h * fy - cam.y) * scale } : null
  }

  // Rings round the thing being talked about.
  let rings = ''
  for (const r of cfg.rings ?? []) {
    const a = show(t, r.from, r.to)
    const m = S[cur.shot].marks[r.mark]
    if (a <= 0 || !m || (r.shot && r.shot !== cur.shot)) continue
    const pad = r.pad ?? 8
    const x = (m.x - pad - cam.x) * scale, y = (m.y - pad - (r.above ?? 0) - cam.y) * scale
    const w = (m.w + 2 * pad) * scale, h = (m.h + 2 * pad + (r.below ?? 0) + (r.above ?? 0)) * scale
    rings += `<div class="ring" style="left:${x}px;top:${y}px;width:${w}px;height:${h}px;opacity:${a}">${r.label ? `<em class="${r.side ?? 'top'}">${r.label}</em>` : ''}</div>`
  }
  $('over').innerHTML = rings

  // The pointer.
  const path = cfg.cursor ?? []
  const cursor = $('cursor'), ripple = $('ripple')
  ripple.style.opacity = 0
  if (!path.length) cursor.style.opacity = 0
  else {
    const where = (c) => (c.pos ? { x: c.pos[0] - WX, y: c.pos[1] - WY } : at(c.mark, c.fx, c.fy)) ?? { x: WW / 2, y: WH / 2 }
    let i = 0
    for (let j = 0; j < path.length; j++) if (path[j].at - (path[j].dur ?? 0.7) <= t) i = j
    const to = where(path[i]), from = i ? where(path[i - 1]) : to
    const p = ease(seg(t, path[i].at - (path[i].dur ?? 0.7), path[i].at))
    const x = WX + lerp(from.x, to.x, p), y = WY + lerp(from.y, to.y, p)
    const first = path[0].at - (path[0].dur ?? 0.7)
    cursor.style.opacity = Math.min(seg(t, first, first + 0.3), 1 - seg(t, cfg.cursorOff ?? 1e9, (cfg.cursorOff ?? 1e9) + 0.3))
    let press = 1
    for (const c of path) {
      if (!c.click) continue
      const q = seg(t, c.at, c.at + 0.5)
      if (q > 0 && q < 1) {
        const size = 24 + 90 * out(q)
        Object.assign(ripple.style, { left: `${x - size / 2}px`, top: `${y - size / 2}px`, width: `${size}px`, height: `${size}px`, opacity: 1 - q })
        if (q < 0.3) press = 0.86
      }
    }
    cursor.style.transform = `translate(${x}px, ${y}px) scale(${press})`
  }

  // The words under the window.
  let words = '', alpha = 0
  for (const b of cfg.beats ?? []) {
    const a = show(t, b.from, b.to, 0.3)
    if (a > alpha) { alpha = a; words = b.html }
  }
  $('beat').innerHTML = `<span>${words}</span>`
  $('beat').style.opacity = alpha
  $('beat').style.transform = `translateY(${(1 - alpha) * 10}px)`

  $('cards').style.opacity = 0
  $('endcard').style.opacity = 0
  cfg.extra?.(t, cam)
}

/** Shows a piece of a picture in a box: the two sides of the card are cut out of the Card Design screen. */
function crop(el, shot, mark, width, left, top) {
  const r = S[shot].marks[mark], f = width / r.w
  Object.assign(el.style, { left: `${left}px`, top: `${top}px`, width: `${width}px`, height: `${r.h * f}px`, backgroundImage: `url(build/${S[shot].file})`,
    backgroundSize: `${S[shot].w * f}px auto`, backgroundPosition: `${-r.x * f}px ${-r.y * f}px` })
  return { f, h: r.h * f }
}

// ------------------------------------------------------------------ the scenes

let SCENES

function build() {
  const hud = document.createElement('div')
  hud.className = 'layer'
  hud.id = 'sHud'
  hud.append($('chip'), $('pips'), $('beat'))
  $('stage').append(hud)
  const typed = (n) => 16 + n * 8.3

  // ---- Step 1: Enter Card ----
  const E = scene('enter'), e = (i) => line('enter', i)
  const say = cue('enter', 2, 'Say how'), offer = cue('enter', 2, 'choose what'), guest = cue('enter', 2, 'and add the guest')
  const pick = cue('enter', 3, 'Then pick'), what = cue('enter', 3, 'and what happened'), save = cue('enter', 4, 'Press Save')
  const enter = {
    chip: 'STEP 1', title: 'Enter Card', step: 1, end: E.end,
    states: [
      { at: E.start, shot: 'enter-0' },
      { at: say + 1.0, shot: 'enter-1' },
      { at: offer + 0.95, shot: 'enter-2' },
      { at: guest + 0.3, shot: 'enter-3', full: guest + 1.05, steps: [{ mark: 'first', from: guest + 0.3, to: guest + 0.65, width: typed(5) }, { mark: 'last', from: guest + 0.7, to: guest + 1.05, width: typed(7) }] },
      { at: guest + 1.2, shot: 'enter-4', full: guest + 2.55, steps: [{ mark: 'street', from: guest + 1.2, to: guest + 1.85, width: typed(16) }, { mark: 'city', from: guest + 1.9, to: guest + 2.2, width: typed(11) },
        { mark: 'state', from: guest + 2.25, to: guest + 2.35, width: typed(2) }, { mark: 'zip', from: guest + 2.4, to: guest + 2.55, width: typed(5) }] },
      { at: pick + 0.75, shot: 'enter-6', full: what + 0.3, steps: [{ mark: 'phone', from: pick + 0.75, to: pick + 0.76 }, { mark: 'restaurant', from: pick + 0.75, to: pick + 0.85 }, { mark: 'reason', from: what - 0.35, to: what - 0.25 }] },
      { at: what + 0.35, shot: 'enter-7', full: save - 0.1, steps: [{ mark: 'details', from: what + 0.35, to: save - 0.45, width: 495, rows: [0, 0.42], clear: true }, { mark: 'details', from: save - 0.45, to: save - 0.15, width: typed(9), rows: [0.42, 1] }] },
      { at: save + 1.25, shot: 'enter-8', fade: 0.2, cut: true },
    ],
    camera: [
      { at: E.start, focus: 'page' },
      { at: e(1).from - 0.2, focus: { marks: ['source'], pad: 12, minW: 1359, dy: 60 }, dur: 1.6 },
      { at: offer - 0.35, focus: { marks: ['offer'], minW: 1000, dy: 40 }, dur: 1.1 },
      { at: guest - 0.75, focus: { marks: ['first', 'last', 'phone'], pad: 60, minW: 900 }, dur: 1.0 },
      { at: pick - 0.5, focus: { marks: ['restaurant', 'details'], pad: 30, dy: 40 }, dur: 1.1 },
      { at: save - 0.45, focus: { marks: ['save'], minW: 1150, dy: -120 }, dur: 1.0 },
      { at: save + 1.25, focus: { marks: ['saved'], pad: 12, minW: 1359, dy: 150 }, dur: 0.01 },
    ],
    cursor: [
      { at: e(1).from + 0.6, pos: [1500, 760], dur: 0.2 },
      { at: say + 0.9, mark: 'sourcePick', fx: 0.06, fy: 0.42, dur: 0.9, click: true },
      { at: offer + 0.85, mark: 'offer', fx: 0.6, dur: 0.85, click: true },
      { at: guest + 0.25, mark: 'first', fx: 0.3, dur: 0.75, click: true },
      { at: guest + 1.15, mark: 'street', fx: 0.3, dur: 0.3 },
      { at: pick + 0.65, mark: 'restaurant', fx: 0.7, dur: 0.9, click: true },
      { at: what - 0.45, mark: 'reason', fx: 0.7, dur: 0.6, click: true },
      { at: what + 0.3, mark: 'details', fx: 0.2, fy: 0.4, dur: 0.5, click: true },
      { at: save + 1.1, mark: 'save', dur: 0.9, click: true },
    ],
    cursorOff: save + 1.6,
    rings: [
      { from: e(0).from - 0.2, to: e(1).from - 0.1, mark: 'menuEnter', pad: 2, label: 'Enter Card', side: 'right' },
      { from: save + 1.9, to: E.end - 0.3, mark: 'saved', pad: 6 },
    ],
    beats: [
      { from: e(0).from - 0.3, to: e(1).from - 0.2, html: 'It is the first thing in the menu' },
      { from: e(1).from, to: say - 0.2, html: 'A call, a message, a survey, or a word at the counter' },
      { from: say, to: offer - 0.1, html: '<b>1</b>&ensp;How the comment came in' },
      { from: offer, to: guest - 0.1, html: '<b>2</b>&ensp;What you are offering' },
      { from: guest, to: pick - 0.2, html: '<b>3</b>&ensp;The guest’s name and mailing address' },
      { from: pick, to: save - 0.2, html: '<b>4</b>&ensp;The restaurant, the visit, and what happened' },
      { from: save, to: save + 1.5, html: '<b>5</b>&ensp;Save card' },
      { from: save + 1.6, to: E.end - 0.2, html: 'Saved. The guest is on your list.' },
    ],
  }

  // ---- Step 2: send the card ----
  const D = scene('send'), d = (i) => line('send', i)
  const mailed = cue('send', 2, 'Choose Mailed'), stamps = cue('send', 3, 'Or choose'), print = cue('send', 3, 'print the cards')
  const cName = cue('send', 4, "your restaurant's name"), cOffer = cue('send', 4, 'the offer'), cCode = cue('send', 4, 'and a code')
  const cardsFrom = d(4).from - 0.7
  const send = {
    chip: 'STEP 2', title: 'Send the card', step: 2, end: D.end,
    states: [
      { at: D.start, shot: 'print-0' },
      { at: mailed + 0.95, shot: 'print-1' },
      { at: stamps + 1.05, shot: 'print-0' },
    ],
    camera: [
      { at: D.start, focus: 'page' },
      { at: d(1).from - 0.4, focus: { marks: ['list'], pad: 12, dy: -30 }, dur: 1.3 },
      { at: mailed - 0.7, focus: { marks: ['mailed', 'stamps'], pad: 30, dy: 10 }, dur: 1.1 },
      { at: print - 0.3, focus: { marks: ['options', 'go'], pad: 12 }, dur: 1.0 },
    ],
    cursor: [
      { at: mailed - 0.2, pos: [1100, 800], dur: 0.2 },
      { at: mailed + 0.85, mark: 'mailed', fx: 0.035, fy: 0.3, dur: 0.9, click: true },
      { at: stamps + 0.95, mark: 'stamps', fx: 0.035, fy: 0.3, dur: 0.9, click: true },
      { at: print + 0.9, mark: 'go', dur: 0.9 },
    ],
    cursorOff: cardsFrom - 0.2,
    rings: [
      { from: d(0).from - 0.2, to: d(1).from - 0.3, mark: 'menu', pad: 2, label: 'Print Cards', side: 'right' },
      { from: d(1).from + 0.9, to: mailed - 0.9, mark: 'guest', pad: 3, label: 'The card you just entered', side: 'top' },
    ],
    beats: [
      { from: d(0).from - 0.3, to: d(1).from - 0.2, html: 'The red number is how many cards are waiting to go out' },
      { from: d(1).from, to: mailed - 0.3, html: 'Every card that has not gone out yet' },
      { from: mailed - 0.1, to: stamps - 0.3, html: '<b>Mailed for you</b>&ensp;Printed and mailed. The price is shown before you confirm.' },
      { from: stamps - 0.1, to: cardsFrom, html: '<b>Stamps by hand</b>&ensp;Print them yourself, and add a stamp' },
      { from: d(4).from - 0.2, to: D.end - 0.2, html: 'Every card: your restaurant’s name, the offer, and a code of its own' },
    ],
    extra(t) {
      const a = seg(t, cardsFrom, cardsFrom + 0.5)
      $('cards').style.opacity = a
      if (a <= 0) return
      const inF = out(seg(t, cardsFrom + 0.1, cardsFrom + 0.8)), inB = out(seg(t, cardsFrom + 0.3, cardsFrom + 1.0))
      const W = 760, top = 170
      const f = crop($('cardFront'), 'design-0', 'front', W, 90, top), b = crop($('cardBack'), 'design-0', 'back', W, 910, top)
      $('cardFront').style.transform = `translateY(${(1 - inF) * 60}px)`
      $('cardFront').style.opacity = inF
      $('cardBack').style.transform = `translateY(${(1 - inB) * 60}px)`
      $('cardBack').style.opacity = inB
      Object.assign($('labelFront').style, { left: '90px', top: `${top + f.h + 18}px`, width: `${W}px`, opacity: inF })
      Object.assign($('labelBack').style, { left: '910px', top: `${top + b.h + 18}px`, width: `${W}px`, opacity: inB })
      const m = S['design-0'].marks
      const ring = (side, left, mark, from, label, where, pad = 6) => {
        const o = show(t, from, D.end + 1, 0.25), r = m[mark], base = m[side], k = W / base.w
        return o <= 0 ? '' : `<div class="ring" style="left:${left + (r.x - base.x - pad) * k}px;top:${top + (r.y - base.y - pad) * k}px;width:${(r.w + 2 * pad) * k}px;height:${(r.h + 2 * pad) * k}px;opacity:${o}"><em class="${where}">${label}</em></div>`
      }
      $('cardRings').innerHTML = ring('front', 90, 'name', cName - 0.1, 'Your restaurant’s name', 'top') + ring('back', 910, 'offer', cOffer - 0.1, 'The offer', 'top', 4) + ring('back', 910, 'code', cCode, 'A code of its own', 'bottom', 4)
    },
  }

  // ---- Step 3: follow up ----
  const F = scene('follow'), f = (i) => line('follow', i)
  const needs = cue('follow', 2, 'who still needs'), call = cue('follow', 2, 'and who to call')
  const back = f(3).from - 0.25
  const follow = {
    chip: 'STEP 3', title: 'Follow up', step: 3, end: F.end,
    states: [
      { at: F.start, shot: 'follow-0' },
      { at: call + 1.25, shot: 'follow-1', fade: 0.25, cut: true },
      { at: back, shot: 'follow-0', fade: 0.25, cut: true },
    ],
    camera: [
      { at: F.start, focus: 'page' },
      { at: f(1).from - 0.5, focus: { marks: ['thTodo', 'thSent'], pad: 60, below: 250, minW: 1100, dy: 0 }, dur: 1.2 },
      { at: needs - 0.9, focus: { marks: ['tiles'], pad: 12, dy: 60 }, dur: 1.1 },
      { at: call + 0.2, focus: { marks: ['row', 'thTodo'], pad: 12, minW: 1359 }, dur: 0.8 },
      { at: call + 1.25, focus: { marks: ['drawer'], maxW: 1250, dy: -138 }, dur: 0.01 },
      { at: back, focus: { marks: ['menuPrint', 'menu'], minW: 880, dy: 40 }, dur: 0.01 },
    ],
    cursor: [
      { at: call + 0.3, pos: [1000, 760], dur: 0.2 },
      { at: call + 1.15, mark: 'open', dur: 0.8, click: true },
    ],
    cursorOff: call + 1.3,
    rings: [
      { from: f(0).from - 0.2, to: f(1).from - 0.6, mark: 'menu', pad: 2, label: 'Follow Up', side: 'right' },
      { from: f(1).from + 0.7, to: needs - 1.0, mark: 'thReplied', pad: 6, below: 245, label: 'Replied to', side: 'top' },
      { from: f(1).from + 1.3, to: needs - 1.0, mark: 'thSent', pad: 6, below: 245, label: 'Card sent', side: 'top' },
      { from: needs + 0.1, to: call - 0.1, mark: 'reply', pad: 4 },
      { from: call - 0.05, to: call + 0.6, mark: 'calls', pad: 4 },
      { from: call + 1.7, to: back - 0.05, mark: 'call', pad: 5, shot: 'follow-1' },
      { from: back + 0.6, to: F.end - 0.3, mark: 'badgePrint', pad: 5, shot: 'follow-0' },
      { from: back + 0.6, to: F.end - 0.3, mark: 'badge', pad: 5, shot: 'follow-0' },
    ],
    beats: [
      { from: f(0).from - 0.3, to: f(1).from - 0.3, html: 'Follow Up, in the menu' },
      { from: f(1).from - 0.1, to: f(2).from - 0.3, html: '<b>Sent</b> is the card going out.&ensp;<b>Replied</b> is someone answering the guest.' },
      { from: f(2).from - 0.1, to: call - 0.2, html: 'Who still needs a reply' },
      { from: call - 0.1, to: back - 0.1, html: 'Who to call, to check that their card arrived' },
      { from: back + 0.1, to: F.end - 0.2, html: 'The red numbers are what is waiting' },
    ],
  }

  // ---- The reports ----
  const R = scene('reports'), r = (i) => line('reports', i)
  const swap = r(1).from - 0.75
  const reports = {
    chip: 'REPORTS', title: (t) => (t < swap + 0.15 ? 'All Comments' : 'Analytics'), end: R.end,
    states: [{ at: R.start, shot: 'comments-0' }, { at: swap, shot: 'analytics-0', fade: 0.3, cut: true }],
    camera: [
      { at: R.start, focus: 'page' },
      { at: r(0).from + 0.6, focus: { marks: ['search', 'guest'], pad: 12, minW: 1359, dy: 110 }, dur: 1.6 },
      { at: swap, focus: 'page', dur: 0.01 },
      { at: cue('reports', 1, 'what comes up') - 0.5, focus: { marks: ['days', 'reasons'], pad: 12, dy: 40 }, dur: 1.2 },
      { at: cue('reports', 1, 'and how quickly') - 0.5, focus: { marks: ['compare'], pad: 12, dy: 10 }, dur: 1.1 },
    ],
    rings: [
      { from: r(0).from - 0.2, to: r(0).from + 0.9, mark: 'menu', pad: 2, label: 'All Comments', side: 'right', shot: 'comments-0' },
      { from: r(0).from + 1.9, to: swap - 0.2, mark: 'search', pad: 5, shot: 'comments-0' },
      { from: swap + 0.5, to: cue('reports', 1, 'what comes up') - 0.6, mark: 'menu', pad: 2, label: 'Analytics', side: 'right', shot: 'analytics-0' },
    ],
    beats: [
      { from: r(0).from - 0.3, to: swap - 0.1, html: '<b>All Comments</b>&ensp;Every card, to search and correct' },
      { from: swap + 0.3, to: R.end - 0.2, html: '<b>Analytics</b>&ensp;What comes up most, where, and how quickly guests are answered' },
    ],
  }

  // ---- The close ----
  const C = scene('close'), c = (i) => line('close', i)
  const helpIs = cue('close', 1, 'Help is')
  const toMenu = c(1).from - 0.55
  const close = {
    chip: 'HELP', title: 'Whenever you need a hand', end: C.end,
    states: [{ at: C.start, shot: 'menu-0' }],
    camera: [
      { at: C.start, focus: 'page' },
      { at: helpIs - 1.0, focus: { marks: ['help'], minW: 900 }, dur: 1.3 },
    ],
    rings: [{ from: helpIs + 0.3, to: C.end + 1, mark: 'help', pad: 3 }],
    beats: [{ from: toMenu + 0.4, to: c(1).to + 0.3, html: 'Help is the question mark at the bottom of the menu' }],
    extra(t) { $('endcard').style.opacity = seg(t, c(1).to + 0.05, c(1).to + 0.45) },
  }

  // ---- Step 4: the card comes back (the phone) ----
  const Wc = scene('welcome'), w = (i) => line('welcome', i)
  const scan = cue('welcome', 1, 'scan its code'), see = cue('welcome', 2, "You'll see"), redeem = cue('welcome', 2, 'Mark it redeemed'), twice = cue('welcome', 2, "and it can't")
  const found = scan + 1.45, tapRedeem = redeem + 0.45, tapConfirm = twice + 0.1
  const K = 430 / 390
  const phone = (t) => {
    $('chip').firstElementChild.textContent = 'STEP 4'
    $('chip').lastElementChild.textContent = 'Welcome them back'
    ;[...$('pips').children].forEach((p, i) => { p.className = i === 3 ? 'on' : 'done' })
    const m = S['design-0'].marks
    const CW = 980, CL = 150, CT = 290
    const cf = crop($('bigcard'), 'design-0', 'back', CW, CL, CT)
    const cardIn = out(seg(t, Wc.start + 0.2, Wc.start + 1.0))
    $('bigcard').style.opacity = cardIn
    $('bigcard').style.transform = `translateY(${(1 - cardIn) * 50}px)`
    const k = cf.f, code = m.code, base = m.back
    Object.assign($('codeRing').style, { left: `${CL + (code.x - base.x - 5) * k}px`, top: `${CT + (code.y - base.y - 5) * k}px`, width: `${(code.w + 10) * k}px`, height: `${(code.h + 10) * k}px`, opacity: show(t, scan - 0.5, redeem - 0.2) })
    const stamped = seg(t, tapConfirm + 0.35, tapConfirm + 0.6)
    $('stamp').style.opacity = stamped
    $('stamp').style.transform = `rotate(-9deg) scale(${1.5 - 0.5 * out(stamped)})`

    const phoneIn = out(seg(t, w(1).from + 0.3, w(1).from + 1.2))
    $('phone').style.transform = `translateX(${(1 - phoneIn) * 760}px)`
    $('finder').style.opacity = 1 - seg(t, found, found + 0.3)
    const sweep = ((t - Wc.start) % 1.5) / 1.5
    $('scanline').style.top = `${270 + 280 * (sweep < 0.5 ? sweep * 2 : 2 - sweep * 2)}px`

    const ctx = $('phoneShot').getContext('2d')
    ctx.imageSmoothingQuality = 'high'
    const page = (name, dy = 0) => ctx.drawImage(imgs[name], 0, dy * K, 430, 860)
    const scrollBy = S['scan-b'].scrollY, head = S['scan-a'].marks.header.h * K
    const p = ease(seg(t, see + 0.3, see + 1.2))
    if (t >= tapConfirm + 0.25) { page('scan-1'); ctx.save(); ctx.globalAlpha = seg(t, tapConfirm + 0.25, tapConfirm + 0.5); page('scan-2'); ctx.restore() }
    else if (t >= tapRedeem + 0.15) { page('scan-b'); ctx.save(); ctx.globalAlpha = seg(t, tapRedeem + 0.15, tapRedeem + 0.35); page('scan-1'); ctx.restore() }
    else {
      page('scan-a')
      if (p > 0) {
        // The page under its bar slides up as a thumb would move it; the bar stays where it is.
        ctx.save(); ctx.beginPath(); ctx.rect(0, head, 430, 860 - head); ctx.clip()
        page('scan-a', -p * scrollBy)
        page('scan-b', (1 - p) * scrollBy)
        ctx.restore()
      }
    }
    const view = (shot, mark, pad = 6) => { const r = S[shot].marks[mark]; return { left: `${(r.x - pad) * K}px`, top: `${(r.y - S[shot].scrollY - pad) * K}px`, width: `${(r.w + 2 * pad) * K}px`, height: `${(r.h + 2 * pad) * K}px` } }
    const ring = $('phoneRing')
    if (t < tapRedeem) Object.assign(ring.style, view('scan-b', 'genuine'), { opacity: show(t, see + 1.3, redeem - 0.1) })
    else Object.assign(ring.style, view('scan-2', 'done'), { opacity: show(t, tapConfirm + 0.7, Wc.end + 1) })
    const tap = $('tap')
    tap.style.opacity = 0
    for (const [when, shot, mark] of [[tapRedeem, 'scan-b', 'redeem'], [tapConfirm, 'scan-1', 'confirm']]) {
      const q = seg(t, when - 0.1, when + 0.4)
      if (q <= 0 || q >= 1) continue
      const r = S[shot].marks[mark], size = 30 + 80 * out(q)
      Object.assign(tap.style, { left: `${(r.x + r.w / 2) * K - size / 2}px`, top: `${(r.y - S[shot].scrollY + r.h / 2) * K - size / 2}px`, width: `${size}px`, height: `${size}px`, opacity: 1 - q })
    }

    const beats = [
      { from: w(0).from - 0.3, to: w(1).from - 0.2, html: 'The guest brings their card in' },
      { from: w(1).from, to: see - 0.2, html: 'Scan the code on the card with a phone' },
      { from: see, to: redeem - 0.2, html: 'The card is <b>genuine</b>, and this is what it is good for' },
      { from: redeem, to: Wc.end - 0.2, html: '<b>Mark it redeemed</b>&ensp;It cannot be used twice' },
    ]
    let words = '', alpha = 0
    for (const b of beats) { const a = show(t, b.from, b.to, 0.3); if (a > alpha) { alpha = a; words = b.html } }
    $('beat').innerHTML = `<span>${words}</span>`
    $('beat').style.opacity = alpha
    $('beat').style.transform = ''
  }

  // ---- The opening, the four steps and the loop ----
  const Ti = scene('title'), St = scene('steps')
  const title = (t) => {
    const up = ease(seg(t, line('title', 1).from - 0.3, line('title', 1).from + 0.9))
    $('lockup').style.transform = `translateY(${-250 * up}px) scale(${1 - 0.42 * up})`
    const kids = $('lockup').children
    const a0 = out(seg(t, 0.25, 1.0)), a1 = out(seg(t, 0.6, 1.4)), a2 = out(seg(t, 1.5, 2.3))
    kids[0].style.opacity = a0; kids[0].style.transform = `scale(${0.8 + 0.2 * a0})`
    kids[1].style.opacity = a1; kids[1].style.transform = `translateY(${(1 - a1) * 24}px)`
    kids[2].style.opacity = a2
    const when = [cue('title', 1, "a guest's comment"), cue('title', 1, 'a coupon card'), cue('title', 1, 'a reason to come back')]
    when.forEach((at, i) => {
      const a = out(seg(t, at - 0.25, at + 0.35))
      $(`tile${i + 1}`).style.opacity = a
      $(`tile${i + 1}`).style.transform = `translateY(${(1 - a) * 40}px)`
      if (i) $(`arrow${i}`).style.opacity = seg(t, at - 0.5, at - 0.1)
    })
  }
  const steps = (t) => {
    const head = out(seg(t, St.start + 0.2, St.start + 0.9))
    $('stepsHead').style.opacity = head
    const when = ['Enter the card', 'Send it', 'Follow up', 'And welcome'].map((x) => cue('steps', 0, x))
    ;[...document.querySelectorAll('#sSteps .step')].forEach((el, i) => {
      const inP = out(seg(t, St.start + 0.4 + i * 0.12, St.start + 1.1 + i * 0.12)), lit = ease(seg(t, when[i] - 0.15, when[i] + 0.25))
      el.style.opacity = inP * (0.38 + 0.62 * lit)
      el.style.transform = `translateY(${(1 - inP) * 40 - 14 * lit}px) scale(${0.96 + 0.04 * lit})`
      el.style.background = `rgba(255, 255, 255, ${0.07 + 0.09 * lit})`
    })
  }
  const loop = (t) => {
    const a = out(seg(t, C.start + 0.15, C.start + 0.8))
    $('loopHead').style.opacity = a
    $('loopHead').style.transform = `translateY(${(1 - a) * 20}px)`
    const kids = [...document.querySelector('#sLoop .loop').children]
    kids.forEach((el, i) => { el.style.opacity = out(seg(t, C.start + 0.25 + i * 0.07, C.start + 0.7 + i * 0.07)) })
    const path = $('loopPath'), len = path.getTotalLength(), q = ease(seg(t, C.start + 1.0, C.start + 1.9))
    path.style.strokeDasharray = len
    path.style.strokeDashoffset = len * (1 - q)
    $('loopTip').style.opacity = seg(t, C.start + 1.8, C.start + 1.95)
  }

  SCENES = [
    { from: Ti.start, to: Ti.end, layers: ['sTitle'], render: title, fadeIn: 0.5 },
    { from: St.start, to: St.end, layers: ['sSteps'], render: steps },
    { from: E.start, to: E.end, layers: ['sScreen', 'sHud'], render: (t) => drawScreen(enter, t) },
    { from: D.start, to: D.end, layers: ['sScreen', 'sHud'], render: (t) => drawScreen(send, t) },
    { from: F.start, to: F.end, layers: ['sScreen', 'sHud'], render: (t) => drawScreen(follow, t) },
    { from: Wc.start, to: Wc.end, layers: ['sPhone', 'sHud'], render: phone },
    { from: R.start, to: R.end, layers: ['sScreen', 'sHud'], render: (t) => drawScreen(reports, t) },
    { from: C.start, to: toMenu, layers: ['sLoop'], render: loop },
    { from: toMenu, to: C.end, layers: ['sScreen', 'sHud'], render: (t) => drawScreen(close, t), hold: true },
  ]
}

window.renderAt = (t) => {
  t = clamp(t, 0, T.length - 0.001)
  const s = SCENES.find((x) => t >= x.from && t < x.to) ?? SCENES[SCENES.length - 1]
  const alpha = Math.min(seg(t, s.from, s.from + (s.fadeIn ?? 0.35)), s.hold ? 1 : 1 - seg(t, s.to - 0.3, s.to))
  for (const el of document.querySelectorAll('.layer')) el.style.opacity = s.layers.includes(el.id) ? alpha : 0
  s.render(t)
}

window.init = async (data) => {
  T = data.timeline
  S = data.shots
  await Promise.all(Object.entries(S).filter(([, v]) => v.file.endsWith('.jpg')).map(async ([name, v]) => {
    const img = new Image()
    img.src = `build/${v.file}`
    await img.decode()
    imgs[name] = img
  }))
  $('qr').src = `build/${S.qr.file}`
  await $('qr').decode().catch(() => undefined)
  build()
  window.renderAt(0)
  return T.length
}
