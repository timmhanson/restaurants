import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import AssistantDemo from './home/AssistantDemo'
import { BrowserFrame } from './home/Frame'
import MailJourney from './home/MailJourney'
import Postcard from './home/Postcard'
import TimeSaver from './home/TimeSaver'
import PublicLayout, { Reveal, dollars, freeToStart, usePublicSite } from './PublicLayout'
import analytics from './shots/analytics.webp'
import assistant from './shots/assistant.webp'
import cardDesign from './shots/card-design.webp'
import followUp from './shots/follow-up.webp'

const icon = (d: string) => (
  <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d={d} /></svg>
)
const FEATURES = [
  { title: 'Addresses checked first', say: 'A guest’s address is checked against postal records before the card goes out, with a corrected one offered when it is nearly right. Fewer cards come back.', icon: icon('M12 21s-7-6.2-7-11a7 7 0 0 1 14 0c0 4.800-7 11-7 11zM9.500 10l1.800 1.800L14.800 8.300') },
  { title: 'Repeat guests spotted', say: 'A guest who already has a card on file is pointed out, and a likely double entry is caught before it is saved. Nobody gets two cards for one visit.', icon: icon('M16 11a4 4 0 1 0-8 0M4 20a8 8 0 0 1 16 0M19 4v4M17 6h4') },
  { title: 'Nothing forgotten', say: 'Cards still waiting to go out and guests due a follow-up show as a red count beside the menu, the way they do on your phone.', icon: icon('M6 8a6 6 0 0 1 12 0c0 7 3 8 3 8H3s3-1 3-8M10 20a2 2 0 0 0 4 0') },
  { title: 'Redeemed once, by a scan', say: 'Every card carries a QR code of its own. Your team scans it at the counter, sees the card is genuine and marks it redeemed, so it cannot be used twice.', icon: icon('M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h2v2h-2zM18 14h2v2M14 18h2v2M18 18h2v2') },
  { title: 'Your design on the card', say: 'Put your logo, colours and a photo on the card, or press “Design it for me” and choose from three designs drawn up for you. Designing is free.', icon: icon('M4 20l4-1 11-11-3-3L5 16l-1 4zM14 6l3 3') },
  { title: 'See the patterns, restaurant by restaurant', say: 'Graphs of guest comments by restaurant, by reason and over time, and of how quickly guests are answered, so you can fix the cause and not only answer the guest.', icon: icon('M4 20V10M10 20V4M16 20v-7M22 20H2') },
  { title: 'The right access for everyone', say: 'Administrators for the group, owners for their restaurants, managers with only what you allow, and a shared team login that can enter a card and nothing else.', icon: icon('M12 3l8 3v6c0 4.500-3.500 7.500-8 9-4.500-1.500-8-4.500-8-9V6l8-3zM9 12l2 2 4-4') },
  { title: 'A record of everything', say: 'Every card entered, changed, sent and redeemed is written down with who did it and when. When someone asks what happened, you can show them.', icon: icon('M6 3h9l4 4v14H6zM14 3v5h5M9 13h7M9 17h7') },
  { title: 'One bill, with a limit you set', say: 'A bill each month for the cards that were sent: one for the group or one per restaurant, each paid from its own card or bank account if you like, with a monthly limit so it is never a surprise.', icon: icon('M3 7h18v11H3zM3 11h18M7 15h4') },
]

const LOOKS = [
  { tab: 'Entering a card', at: 'Enter Card', shot: assistant, say: 'Type what happened and press Process. The assistant chooses a face for how upset the guest was, suggests the reward and drafts the email.', alt: 'The assistant on the Enter Card screen with five faces and a suggested reward' },
  { tab: 'Following up', at: 'Follow Up', shot: followUp, say: 'Every card that has gone out, where it stands, and who is due a call to check it arrived.', alt: 'The Follow Up screen' },
  { tab: 'Analytics', at: 'Analytics', shot: analytics, say: 'What guests tell you, at which restaurant, and how quickly they are answered.', alt: 'The Analytics screen with graphs of comments' },
  { tab: 'Card design', at: 'Card Design', shot: cardDesign, say: 'Lay the card out yourself, upload your own artwork, or have three designs drawn up for you.', alt: 'The Card Design screen' },
]

