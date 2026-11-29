import { useEffect, useRef, useState } from 'react'

const BY_HAND = [
  { what: 'Find a card and write the apology out by hand', min: 4 },
  { what: 'Look up the guest and address the card', min: 2 },
  { what: 'Find a stamp and get it to the mailbox', min: 3 },
  { what: 'Note it somewhere so nobody sends a second one', min: 2 },
  { what: 'Write the guest an apology email', min: 3 },
  { what: 'Remember to check, days later, that it arrived', min: 1 },
]
const WITH_US = [
  { what: 'Type what happened and press Process', min: 0.75 },
  { what: 'Check the card and the email the assistant drafted', min: 0.5 },
  { what: 'Choose “Mailed for you” and confirm', min: 0.25 },
]
const total = (rows: { min: number }[]) => rows.reduce((a, r) => a + r.min, 0)
const HAND = total(BY_HAND)
const OURS = total(WITH_US)
const mins = (m: number) => (m < 1 ? `${Math.round(m * 60)} sec` : `${m % 1 === 0 ? m : m.toFixed(1)} min`)
const hours = (m: number) => { const h = m / 60; return h >= 10 ? Math.round(h).toString() : (Math.round(h * 10) / 10).toString() }
const unit = (m: number) => (hours(m) === '1' ? 'hour' : 'hours')

/**
 * What a card costs in time, by hand and with the site, and what that adds up to over a month for the number of
 * cards the visitor chooses. The minutes are our own estimates, and the page says so.
 */
export default function TimeSaver() {
  const [cards, setCards] = useState(40)
  const [shown, setShown] = useState(false)
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const el = box.current
    if (!el || typeof IntersectionObserver === 'undefined') return setShown(true)
    const io = new IntersectionObserver((e) => { if (e.some((x) => x.isIntersecting)) setShown(true) }, { threshold: 0.2 })
    io.observe(el)
    return () => io.disconnect()
  }, [])

  const saved = (HAND - OURS) * cards
  const list = (rows: { what: string; min: number }[]) => (
    <ul className="mk-time-list">
      {rows.map((r) => (
        <li key={r.what}>
          <span>{r.what}</span>
          <span>{mins(r.min)}</span>
          <span className="track"><i style={{ width: shown ? `${(r.min / 4) * 100}%` : 0 }} /></span>
        </li>
      ))}
    </ul>
  )
  return (
    <div ref={box}>
      <div className="mk-time">
        <div className="mk-time-col">
          <h3>By hand <b>{mins(HAND)}</b></h3>
          {list(BY_HAND)}
        </div>
        <div className="mk-time-col ours">
          <h3>With Next One On Us <b>{mins(OURS)}</b></h3>
          {list(WITH_US)}
          <p style={{ marginTop: '1.2rem', color: 'var(--mk-muted)', fontSize: '0.98rem' }}>
            Printing, addressing, the stamp, the trip to the mailbox, the record of who got what and the reminder to follow up are done for you.
          </p>
        </div>
      </div>
      <div className="mk-calc">
        <div>
          <label htmlFor="mk-cards">Guests you send a card to each month: <output htmlFor="mk-cards">{cards}</output></label>
          <input id="mk-cards" type="range" min={5} max={300} step={5} value={cards} onChange={(e) => setCards(Number(e.target.value))} />
          <div className="ticks"><span>5</span><span>100</span><span>200</span><span>300</span></div>
        </div>
        <div className="mk-calc-out" aria-live="polite">
          <div><b>{hours(HAND * cards)}</b><span>{unit(HAND * cards)} a month by hand</span></div>
          <div><b>{hours(OURS * cards)}</b><span>{unit(OURS * cards)} a month with us</span></div>
          <div className="win"><b>{hours(saved)}</b><span>{unit(saved)} back each month, about {Math.round((saved * 12) / 60 / 8)} working days a year</span></div>
        </div>
      </div>
      <p className="mk-fine">These minutes are our estimates of a typical card. Yours will differ: move the slider to match your restaurants.</p>
    </div>
  )
}
