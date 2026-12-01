import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'

const stroke = (d: string) => (
  <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d={d} /></svg>
)

function Tile({ to, icon, title, say, children, tone }: { to: string; icon: ReactNode; title: string; say: string; children: ReactNode; tone: string }) {
  return (
    <Link to={to} className={`mk-benefit ${tone}`}>
      <span className="mk-benefit-head">
        <span className="mk-benefit-ico">{icon}</span>
        <span className="mk-benefit-title">{title}</span>
      </span>
      <span className="mk-benefit-show" aria-hidden="true">{children}</span>
      <span className="mk-benefit-say">{say}</span>
    </Link>
  )
}

/**
 * The first thing a visitor sees beside the headline: every benefit at a glance, each with a small picture of itself
 * (the time saved as two bars, the three steps, where a card stands, the assistant's faces, a little chart, a checked
 * address). Each one leads to its part of the page further down.
 */
export default function BenefitBoard({ mailed }: { mailed: string }) {
  return (
    <div className="mk-benefits" aria-label="What you get">
      <Tile to="/#time" tone="time" icon={stroke('M12 7v5l3 2M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18z')} title="10× faster than by hand"
        say="A card by hand takes about a quarter of an hour. Here you type, check and send.">
        <span className="mk-bars">
          <span className="mk-bar hand"><i /><b>By hand · 15 min</b></span>
          <span className="mk-bar ours"><i /><b>Here · 1½ min</b></span>
        </span>
      </Tile>

      <Tile to="/#mailing" tone="easy" icon={stroke('M3 7l9 6 9-6M4 5h16a1 1 0 0 1 1 1v12a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z')} title="Easy as 1, 2, mailed"
        say={`Printed, stamped and posted for ${mailed} a card. Nothing to print, no stamps to buy.`}>
        <span className="mk-steps3">
          <span><b>1</b>Type it</span>
          <span><b>2</b>Check it</span>
          <span className="done"><b>✓</b>In the mail</span>
        </span>
      </Tile>

      <Tile to="/#features" tone="track" icon={stroke('M6 8a6 6 0 0 1 12 0c0 7 3 8 3 8H3s3-1 3-8M10 20a2 2 0 0 0 4 0')} title="Every card tracked"
        say="See what is in the mail, and who is due a follow-up call. Nothing is forgotten.">
        <span className="mk-track">
          <span className="past first"><i />Sent</span>
          <span className="past"><i />In the mail</span>
          <span className="now"><i />Follow up</span>
          <span><i />Redeemed</span>
        </span>
      </Tile>

      <Tile to="/#assistant" tone="ai" icon={stroke('M12 3l1.800 4.700L18.500 9.500l-4.700 1.800L12 16l-1.800-4.700L5.500 9.500l4.700-1.800L12 3zM19 15l.800 2.200L22 18l-2.200.800L19 21l-.800-2.200L16 18l2.200-.800L19 15z')} title="An assistant fills it in"
        say="It reads your notes, suggests a fair reward and drafts the email. You check and save.">
        <span className="mk-minifaces">
          <span>🙂</span><span className="on">😐</span><span>🙁</span><span>😠</span><span>😡</span>
          <em>a free dessert</em>
        </span>
      </Tile>

      <Tile to="/#look" tone="report" icon={stroke('M4 20V10M10 20V4M16 20v-7M22 20H2')} title="Reports that show why"
        say="By restaurant, by reason and over time, so you can fix the cause.">
        <span className="mk-minichart">
          <i style={{ height: '46%' }} /><i style={{ height: '72%' }} /><i style={{ height: '58%' }} /><i style={{ height: '100%' }} /><i style={{ height: '64%' }} /><i style={{ height: '38%' }} /><i style={{ height: '52%' }} />
        </span>
      </Tile>

      <Tile to="/#features" tone="address" icon={stroke('M12 21s-7-6.200-7-11a7 7 0 0 1 14 0c0 4.800-7 11-7 11zM9.500 10l1.800 1.800L14.800 8.300')} title="Addresses verified"
        say="Each address is checked against postal records before the card goes out.">
        <span className="mk-miniaddr">
          <span>742 Maple St, Springfield, IL</span>
          <b>✓ Verified</b>
        </span>
      </Tile>
    </div>
  )
}