/** The questions people ask first. Two of the answers depend on what a new account starts with, so they are built from what the site says. */
const faq = (freeCards: number, freePresses: number): [string, string][] => [
  ['What does the guest receive?', 'A 6 × 4 postcard in your design: your message, the reward you chose, the date it is good until, the name of the person who signs it and a QR code of its own for your team to scan when it is redeemed.'],
  ['Do I have to have cards mailed for me?', 'No. You can print cards on your own printer and stamp them yourself whenever you like, and have others mailed for you. Each restaurant can choose its usual way. If you already have cards printed with your design, only each guest’s details are printed onto them, placed to fit your card.'],
  ['Can I try it before I pay anything?', `Yes. Creating an account costs nothing${freeCards > 0 ? `, your first ${freeCards === 1 ? 'mailed card is' : `${freeCards} mailed cards are`} free` : ''}${freePresses > 0 ? `, and so are your first ${freePresses} presses of the assistant` : ''}. There is also a test mode that takes you through every step and shows both sides of the card without anything being printed or posted.`],
  ['Who at my restaurants can use it?', 'You decide. Owners see their own restaurants, managers get only the permissions you give them, and the shared team login can enter a card and nothing else. Anything that spends money needs its own permission.'],
  ['Is the assistant required?', 'No. It is off until you switch it on, each press of Process is priced on the button, and there is a monthly limit. You can always fill the card in yourself.'],
  ['How am I billed?', 'Once a month, for the cards sent that month. Choose one bill for everything or one for each restaurant, pay by card or from a bank account (each restaurant can pay its bill from its own), and set the most you are willing to be billed in a month.'],
  ['What happens to my guests’ information?', 'It is used to send their card and to help you follow up, and for nothing else. It is never sold or used for advertising. The Privacy page says exactly what is kept and why.'],
]

