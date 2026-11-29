import { useEffect, useRef, useState } from 'react'

const FACES = [
  { face: '🙂', name: 'A small slip', reward: 'a free drink' },
  { face: '😐', name: 'Let down', reward: 'a free dessert' },
  { face: '🙁', name: 'Upset', reward: 'a free sandwich' },
  { face: '😠', name: 'Angry', reward: '$5 off your next visit' },
  { face: '😡', name: 'Furious', reward: '$10 off your next visit' },
]

const CASES = [
  {
    label: 'A phone call',
    note: 'Jordan Avery called, 555-0142. Drove 40 minutes home to Springfield and found the fries missing from the order. Polite about it. Email is jordan@example.com.',
    pick: 1,
    why: 'A real mistake, made worse by the long drive, but told calmly and with no strong words.',
    tags: [['Reason', 'Missing item'], ['Guest', 'Jordan Avery'], ['Phone', '555-0142'], ['City', 'Springfield']],
    subject: 'Your missing fries',
    mail: 'Hello Jordan,\n\nThank you for calling to tell us. We are sorry the fries were missing from your order, and sorrier still that you only found out after the drive home.\n\nA coupon card is on its way to you by mail so we can make it right. We would be glad to see you again.',
  },
  {
    label: 'The second time',
    note: 'Mr. Rivera came through the drive-thru and his food was cold. He was polite, but said it is the second time this month.',
    pick: 3,
    why: 'The guest was polite, but cold food twice in a month is a repeat of the same problem.',
    tags: [['Reason', 'Food temperature'], ['Guest', 'Mr. Rivera'], ['Came in', 'Drive-thru']],
    subject: 'We are sorry your food was cold',
    mail: 'Hello Mr. Rivera,\n\nThank you for telling us about your visit to our drive-thru. We are sorry your food was cold, and that it is the second time it has happened.\n\nA coupon card is being mailed to you. We will do everything we can to get it right next time.',
  },
  {
    label: 'A ruined birthday',
    note: 'Table of six waited 50 minutes on Saturday, nobody checked on them and the birthday dessert never came out. Mrs. Chen was shouting at the host stand when they left.',
    pick: 4,
    why: 'A long wait, no attention and a missed birthday, and the guest left shouting.',
    tags: [['Reason', 'Service'], ['Guest', 'Mrs. Chen'], ['Party', 'Six']],
    subject: 'We let your family down on Saturday',
    mail: 'Dear Mrs. Chen,\n\nSaturday was a birthday, and we let your family wait far too long, left you without attention and never brought the dessert. I am truly sorry.\n\nA coupon card is on its way to you by mail. I would like the chance to do this properly: please ask for me when you come in.',
  },
]

type Stage = 'typing' | 'ready' | 'reading' | 'done'

/**
 * The assistant, working on a made-up guest: the manager's note is typed in, Process is pressed, and the card comes
 * back filled in, with a face for how upset the guest was, the reward that face stands for and a drafted email.
 * Choosing another face changes the reward, exactly as it does on Enter Card. Nothing here leaves the page.
 */
