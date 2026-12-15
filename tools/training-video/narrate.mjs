// Speaks the script with the Mac's own voice, one line at a time, and lays the lines out on the film's clock.
// Writes build/narration.wav (one track, the film's full length), build/timeline.json (when each scene and line
// starts and ends) and build/captions.vtt. Change narration.json and run again; the picture follows the timeline.
import { execFileSync } from 'node:child_process'
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const here = dirname(fileURLToPath(import.meta.url))
const build = join(here, 'build')
mkdirSync(join(build, 'lines'), { recursive: true })
const script = JSON.parse(readFileSync(join(here, 'narration.json'), 'utf8'))
const RATE = 44100
const GAP_LINE = 0.38        // a breath between sentences
const LEAD = 0.9             // picture before the first word of a scene
const TAIL = 0.55            // picture after the last word of a scene

/** The samples of a 16-bit mono WAV file. */
function samples(file) {
  const b = readFileSync(file)
  let at = 12
  while (at < b.length) {
    const id = b.toString('ascii', at, at + 4), size = b.readUInt32LE(at + 4)
    if (id === 'data') return new Int16Array(b.buffer.slice(b.byteOffset + at + 8, b.byteOffset + at + 8 + Math.min(size, b.length - at - 8)))
    at += 8 + size + (size % 2)
  }
  throw new Error('no sound in ' + file)
}
/** Cuts the silence the voice leaves before and after a sentence, keeping a little. */
function trim(s) {
  const quiet = 220, keep = Math.round(RATE * 0.03)
  let a = 0, z = s.length - 1
  while (a < z && Math.abs(s[a]) < quiet) a++
  while (z > a && Math.abs(s[z]) < quiet) z--
  return s.subarray(Math.max(0, a - keep), Math.min(s.length, z + keep))
}

// 1. Speak every line. A line may name words in it ("cues") the picture should change on: how far into the line
//    each one comes is measured by speaking the line up to that word.
const speak = (text, file) => {
  execFileSync('say', ['-v', script.voice, '-r', String(script.rate), '--file-format=WAVE', `--data-format=LEI16@${RATE}`, '-o', file, text.replace(/Next One On Us/g, 'Next One, On Us')])
  return trim(samples(file))
}
const spoken = []
let n = 0
for (const scene of script.scenes) {
  const lines = []
  for (const line of scene.lines) {
    const text = typeof line === 'string' ? line : line.text
    const pcm = speak(text, join(build, 'lines', `${String(++n).padStart(2, '0')}.wav`))
    const cues = {}
    for (const cue of (typeof line === 'string' ? [] : line.cues ?? [])) {
      const at = text.indexOf(cue)
      if (at < 0) throw new Error(`"${cue}" is not in: ${text}`)
      cues[cue] = at === 0 ? 0 : Math.min(pcm.length, speak(text.slice(0, at).trim().replace(/[,.]$/, ''), join(build, 'lines', 'cue.wav')).length) / RATE
    }
    lines.push({ text, pcm, seconds: pcm.length / RATE, cues })
  }
  spoken.push({ id: scene.id, air: scene.air, lines })
}

// 2. Lay them out. Each scene is as long as its words need; what is left of the film's length is shared out
//    between the scenes as breathing room, a little more for the scenes with the most to look at.
const need = spoken.map((s) => LEAD + s.lines.reduce((t, l) => t + l.seconds, 0) + GAP_LINE * (s.lines.length - 1) + TAIL)
const total = need.reduce((a, b) => a + b, 0)
const spare = script.length - total
if (spare < 0) throw new Error(`The script runs ${(-spare).toFixed(1)} seconds over ${script.length} seconds. Shorten it or raise the rate.`)
const weight = spoken.map((s) => s.air ?? s.lines.length)
const weights = weight.reduce((a, b) => a + b, 0)
const track = new Int16Array(Math.round(script.length * RATE))
const timeline = { length: script.length, scenes: [] }
const cues = []
let clock = 0
spoken.forEach((scene, i) => {
  const extra = spare * weight[i] / weights
  const start = clock, end = i === spoken.length - 1 ? script.length : clock + need[i] + extra
  const pause = GAP_LINE + (scene.lines.length > 1 ? extra * 0.6 / (scene.lines.length - 1) : 0)
  let at = start + LEAD + (scene.lines.length > 1 ? extra * 0.15 : extra * 0.3)
  const lines = scene.lines.map((l) => {
    const from = at, to = at + l.seconds
    const offset = Math.round(from * RATE)
    for (let k = 0; k < l.pcm.length && offset + k < track.length; k++) track[offset + k] = l.pcm[k]
    cues.push({ from, to, text: l.text })
    at = to + pause
    return { text: l.text, from: +from.toFixed(3), to: +to.toFixed(3), cues: Object.fromEntries(Object.entries(l.cues).map(([k, v]) => [k, +(from + v).toFixed(3)])) }
  })
  timeline.scenes.push({ id: scene.id, start: +start.toFixed(3), end: +end.toFixed(3), lines })
  clock = end
})

// 3. Write the sound, the timeline and the captions.
const header = Buffer.alloc(44)
header.write('RIFF', 0); header.writeUInt32LE(36 + track.length * 2, 4); header.write('WAVEfmt ', 8)
header.writeUInt32LE(16, 16); header.writeUInt16LE(1, 20); header.writeUInt16LE(1, 22); header.writeUInt32LE(RATE, 24)
header.writeUInt32LE(RATE * 2, 28); header.writeUInt16LE(2, 32); header.writeUInt16LE(16, 34); header.write('data', 36); header.writeUInt32LE(track.length * 2, 40)
writeFileSync(join(build, 'narration.wav'), Buffer.concat([header, Buffer.from(track.buffer)]))
writeFileSync(join(build, 'timeline.json'), JSON.stringify(timeline, null, 1))
const stamp = (t) => { const m = Math.floor(t / 60), s = t - m * 60; return `${String(m).padStart(2, '0')}:${s.toFixed(3).padStart(6, '0')}` }
writeFileSync(join(build, 'captions.vtt'), 'WEBVTT\n\n' + cues.map((c, i) => `${i + 1}\n00:${stamp(c.from)} --> 00:${stamp(Math.max(c.to + 0.25, c.from + 1.2))}\n${c.text}\n`).join('\n'))
console.log(`words need ${total.toFixed(1)} s of ${script.length} s; ${spare.toFixed(1)} s shared out as pauses`)
for (const s of timeline.scenes) console.log(s.id.padEnd(8), s.start.toFixed(1).padStart(6), '→', s.end.toFixed(1).padStart(6), `(${(s.end - s.start).toFixed(1)} s)`)
