// Takes a picture of some of the local site's screens as the made-up group's administrator, to plan the film from.
// node look.mjs <out-dir> <path> [<path> ...]
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join, dirname } from 'node:path'
import { fileURLToPath } from 'node:url'
import { launch } from './cdp.mjs'

const here = dirname(fileURLToPath(import.meta.url))
const SITE = process.env.SITE ?? 'http://localhost:5173'
const API = process.env.API ?? 'http://localhost:5298/api'
const demo = JSON.parse(readFileSync(join(here, '../../.localdev/data/demo.json'), 'utf8'))

export async function signIn() {
  const res = await fetch(`${API}/auth/login`, { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Session-Id': 'training-video' }, body: JSON.stringify({ username: 'demo-admin', password: demo.password }) })
  if (!res.ok) throw new Error('The made-up administrator could not sign in: ' + res.status)
  return (await res.json()).token
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const [out, ...paths] = process.argv.slice(2)
  mkdirSync(out, { recursive: true })
  const token = await signIn()
  const chrome = await launch({ width: 1440, height: 900 })
  const page = await chrome.page()
  await page.size(1440, 900, 1)
  await page.goto(`${SITE}/login`)
  await page.run(`localStorage.setItem('gf.token', ${JSON.stringify(token)})`)
  for (const p of paths) {
    await page.goto(`${SITE}${p}`, { settle: 1800 })
    const name = p.replace(/[^a-z0-9]+/gi, '-').replace(/^-|-$/g, '') || 'home'
    writeFileSync(join(out, `${name}.png`), await page.shot())
    console.log(name, await page.run('document.title'), await page.run('location.pathname'))
  }
  await chrome.close()
}
