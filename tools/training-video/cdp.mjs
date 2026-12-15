// A very small driver for the Chrome already on this Mac, over its DevTools protocol. No packages to install:
// Node's own WebSocket and child_process are enough for opening a page, running a little script and taking pictures.
import { spawn } from 'node:child_process'
import { mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

const CHROME = process.env.CHROME ?? '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'

export async function launch({ width = 1920, height = 1080 } = {}) {
  const profile = mkdtempSync(join(tmpdir(), 'training-video-'))
  const child = spawn(CHROME, [
    '--headless=new', '--remote-debugging-port=0', `--user-data-dir=${profile}`, `--window-size=${width},${height}`,
    '--hide-scrollbars', '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--force-color-profile=srgb',
    '--font-render-hinting=none', '--autoplay-policy=no-user-gesture-required', 'about:blank',
  ], { stdio: ['ignore', 'ignore', 'pipe'] })
  const wsUrl = await new Promise((resolve, reject) => {
    let seen = ''
    const timer = setTimeout(() => reject(new Error('Chrome did not start: ' + seen.slice(-400))), 20000)
    child.stderr.on('data', (d) => {
      seen += d
      const m = seen.match(/DevTools listening on (ws:\/\/\S+)/)
      if (m) { clearTimeout(timer); resolve(m[1]) }
    })
    child.on('exit', (c) => reject(new Error('Chrome exited ' + c)))
  })
  const ws = new WebSocket(wsUrl)
  await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = () => reject(new Error('no connection to Chrome')) })
  let next = 1
  const waiting = new Map()
  const listeners = new Set()
  ws.onmessage = (e) => {
    const msg = JSON.parse(e.data)
    if (msg.id && waiting.has(msg.id)) {
      const { resolve, reject } = waiting.get(msg.id)
      waiting.delete(msg.id)
      msg.error ? reject(new Error(`${msg.error.message} ${msg.error.data ?? ''}`)) : resolve(msg.result)
    } else for (const l of listeners) l(msg)
  }
  const send = (method, params = {}, sessionId) => new Promise((resolve, reject) => {
    const id = next++
    waiting.set(id, { resolve, reject })
    ws.send(JSON.stringify({ id, method, params, sessionId }))
  })

  /** A tab of its own, at the film's size. */
  async function page() {
    const { targetId } = await send('Target.createTarget', { url: 'about:blank' })
    const { sessionId } = await send('Target.attachToTarget', { targetId, flatten: true })
    const cmd = (method, params) => send(method, params, sessionId)
    await cmd('Page.enable')
    await cmd('Runtime.enable')
    await cmd('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false })
    const api = {
      cmd,
      async goto(url, { settle = 700 } = {}) {
        const loaded = new Promise((resolve) => {
          const l = (m) => { if (m.sessionId === sessionId && m.method === 'Page.loadEventFired') { listeners.delete(l); resolve() } }
          listeners.add(l)
        })
        await cmd('Page.navigate', { url })
        await Promise.race([loaded, new Promise((r) => setTimeout(r, 15000))])
        await new Promise((r) => setTimeout(r, settle))
      },
      /** Runs an expression in the page (it may be a promise) and gives back its value. */
      async run(expression) {
        const r = await cmd('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true })
        if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description ?? r.exceptionDetails.text)
        return r.result.value
      },
      async size(w, h, scale = 1) { await cmd('Emulation.setDeviceMetricsOverride', { width: w, height: h, deviceScaleFactor: scale, mobile: false }) },
      /** A picture of the page as it is now, as bytes. clip: { x, y, width, height } in page pixels. */
      async shot({ format = 'png', quality, clip } = {}) {
        const r = await cmd('Page.captureScreenshot', { format, quality, clip: clip ? { ...clip, scale: 1 } : undefined, captureBeyondViewport: Boolean(clip) })
        return Buffer.from(r.data, 'base64')
      },
      wait: (ms) => new Promise((r) => setTimeout(r, ms)),
      close: () => send('Target.closeTarget', { targetId }),
    }
    return api
  }

  async function close() {
    try { await send('Browser.close') } catch { /* already gone */ }
    child.kill()
    try { rmSync(profile, { recursive: true, force: true }) } catch { /* in use for a moment */ }
  }
  return { page, close }
}