export default function HomePage() {
  const { user } = useAuth()
  const site = usePublicSite()
  const [look, setLook] = useState(0)
  const mailed = site ? dollars(site.prices.mailedCents) : '$0.99'
  const printed = site ? dollars(site.prices.printCents) : '$0.03'
  const balanced = site?.prices.assistant.find((l) => l.name === 'Balanced')?.price ?? '1.8¢'
  const cheapest = site?.prices.assistant[0]?.price ?? '0.1¢'
  const freeCards = site?.freeMailedCards ?? 0
  const freePresses = site?.freeAssistantUses ?? 0
  const start = user ? { to: '/enter', label: 'Open the site' } : site && !site.signUpOpen ? { to: '/contact', label: 'Get started' } : { to: '/signup', label: 'Create your account' }

  return (
    <PublicLayout overHero>
      <section className="mk-hero">
        <div className="mk-wrap mk-hero-grid">
          <div className="mk-hero-pitch">
            <h1>Every guest deserves a <em>great comeback.</em></h1>
            <p className="mk-hero-say">
              Turn a disappointing visit into a reason to return. Your team types what happened; we print and mail a signed coupon card, then track the follow-up.
            </p>
            <div className="mk-hero-cta">
              <Link to={start.to} className="mk-btn mk-btn-primary">{start.label}</Link>
              <Link to="/#mailing" className="mk-btn mk-btn-ghost">See how it works</Link>
            </div>
            <ul className="mk-hero-points">
              {freeCards > 0 ? <li>Your first {freeCards === 1 ? 'card' : `${freeCards} cards`} mailed free</li> : <li>{mailed} a card, printed and mailed</li>}
              <li>No monthly fee</li>
              <li>{freeCards > 0 ? 'No payment method to start' : 'Free to set up'}</li>
            </ul>
          </div>
          <div className="mk-hero-card">
            <Postcard offer="a free dessert" />
          </div>
        </div>
      </section>

      <div className="mk-wrap">
        <div className="mk-stats">
          <div className="mk-stat"><b>{freeCards > 0 ? `${freeCards} free` : 'No monthly fee'}</b><span>{freeCards > 0 ? 'mailed cards to start, with no payment method needed' : 'and no contract: you pay for the cards you send'}</span></div>
          <div className="mk-stat"><b>{mailed}</b><span>a card, printed on both sides, stamped and mailed for you</span></div>
          <div className="mk-stat"><b>Zero</b><span>card stock to keep, stamps to buy or trips to the mailbox</span></div>
        </div>
      </div>

      <section className="mk-section tint" id="mailing" style={{ marginTop: '-3rem', paddingTop: '9rem' }}>
        <div className="mk-wrap">
          <Reveal>
            <div className="mk-kicker">Mailed for you</div>
            <h2 className="mk-h2">From a guest’s comment to their mailbox, without you touching a stamp.</h2>
            <p className="mk-lead">
              The card that brings a guest back is the one that actually arrives. So the printing, the addressing, the postage and the posting are done for you, every time.
            </p>
          </Reveal>
          <Reveal><MailJourney /></Reveal>
        </div>
      </section>

      <section className="mk-section dark" id="time">
        <div className="mk-wrap">
          <Reveal>
            <div className="mk-kicker light">The time it gives back</div>
            <h2 className="mk-h2">A quarter of an hour by hand. About a minute and a half here.</h2>
            <p className="mk-lead">Making it right by hand is six small jobs, and on a busy night they are the first to be skipped. Here is where the time goes, and what you get back.</p>
          </Reveal>
          <Reveal><TimeSaver /></Reveal>
        </div>
      </section>

      <section className="mk-section" id="assistant">
        <div className="mk-wrap">
          <Reveal className="mk-center">
            <div className="mk-kicker">The assistant</div>
            <h2 className="mk-h2">Tell it what happened. It does the paperwork.</h2>
            <p className="mk-lead">
              Type your notes the way you would say them, or paste the guest’s own message. The assistant fills in the card, judges how upset the guest was, suggests a fair reward and drafts the apology email. You stay in charge: check it, change it, save it.
            </p>
          </Reveal>
          <Reveal><AssistantDemo price={balanced} /></Reveal>
          <Reveal>
            <div className="mk-grid" style={{ marginTop: '2.5rem' }}>
              <div className="mk-tile"><h3>A fair reward, every time</h3><p>Five faces, from a small slip to furious, each tied to a reward you choose. Two managers reading the same complaint land on the same answer.</p></div>
              <div className="mk-tile"><h3>Priced on the button</h3><p>{freePresses > 0 ? `Your first ${freePresses} presses are free. After that, three` : 'Three'} levels, from {cheapest} to {site?.prices.assistant.at(-1)?.price ?? '3¢'} a press. It is off until you switch it on, and you set the most it may cost in a month.</p></div>
              <div className="mk-tile"><h3>Your card, designed for you</h3><p>Say what you would like, upload a picture to work from, and choose from three finished designs for your coupon card. Free.</p></div>
            </div>
          </Reveal>
        </div>
      </section>

      <section className="mk-section tint" id="features">
        <div className="mk-wrap">
          <Reveal className="mk-center">
            <div className="mk-kicker">Everything else it does</div>
            <h2 className="mk-h2">Built for the way restaurants actually run.</h2>
            <p className="mk-lead">One restaurant or forty, one owner or a group of them: the same simple screen for the person entering the card, and the controls you need behind it.</p>
          </Reveal>
          <div className="mk-grid">
            {FEATURES.map((f, i) => (
              <Reveal key={f.title} delay={(i % 3) * 80}>
                <div className="mk-tile" style={{ height: '100%' }}>
                  <div className="ico">{f.icon}</div>
                  <h3>{f.title}</h3>
                  <p>{f.say}</p>
                </div>
              </Reveal>
            ))}
          </div>
        </div>
      </section>

      <section className="mk-section" id="look">
        <div className="mk-wrap">
          <Reveal className="mk-center">
            <div className="mk-kicker">A look inside</div>
            <h2 className="mk-h2">Simple enough for a busy shift.</h2>
          </Reveal>
          <Reveal>
            <div className="mk-tabs" role="tablist" aria-label="Screens">
              {LOOKS.map((l, i) => (
                <button key={l.tab} type="button" role="tab" aria-selected={i === look} className={`mk-chip ${i === look ? 'on' : ''}`} onClick={() => setLook(i)}>{l.tab}</button>
              ))}
            </div>
            <div className="mk-look">
              <BrowserFrame at={LOOKS[look].at}>
                <img key={LOOKS[look].shot} className="swap" src={LOOKS[look].shot} alt={LOOKS[look].alt} loading="lazy" />
              </BrowserFrame>
              <p className="mk-look-say">{LOOKS[look].say}</p>
            </div>
          </Reveal>
        </div>
      </section>

      <section className="mk-section cream" id="prices">
        <div className="mk-wrap">
          <Reveal className="mk-center">
            <div className="mk-kicker">Prices</div>
            <h2 className="mk-h2">Pay for the cards you send. Nothing else.</h2>
            <p className="mk-lead">
              No monthly fee, no contract and nothing to install.
              {freeCards > 0 || freePresses > 0 ? ` To start, ${freeToStart(freeCards, freePresses)}.` : ''}
            </p>
          </Reveal>
          <Reveal>
            <div className="mk-prices">
              <div className="mk-price best">
                <span className="flag">Most chosen</span>
                <h3>Mailed for you</h3>
                <div className="amt">{mailed}<small>a card</small></div>
                <p className="say">Printed on both sides, addressed, stamped and posted.</p>
                <ul className="mk-ticks"><li>Postage included</li><li>Your own design</li><li>Tracked through the mail with USPS scans</li></ul>
                <Link to="/prices" className="mk-btn mk-btn-blue">See all prices</Link>
              </div>
              <div className="mk-price">
                <h3>Print it yourself</h3>
                <div className="amt">{printed}<small>a card</small></div>
                <p className="say">Print on your own cards, blank or already printed with your design, and add a stamp by hand.</p>
                <ul className="mk-ticks"><li>Charged once per card</li><li>The same design and QR code</li><li>Reminders and records all the same</li></ul>
                <Link to="/prices" className="mk-btn mk-btn-line">See all prices</Link>
              </div>
              <div className="mk-price">
                <h3>The assistant</h3>
                <div className="amt">{cheapest}<small>a press, and up</small></div>
                <p className="say">Fills in the card and drafts the email. Optional.</p>
                <ul className="mk-ticks"><li>Three levels to choose from</li><li>A monthly limit you set</li><li>Card design help is free</li></ul>
                <Link to="/prices" className="mk-btn mk-btn-line">See all prices</Link>
              </div>
            </div>
          </Reveal>
        </div>
      </section>

      <section className="mk-section" id="questions">
        <div className="mk-wrap">
          <Reveal className="mk-center">
            <div className="mk-kicker">Questions</div>
            <h2 className="mk-h2">What people ask us first.</h2>
          </Reveal>
          <div className="mk-faq">
            {faq(freeCards, freePresses).map(([q, a]) => (
              <details key={q}>
                <summary>{q}</summary>
                <p>{a}</p>
              </details>
            ))}
          </div>
        </div>
      </section>

      <section className="mk-section dark mk-cta">
        <div className="mk-wrap">
          <Reveal>
            <h2>Ready to say “the next one’s on us”?</h2>
            <p>Create your account, add your first restaurant and enter a card. It takes a few minutes{freeCards > 0 ? `, and your first ${freeCards === 1 ? 'card is' : `${freeCards} cards are`} mailed free` : ', and it costs nothing until a card goes out'}.</p>
            <div className="mk-hero-cta" style={{ marginTop: '2rem' }}>
              <Link to={start.to} className="mk-btn mk-btn-primary">{start.label}</Link>
              <Link to="/contact" className="mk-btn mk-btn-ghost">Talk to us first</Link>
            </div>
          </Reveal>
        </div>
      </section>
    </PublicLayout>
  )
}
