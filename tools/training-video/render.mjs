// Photographs the film. With times, a picture of each of those moments (to look at while working on it);
// without, every frame of it, 30 a second, into build/frames.
//
//   node render.mjs 3.2 25 61.5      → build/preview/t003.20.jpg …
//   node render.mjs                  → build/frames/f00000.jpg … (about four minutes)
//   node render.mjs --from=79 --to=83  → only those seconds' frames again, after a small change to one scene
import { mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { launch } from './cdp.mjs'

const here = dirname(fileURLToPath(import.meta.url))
const build = join(here, 'build')
const FPS = 30
const times = process.argv.slice(2).filter((a) => !a.startsWith('--')).map(Number)
const option = (name) => { const a = process.argv.find((v) => v.startsWith(`--${name}=`)); return a ? Number(a.split('=')[1]) : null }
const data = { timeline: JSON.parse(readFileSync(join(build, 'timeline.json'), 'utf8')), shots: JSON.parse(readFileSync(join(build, 'shots.json'), 'utf8')) }

const chrome = await launch({ width: 1920, height: 1080 })
const page = await chrome.page()
await page.size(1920, 1080, 1)
await page.goto(pathToFileURL(join(here, 'film.html')).href, { settle: 300 })
const length = await page.run(`init(${JSON.stringify(data)})`)
const frame = async (t, file, quality) => {
  await page.run(`renderAt(${t})`)
  writeFileSync(file, await page.shot({ format: 'jpeg', quality }))
}
if (times.length) {
  const out = join(build, 'preview')
  mkdirSync(out, { recursive: true })
  for (const t of times) await frame(t, join(out, `t${t.toFixed(2).padStart(6, '0')}.jpg`), 88)
} else {
  const out = join(build, 'frames')
  const total = Math.round(length * FPS)
  const first = Math.max(0, Math.floor((option('from') ?? 0) * FPS))
  const last = Math.min(total, Math.ceil((option('to') ?? length) * FPS))
  if (first === 0 && last === total) rmSync(out, { recursive: true, force: true })
  mkdirSync(out, { recursive: true })
  const started = Date.now()
  for (let i = first; i < last; i++) {
    await frame(i / FPS, join(out, `f${String(i).padStart(5, '0')}.jpg`), 95)
    if (i % 300 === 0) console.log(`${i} of ${total} frames, ${Math.round((Date.now() - started) / 1000)} s`)
  }
  console.log(`${last - first} of ${total} frames drawn`)
}
await chrome.close()
