// Photographs the real screens the film shows, on the local test copy, signed in as the made-up group's
// administrator (Lakeside Restaurants). It enters one made-up guest's card for real, there, so every picture is the
// site as it is. Writes build/shots/*.jpg and build/shots.json (where the things the film points at are).
//
//   node capture.mjs            the local site must be running (web on 5173, API on 5298)
import { mkdirSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { launch } from './cdp.mjs'
import { signIn } from './look.mjs'

const here = dirname(fileURLToPath(import.meta.url))
const out = join(here, 'build', 'shots')
mkdirSync(out, { recursive: true })
const SITE = process.env.SITE ?? 'http://localhost:5173'
const API = process.env.API ?? 'http://localhost:5298/api'
const W = 1600, SCALE = 2

// The made-up guest. 555 numbers are never real ones.
const GUEST = { first: 'Avery', last: 'Collins', street: '214 Maple Street', city: 'Springfield', state: 'IL', zip: '62704', phone: '(217) 555-0142' }
const CARD = { source: 'In person', offer: 'A free drink', restaurant: 'Lakeside Grill, Main Street', reason: 'Wait time', details: 'Their order took longer than usual during the Friday rush. Avery was very kind about it.' }

const token = await signIn()
const api = async (path, init = {}) => {
  const res = await fetch(`${API}${path}`, { ...init, headers: { 'Content-Type': 'application/json', 'X-Session-Id': 'training-video', Authorization: `Bearer ${token}`, ...(init.headers ?? {}) } })
  if (!res.ok) throw new Error(`${init.method ?? 'GET'} ${path}: ${res.status}`)
  return res.status === 204 ? null : res.json().catch(() => null)
}

// A card left by an earlier run would make this one a repeat guest: take it away first.
const earlier = await api(`/comments?search=${encodeURIComponent(GUEST.last)}&pageSize=50`)
for (const c of (earlier.items ?? earlier.comments ?? earlier ?? [])) {
  if (`${c.guestFirstName} ${c.guestLastName}` === `${GUEST.first} ${GUEST.last}`) await api(`/comments/${c.id}`, { method: 'DELETE' })
}

const chrome = await launch({ width: W, height: 900 })
const page = await chrome.page()
await page.size(W, 900, SCALE)
await page.goto(`${SITE}/login`)
await page.run(`localStorage.setItem('gf.token', ${JSON.stringify(token)})`)

// Helpers that live in the page: finding a field by the words beside it, and where things are.
const HELPERS = `
window.tv = {
  field(label) {
    const all = [...document.querySelectorAll('main label, main .field, main fieldset')]
    const hit = all.filter((e) => (e.textContent || '').trim().toLowerCase().startsWith(label.toLowerCase())).sort((a, b) => a.textContent.length - b.textContent.length)[0]
    if (!hit) throw new Error('no field: ' + label)
    return hit.querySelector('input, select, textarea') || hit
  },
  text(words, within = 'main') {
    const all = [...document.querySelectorAll(within + ' *')].filter((e) => e.children.length < 6 && (e.textContent || '').trim().startsWith(words))
    const hit = all.sort((a, b) => a.textContent.length - b.textContent.length)[0]
    if (!hit) throw new Error('no text: ' + words)
    return hit
  },
  box(el) { if (!el) return null; const r = el.getBoundingClientRect(); return { x: r.x + scrollX, y: r.y + scrollY, w: r.width, h: r.height } },
  choose(el, text) {
    const opt = [...el.options].find((o) => o.textContent.trim() === text)
    if (!opt) throw new Error('no choice: ' + text)
    Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(el, opt.value)
    el.dispatchEvent(new Event('change', { bubbles: true }))
  },
  // What a card costs is the group's own and can change, so the film never shows an amount.
  hidePrices() {
    const walk = document.createTreeWalker(tv.text('Print options').closest('.panel'), NodeFilter.SHOW_TEXT)
    const nodes = []
    while (walk.nextNode()) if (/\\$\\d/.test(walk.currentNode.nodeValue)) nodes.push(walk.currentNode)
    for (const n of nodes) {
      const span = document.createElement('span')
      span.innerHTML = n.nodeValue.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/\\$\\d+(\\.\\d+)?/g, '<span style="filter: blur(5px)">$&</span>')
      n.replaceWith(span)
    }
  },
}`
const shots = {}
async function open(path, { height = 900, settle = 1600 } = {}) {
  await page.size(W, height, SCALE)
  await page.goto(`${SITE}${path}`, { settle })
  await page.run(HELPERS)
}
/** Takes the picture and notes where the named things are (CSS pixels from the page's top left). */
async function shot(name, marks = {}, { keepScroll = false } = {}) {
  if (!keepScroll) await page.run('scrollTo(0, 0)')
  await page.wait(300)
  const where = {}
  for (const [key, expr] of Object.entries(marks)) {
    where[key] = await page.run(`(() => { try { return tv.box(${expr}) } catch { return null } })()`)
    if (!where[key]) console.log(`  (nothing found for "${key}" in ${name})`)
  }
  const size = await page.run('({ w: innerWidth, h: innerHeight, scrollY })')
  writeFileSync(join(out, `${name}.jpg`), await page.shot({ format: 'jpeg', quality: 90 }))
  shots[name] = { file: `shots/${name}.jpg`, ...size, marks: where }
  console.log('shot', name)
}
async function type(expr, text) {
  await page.run(`${expr}.focus()`)
  await page.cmd('Input.insertText', { text })
  await page.wait(120)
}
const blur = () => page.run('document.activeElement && document.activeElement.blur()')

// ---- Step 1: Enter Card ----
await open('/enter', { height: 1500 })
const F = (l) => `tv.field(${JSON.stringify(l)})`
const marksEnter = {
  source: `tv.text('How did this comment come in').closest('fieldset, .panel, section') || tv.text('How did this comment come in')`,
  sourcePick: `tv.text(${JSON.stringify(CARD.source)}).closest('label')`,
  offer: `tv.text('Please enjoy').querySelector('select') || ${F('Please enjoy')}`,
  coupon: `tv.text('Coupon card').closest('.panel, section, form > div') || tv.text('Coupon card')`,
  first: F('First name'), last: F('Last name'), street: F('Street address'), city: F('City'), state: F('State'), zip: F('Zip'), phone: F("Guest's phone number"),
  restaurant: F('Restaurant'), visit: F('Visit date'), reason: F('Reason for the card'), details: F('Details of the mistake'),
  save: `[...document.querySelectorAll('main button')].find((b) => b.textContent.trim() === 'Save card')`,
  saved: `tv.text('Saved card for').closest('.alert') || tv.text('Saved card for').parentElement.parentElement`, what: `tv.text('What happened').closest('.panel')`, guest: `tv.text('Guest').closest('div')`,
  menuEnter: `document.querySelector('.sidenav a[href="/enter"]')`,
}
await shot('enter-0', marksEnter)
await page.run(`tv.text(${JSON.stringify(CARD.source)}).closest('label').querySelector('input').click()`)
await shot('enter-1', marksEnter)
await page.run(`tv.choose(${marksEnter.offer}, ${JSON.stringify(CARD.offer)})`)
await shot('enter-2', marksEnter)
await type(F('First name'), GUEST.first); await type(F('Last name'), GUEST.last); await blur()
await shot('enter-3', marksEnter)
await type(F('Street address'), GUEST.street); await page.wait(2200)
await page.run(`${F('Street address')}.focus()`)
await page.cmd('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 })
await page.cmd('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 })
await type(F('City'), GUEST.city); await type(F('State'), GUEST.state); await type(F('Zip'), GUEST.zip); await blur()
await shot('enter-4', marksEnter)
await type(F("Guest's phone number"), GUEST.phone); await blur()
await shot('enter-5', marksEnter)
await page.run(`tv.choose(${F('Restaurant')}, ${JSON.stringify(CARD.restaurant)})`)
await page.run(`tv.choose(${F('Reason for the card')}, ${JSON.stringify(CARD.reason)})`)
await shot('enter-6', marksEnter)
await type(F('Details of the mistake'), CARD.details); await blur()
await page.wait(1200)   // the look for an earlier card by this guest
await shot('enter-7', marksEnter)
console.log('before save:', await page.run(`[...document.querySelectorAll('main .alert, main [role=alert], main [role=status]')].map((e) => e.textContent.trim().slice(0, 160)).join(' | ')`))
await page.run(`${marksEnter.save}.click()`)
await page.wait(2500)
console.log('after save:', await page.run(`[...document.querySelectorAll('main .alert, main [role=alert], main [role=status], .modal')].map((e) => e.textContent.trim().slice(0, 200)).join(' | ')`), await page.run('location.pathname + " scroll " + scrollY'))
await shot('enter-8', marksEnter)

// The card just saved, and the address its square code leads to.
const saved = await api(`/comments?search=${encodeURIComponent(GUEST.last)}&pageSize=50`)
const mine = (saved.items ?? saved.comments ?? saved ?? []).find((c) => `${c.guestFirstName} ${c.guestLastName}` === `${GUEST.first} ${GUEST.last}`)
if (!mine) throw new Error('The card was not saved.')
const [qr] = await api('/comments/qr', { method: 'POST', body: JSON.stringify({ commentIds: [mine.id] }) })
const [head, body] = [qr.image.slice(0, qr.image.indexOf(',')), qr.image.slice(qr.image.indexOf(',') + 1)]
writeFileSync(join(out, 'qr.svg'), head.includes('base64') ? Buffer.from(body, 'base64') : decodeURIComponent(body))
shots.qr = { file: 'shots/qr.svg' }
const scanPath = new URL(qr.url).pathname

const MENU = (href) => `document.querySelector('.sidenav a[href="${href}"]')`
const BUTTON = (words) => `[...document.querySelectorAll('main button, main a.btn, .modal button')].find((b) => b.textContent.trim().startsWith(${JSON.stringify(words)}))`
const OPTION = (words) => `tv.text(${JSON.stringify(words)}).closest('label')`

// ---- Step 2: Print Cards ----
await open('/print', { height: 1000 })
await page.run('tv.hidePrices()')
const marksPrint = { menu: MENU('/print'), which: `tv.text('Which cards').closest('.panel')`, options: `tv.text('Print options').closest('.panel')`, mailed: OPTION('Mailed for you'), stamps: OPTION('Stamps by hand'),
  list: `document.querySelector('main table').closest('.panel')`, go: `document.querySelector('main table').closest('.panel').querySelector('button.btn-primary')`,
  guest: `[...document.querySelectorAll('main table tbody tr')].find((r) => r.textContent.includes(${JSON.stringify(GUEST.last)}))` }
await shot('print-0', marksPrint)
await page.run(`${OPTION('Mailed for you')}.querySelector('input').click()`)
await page.wait(900)
await page.run('tv.hidePrices()')
await shot('print-1', marksPrint)

// ---- The card itself ----
await open('/card-design', { height: 1400, settle: 3000 })
await page.run(`(() => { const sel = tv.field('Whose card'); const o = [...sel.options].find((x) => x.textContent.includes(${JSON.stringify(CARD.restaurant)})); if (o) tv.choose(sel, o.textContent.trim()) })()`)
await page.wait(3000)
const sides = await page.run(`(() => {
  const p = tv.text('How it will print').closest('.panel')
  const frames = [...p.querySelectorAll('iframe, .postcard, [data-side], svg, canvas')].map((e) => ({ tag: e.tagName, cls: e.className && String(e.className), ...tv.box(e) }))
  return { panel: tv.box(p), frames, html: p.innerHTML.slice(0, 600) }
})()`)
const SIDE = (n) => `tv.text('How it will print').closest('.panel').querySelectorAll('iframe')[${n}]`
if (sides.frames.filter((f) => f.tag === 'IFRAME').length < 2) console.log('card preview:', JSON.stringify(sides).slice(0, 900))
// Things drawn inside the two sides, which are little pages of their own.
const INNER = (n, pick) => `(() => { const f = ${SIDE(n)}; const d = f.contentDocument; const el = d && (${pick})(d); if (!el) return null
  const fr = f.getBoundingClientRect(), k = fr.width / f.offsetWidth, r = el.getBoundingClientRect()
  return { getBoundingClientRect: () => ({ x: fr.x + r.x * k, y: fr.y + r.y * k, width: r.width * k, height: r.height * k }) } })()`
const SMALLEST = (words) => `(d) => [...d.querySelectorAll('body *')].filter((e) => (e.textContent || '').includes(${JSON.stringify(words)})).sort((a, b) => a.textContent.length - b.textContent.length)[0]`
await shot('design-0', { preview: `tv.text('How it will print').closest('.panel')`, front: SIDE(0), back: SIDE(1),
  name: INNER(0, SMALLEST(CARD.restaurant)), offer: INNER(1, SMALLEST(CARD.offer)), code: INNER(1, `(d) => [...d.querySelectorAll('img, svg')].find((i) => i.tagName !== 'IMG' || i.src.startsWith('data:'))`) })

// ---- Step 3: Follow Up ----
await open('/follow-up', { height: 900, settle: 2500 })
const marksFollow = { menu: MENU('/follow-up'), menuPrint: MENU('/print'), badge: `${MENU('/follow-up')}.querySelector('.nav-count')`, badgePrint: `${MENU('/print')}.querySelector('.nav-count')`, notice: `document.querySelector('main > div')`, tiles: `tv.text('guests waiting for a reply').closest('.grid')`,
  reply: `tv.text('guests waiting for a reply').closest('.panel, .stat')`, calls: `tv.text('follow-up calls due').closest('.panel, .stat')`, table: `document.querySelector('main table').closest('.panel')`,
  row: `document.querySelector('main table tbody tr')`, open: `document.querySelector('main table tbody tr button, main table tbody tr a.btn')` }
const HEAD = (words) => `[...document.querySelectorAll('main table th')].find((h) => h.textContent.trim().toLowerCase().startsWith(${JSON.stringify(words)}))`
Object.assign(marksFollow, { thReplied: HEAD('replied'), thSent: HEAD('card sent'), thTodo: HEAD('to do'), thCall: HEAD('follow-up call') })
await shot('follow-0', marksFollow)
await page.run(`document.querySelector('main table tbody tr button, main table tbody tr a.btn').click()`)
await page.wait(1500)
const DRAWER = `[...document.querySelectorAll('body *')].find((e) => getComputedStyle(e).position === 'fixed' && e.getBoundingClientRect().width > 300 && e.getBoundingClientRect().width < 900 && e.textContent.includes('Follow-up'))`
await shot('follow-1', { drawer: DRAWER, call: `[...document.querySelectorAll('button')].find((b) => b.textContent.includes('Record follow-up call'))`, due: `[...document.querySelectorAll('body *')].find((e) => e.children.length === 0 && e.textContent.trim().startsWith('Follow-up with the guest has been due'))` })

// ---- Step 4: the card comes back, on a phone ----
await page.size(390, 780, 3)
await page.goto(`${SITE}${scanPath}`, { settle: 2200 })
await page.run(HELPERS)
const marksScan = { header: `document.querySelector('.topbar')`, title: `document.querySelector('main h1')`, genuine: `tv.text('Genuine, and not redeemed')`, redeem: BUTTON('Mark coupon redeemed'),
  confirm: `[...document.querySelectorAll('.modal button')].find((b) => b.textContent.trim() === 'Mark redeemed')`, modal: `document.querySelector('.modal')`, done: `tv.text('Marked as redeemed')`, used: `tv.text('Already redeemed')` }
await shot('scan-a', marksScan)
// Scrolled as a thumb would, so the card's own details fill the phone.
await page.run(`scrollTo(0, Math.round(tv.box(document.querySelector('main h1')).y - 76))`)
await shot('scan-b', marksScan, { keepScroll: true })
await page.run(`${marksScan.redeem}.click()`)
await page.wait(700)
await shot('scan-1', marksScan, { keepScroll: true })
await page.run(`${marksScan.confirm}.click()`)
await page.wait(1800)
await shot('scan-2', marksScan, { keepScroll: true })

// ---- Reports ----
await open('/comments', { height: 900, settle: 2200 })
await shot('comments-0', { menu: MENU('/comments'), search: `document.querySelector('main input')`, table: `document.querySelector('main table')`, guest: `[...document.querySelectorAll('main table tbody tr')].find((r) => r.textContent.includes(${JSON.stringify(GUEST.last)}))` })
await open('/analytics', { height: 1200, settle: 3000 })
await shot('analytics-0', { menu: MENU('/analytics'), tiles: `tv.text('Cards issued').closest('.grid')`, compare: `tv.text('Restaurant comparison').closest('.panel')`, days: `tv.text('By day of week').closest('.panel')`, reasons: `tv.text('By reason').closest('.panel')` })

// ---- Help, at the bottom of the menu ----
await open('/enter', { height: 900 })
await shot('menu-0', { help: MENU('/help') })

writeFileSync(join(here, 'build', 'shots.json'), JSON.stringify(shots, null, 1))
await chrome.close()
