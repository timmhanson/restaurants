import { useEffect, useRef, useState } from 'react'
import card from '../shots/card.webp'
import followUp from '../shots/follow-up.webp'
import mailPreview from '../shots/mail-preview.webp'
import printOptions from '../shots/print-options.webp'
import redeem from '../shots/redeem.webp'
import { BrowserFrame } from './Frame'

const STEPS = [
  { who: 'you', time: 'about a minute', title: 'Enter the card', say: 'Type what happened, or let the assistant fill the card in from your notes. The guest’s address is checked, and a guest who already has a card on file is pointed out before you send another.', shot: card, at: 'Enter Card', alt: 'The Enter Card screen with the coupon card and the guest’s address filled in' },
  { who: 'you', time: 'two clicks', title: 'Choose “Mailed for you”', say: 'Pick the cards that are waiting, see the price of each one, and confirm. There is nothing to print, no card stock to keep and no stamps to buy.', shot: printOptions, at: 'Print Cards', alt: 'The Print Cards screen with Mailed for you chosen' },
  { who: 'us', time: 'done for you', title: 'Printed on both sides, in your design', say: 'Your design on the front. On the back, your apology, the reward, the name that signs it and a QR code of its own. You see both sides before anything is sent.', shot: mailPreview, at: 'Mail cards', alt: 'Both sides of a coupon card shown before it is mailed' },
  { who: 'us', time: 'done for you', title: 'Stamped, addressed and in the mail', say: 'Each card is printed on 6 × 4 card stock, addressed, stamped and handed to the post office. The site shows where every card stands and the day it went into the mail.', shot: followUp, at: 'Follow Up', alt: 'The Follow Up screen listing mailed cards and where each one stands' },
  { who: 'you', time: 'one scan', title: 'Followed up, and redeemed once', say: 'A few days later you are reminded to check the card arrived. When the guest comes back, your team scans its QR code to see it is genuine and marks it redeemed, so no card is used twice.', shot: redeem, at: 'Scanned card', alt: 'A scanned coupon card shown as genuine, ready to mark redeemed' },
]

/**
 * How a card gets from a complaint to the guest's mailbox, one step at a time, with the real screen for each beside
 * it. It walks through by itself while it is on screen and nobody is pointing at it; a click picks a step.
 */
export default function MailJourney() {
  const [at, setAt] = useState(0)
  const [auto, setAuto] = useState(true)
  const [visible, setVisible] = useState(false)
  const box = useRef<HTMLDivElement>(null)

  useEffect(() => {
    const el = box.current
    if (!el || typeof IntersectionObserver === 'undefined') return
    const io = new IntersectionObserver((e) => setVisible(e.some((x) => x.isIntersecting)), { threshold: 0.25 })
    io.observe(el)
    return () => io.disconnect()
  }, [])
  const running = auto && visible && !window.matchMedia?.('(prefers-reduced-motion: reduce)').matches
  useEffect(() => {
    if (!running) return
    const t = window.setTimeout(() => setAt((i) => (i + 1) % STEPS.length), 6000)
    return () => window.clearTimeout(t)
  }, [running, at])

  const step = STEPS[at]
  return (
    <div className="mk-journey" ref={box} onPointerEnter={() => setAuto(false)}>
      <div className="mk-steps" role="tablist" aria-label="How a card is mailed">
        {STEPS.map((s, i) => (
          <button key={s.title} type="button" role="tab" aria-selected={i === at} className={`mk-step ${i === at ? 'on' : ''} ${running ? 'running' : ''}`} onClick={() => { setAuto(false); setAt(i) }}>
            <span className="n">{i + 1}</span>
            <span>
              <strong className="h">
                {s.title}
                <span className={`you ${s.who === 'us' ? 'us' : ''}`}>{s.who === 'us' ? 'We do this' : `You · ${s.time}`}</span>
              </strong>
              <span className="p">{s.say}</span>
            </span>
            {i === at && <span className="bar" key={`${at}-${running}`} />}
          </button>
        ))}
      </div>
      <div>
        <BrowserFrame at={step.at}>
          <img key={step.shot} className="swap" src={step.shot} alt={step.alt} loading="lazy" />
        </BrowserFrame>
        <p className="mk-caption">The real screens, with made-up guests.</p>
      </div>
    </div>
  )
}