export default function AssistantDemo({ price }: { price: string }) {
  const [which, setWhich] = useState(0)
  const [stage, setStage] = useState<Stage>('typing')
  const [typed, setTyped] = useState(0)
  const [face, setFace] = useState(CASES[0].pick)
  const [mailed, setMailed] = useState(0)
  const [seen, setSeen] = useState(false)
  const auto = useRef(true)
  const box = useRef<HTMLDivElement>(null)
  const c = CASES[which]
  const still = typeof window !== 'undefined' && window.matchMedia?.('(prefers-reduced-motion: reduce)').matches

  useEffect(() => {
    const el = box.current
    if (!el || typeof IntersectionObserver === 'undefined') return setSeen(true)
    const io = new IntersectionObserver((e) => { if (e.some((x) => x.isIntersecting)) setSeen(true) }, { threshold: 0.3 })
    io.observe(el)
    return () => io.disconnect()
  }, [])

  // The note types itself in, once the demonstration is on screen.
  useEffect(() => {
    if (!seen || stage !== 'typing') return
    if (still) { setTyped(c.note.length); setStage('ready'); return }
    if (typed >= c.note.length) { setStage('ready'); return }
    const t = window.setTimeout(() => setTyped((n) => Math.min(c.note.length, n + 3)), 22)
    return () => window.clearTimeout(t)
  }, [seen, stage, typed, c.note.length, still])
  // The first time through it presses Process by itself, so the visitor sees the whole thing without a click.
  useEffect(() => {
    if (stage !== 'ready' || !auto.current) return
    const t = window.setTimeout(() => process(), 700)
    return () => window.clearTimeout(t)
  }, [stage])
  useEffect(() => {
    if (stage !== 'reading') return
    const t = window.setTimeout(() => { setFace(c.pick); setMailed(still ? c.mail.length : 0); setStage('done') }, still ? 0 : 1100)
    return () => window.clearTimeout(t)
  }, [stage, c.pick, c.mail.length, still])
  useEffect(() => {
    if (stage !== 'done' || mailed >= c.mail.length) return
    const t = window.setTimeout(() => setMailed((n) => Math.min(c.mail.length, n + 6)), 18)
    return () => window.clearTimeout(t)
  }, [stage, mailed, c.mail.length])

  const process = () => { auto.current = false; setStage('reading') }
  const choose = (i: number) => { auto.current = false; setWhich(i); setTyped(0); setStage('typing') }

  return (
    <div ref={box}>
      <div className="mk-ai">
        <div className="mk-ai-box">
          <h3>1. Type what happened, in your own words</h3>
          <div className="mk-chips" role="tablist" aria-label="Examples">
            {CASES.map((x, i) => (
              <button key={x.label} type="button" role="tab" aria-selected={i === which} className={`mk-chip ${i === which ? 'on' : ''}`} onClick={() => choose(i)}>{x.label}</button>
            ))}
          </div>
          <div className="mk-typed" aria-live="off">
            {c.note.slice(0, typed)}
            {stage === 'typing' && <span className="caret" />}
          </div>
          <div className="mk-ai-go">
            <button type="button" className="mk-btn mk-btn-blue" onClick={process} disabled={stage !== 'ready'}>
              {stage === 'done' ? 'Processed' : stage === 'reading' ? 'Reading…' : `Process · ${price}`}
            </button>
            <small>One press, one small charge. The email is drafted at no extra cost.</small>
          </div>
        </div>
        <div className="mk-ai-box mk-ai-out" aria-live="polite">
          <h3>2. Check what it filled in, and save</h3>
          {stage !== 'done' ? (
            <div className="mk-ai-wait">
              <div>
                {stage === 'reading' ? <div className="mk-dots"><i /><i /><i /></div> : null}
                <div>{stage === 'reading' ? 'Reading the note…' : 'The card, the reward and the email appear here.'}</div>
              </div>
            </div>
          ) : (
            <div className="mk-pop" key={which}>
              <div className="mk-faces" role="radiogroup" aria-label="How upset was the guest?">
                {FACES.map((f, i) => (
                  <button key={f.name} type="button" role="radio" aria-checked={i === face} className={`mk-facebtn ${i === face ? 'on' : ''}`} onClick={() => setFace(i)}>
                    <span className="f">{f.face}</span>
                    <b>{f.name}</b>
                    <small>{f.reward}</small>
                  </button>
                ))}
              </div>
              <p className="mk-why">{face === c.pick ? `Why: ${c.why}` : 'You chose a different face, so the reward on the card changed with it.'}</p>
              <div className="mk-filled">
                <div className="enjoy">Please enjoy <b>{FACES[face].reward}</b> the next time you visit us.</div>
                <div className="mk-tags">
                  {c.tags.map(([k, v]) => <span className="mk-tag" key={k}>{k}: <b>{v}</b></span>)}
                </div>
              </div>
              <div className="mk-mail">
                <span className="subj">Subject: {c.subject}</span>
                {c.mail.slice(0, mailed)}
              </div>
            </div>
          )}
        </div>
      </div>
      <p className="mk-caption">A demonstration with made-up guests: try another example, or another face. On the real screen you check every field before the card is saved.</p>
    </div>
  )
}
