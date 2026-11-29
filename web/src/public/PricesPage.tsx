import { Link } from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import PublicLayout, { PageHead, dollars, usePublicSite } from './PublicLayout'

const pct = (n: number) => `${Number(n.toFixed(2))}%`

/** What everything costs, read from the site as it is set now, so this page and a group's own screens never disagree. */
export default function PricesPage() {
  const site = usePublicSite()
  const { user } = useAuth()
  const p = site?.prices
  const start = user ? { to: '/enter', label: 'Open the site' } : site && !site.signUpOpen ? { to: '/contact', label: 'Get started' } : { to: '/signup', label: 'Create your account' }

  return (
    <PublicLayout title="Prices">
      <PageHead kicker="Prices" title="Pay for the cards you send. Nothing else.">
        No monthly fee, no set-up fee and no contract. You are billed once a month for what went out that month, and you set the most that may ever be.
        {site && (site.freeMailedCards > 0 || site.freeAssistantUses > 0)
          ? ` To start, ${[site.freeMailedCards > 0 ? `${site.freeMailedCards} mailed card${site.freeMailedCards === 1 ? '' : 's'}` : '', site.freeAssistantUses > 0 ? `${site.freeAssistantUses} presses of the assistant` : ''].filter(Boolean).join(' and ')} are on us, with no payment method needed.`
          : ''}
      </PageHead>
      <section className="mk-section" style={{ paddingTop: '3.5rem' }}>
        <div className="mk-wrap">
          {!p ? (
            <p className="mk-lead">Loading…</p>
          ) : (
            <>
              <div className="mk-prices" style={{ marginTop: 0 }}>
                <div className="mk-price best">
                  <span className="flag">Most chosen</span>
                  <h3>Mailed for you</h3>
                  <div className="amt">{dollars(p.mailedCents)}<small>a card</small></div>
                  <p className="say">We print it, address it, stamp it and post it. You press one button.</p>
                  <ul className="mk-ticks">
                    <li>6 × 4 card, printed on both sides in your design</li>
                    {site && site.freeMailedCards > 0 && <li>Your first {site.freeMailedCards === 1 ? 'card is' : `${site.freeMailedCards} cards are`} free</li>}
                    <li>Postage included</li>
                    <li>You see both sides and the price before it goes</li>
                    <li>The day it went into the mail, on your screen</li>
                    <li>A test mode to try it with no real mail</li>
                  </ul>
                  <Link to={start.to} className="mk-btn mk-btn-blue">{start.label}</Link>
                </div>
                <div className="mk-price">
                  <h3>Print it yourself</h3>
                  <div className="amt">{p.printCents > 0 ? dollars(p.printCents) : 'Free'}{p.printCents > 0 && <small>a card</small>}</div>
                  <p className="say">Print on your own card stock and put a stamp on it by hand.</p>
                  <ul className="mk-ticks">
                    <li>{p.printCents > 0 ? 'Charged once per card, the first time it prints' : 'No charge for printing'}</li>
                    <li>The same design, signature and QR code</li>
                    <li>Reprint a card as often as you need</li>
                    <li>Follow-up reminders and records all the same</li>
                  </ul>
                  <Link to={start.to} className="mk-btn mk-btn-line">{start.label}</Link>
                </div>
                <div className="mk-price">
                  <h3>The assistant</h3>
                  <div className="amt">{p.assistant[0]?.price}<small>a press, and up</small></div>
                  <p className="say">Reads your notes, fills in the card, suggests the reward and drafts the email.</p>
                  <ul className="mk-ticks">
                    {site && site.freeAssistantUses > 0 && <li>Your first {site.freeAssistantUses} presses are free</li>}
                    <li>Optional, and off until you switch it on</li>
                    <li>The email is drafted at no extra cost</li>
                    <li>A monthly limit ({dollars(p.assistantMonthlyLimitCents)} to begin with)</li>
                    <li>Not charged if it cannot give an answer</li>
                  </ul>
                  <Link to="/#assistant" className="mk-btn mk-btn-line">See it work</Link>
                </div>
              </div>

              <h2 className="mk-h2" style={{ marginTop: '4.5rem', maxWidth: 'none' }}>Everything, line by line</h2>
              <table className="mk-table">
                <thead><tr><th>What</th><th>Price</th></tr></thead>
                <tbody>
                  <tr><td>Your account, your restaurants and every person you add<small>Owners, managers and the shared team login. As many as you need.</small></td><td className="num">Free</td></tr>
                  <tr><td>A card mailed for you<small>Printing on both sides, the card stock, postage and posting. Sending the same card again is paid for again.</small></td><td className="num">{dollars(p.mailedCents)}</td></tr>
                  <tr><td>A card you print yourself<small>Once per card, at its first print. You supply the card stock and the stamp.</small></td><td className="num">{p.printCents > 0 ? dollars(p.printCents) : 'Free'}</td></tr>
                  {p.assistant.map((l) => (
                    <tr key={l.name}><td>The assistant: {l.name}<small>{l.says} Per press of Process.</small></td><td className="num">{l.price}</td></tr>
                  ))}
                  <tr><td>Having your coupon card designed for you<small>Three designs each time you ask, up to {p.designTries} times.</small></td><td className="num">Free</td></tr>
                  <tr><td>Address checking, follow-up reminders, analytics, permissions and the audit log<small>Part of the site for everyone.</small></td><td className="num">Free</td></tr>
                </tbody>
              </table>

              <div className="mk-note">
                <strong>How the bill works.</strong> One bill a month for what was sent, for your whole group or one for each restaurant. Pay by card or straight from a bank account
                {p.cardFeePercent > 0 || p.bankFeePercent > 0 ? (
                  <> (a processing fee is added to the bill: {pct(p.cardFeePercent)} for a credit card, {pct(p.bankFeePercent)} for a bank account)</>
                ) : null}
                . You choose the most you may be billed for mailing in a month, and nothing is mailed past it.
              </div>
              <p className="mk-lead" style={{ marginTop: '2.5rem' }}>
                More than a handful of restaurants, or a question about any of this? <Link to="/contact">Talk to us</Link>.
              </p>
            </>
          )}
        </div>
      </section>
    </PublicLayout>
  )
}
