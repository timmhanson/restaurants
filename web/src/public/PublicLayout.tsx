import { useEffect, useState, type ReactNode } from 'react'
import { Link, NavLink, useLocation } from 'react-router-dom'
import { api } from '../api/client'
import { useAuth } from '../auth/AuthContext'
import { COMPANY, COMPANY_URL, CompanyLine, LogoMark, PRODUCT, Tagline } from '../components/Brand'
import './public.css'

export interface PublicAiLevel { name: string; says: string; priceMills: number; price: string }
export interface PublicPrices {
  mailedCents: number
  printCents: number
  assistant: PublicAiLevel[]
  assistantMonthlyLimitCents: number
  designTries: number
  cardFeePercent: number
  bankFeePercent: number
}
/** freeMailedCards and freeAssistantUses: what a new account gets free to begin with (0 when it gets none). */
export interface PublicSite { name: string; company: string; companyUrl: string; contactEmail: string; signUpOpen: boolean; prices: PublicPrices; freeMailedCards: number; freeAssistantUses: number }

let cached: PublicSite | null = null
let asking: Promise<PublicSite> | null = null

/** What the site tells anyone: its prices as they are set now, and whether people can create an account themselves. Null until the answer is in. */
export function usePublicSite(): PublicSite | null {
  const [site, setSite] = useState<PublicSite | null>(cached)
  useEffect(() => {
    if (cached) return
    let live = true
    // Asked once, however many parts of the page want it.
    asking ??= api.get<PublicSite>('/public/site')
    asking.then((s) => { cached = s; if (live) setSite(s) }).catch(() => { asking = null })
    return () => { live = false }
  }, [])
  return site
}

export const dollars = (cents: number) => `$${(cents / 100).toFixed(2)}`

/** "your first 3 mailed cards and 20 presses of the assistant are on us": what a new account gets free. Empty when it gets nothing. */
export function freeToStart(cards: number, presses: number): string {
  const parts = [
    cards > 0 ? (cards === 1 ? 'mailed card' : `${cards} mailed cards`) : '',
    presses > 0 ? (presses === 1 ? 'press of the assistant' : `${presses} presses of the assistant`) : '',
  ].filter(Boolean)
  if (parts.length === 0) return ''
  const single = parts.length === 1 && (cards === 1 || (cards === 0 && presses === 1))
  return `your first ${parts.join(' and ')} ${single ? 'is' : 'are'} on us`
}

/** Fades a block in the first time it scrolls into view. People who ask for less motion get it at once. */
export function Reveal({ children, className = '', delay = 0 }: { children: ReactNode; className?: string; delay?: number }) {
  const [el, setEl] = useState<HTMLDivElement | null>(null)
  const [seen, setSeen] = useState(false)
  useEffect(() => {
    if (!el || seen) return
    if (typeof IntersectionObserver === 'undefined') return setSeen(true)
    const io = new IntersectionObserver((entries) => { if (entries.some((e) => e.isIntersecting)) setSeen(true) }, { rootMargin: '0px 0px -8% 0px', threshold: 0.08 })
    io.observe(el)
    return () => io.disconnect()
  }, [el, seen])
  return (
    <div ref={setEl} className={`mk-reveal ${seen ? 'in' : ''} ${className}`} style={delay ? { transitionDelay: `${delay}ms` } : undefined}>
      {children}
    </div>
  )
}

/**
 * The frame of every public page: the bar across the top (the name, where to go, sign in), the page, and the footer.
 * `overHero` lets the bar sit clear over a dark first section until the page is scrolled.
 */
export default function PublicLayout({ children, overHero = false, title }: { children: ReactNode; overHero?: boolean; title?: string }) {
  const { user } = useAuth()
  const site = usePublicSite()
  const location = useLocation()
  const [scrolled, setScrolled] = useState(false)
  const [open, setOpen] = useState(false)

  useEffect(() => {
    const on = () => setScrolled(window.scrollY > 12)
    on()
    window.addEventListener('scroll', on, { passive: true })
    return () => window.removeEventListener('scroll', on)
  }, [])
  // A new page starts at its top; an address ending in #part goes to that part.
  useEffect(() => {
    setOpen(false)
    const id = location.hash.slice(1)
    const target = id ? document.getElementById(id) : null
    if (target) target.scrollIntoView({ behavior: 'smooth', block: 'start' })
    else window.scrollTo(0, 0)
    // The key changes with every click, so pressing the same link again (after scrolling away) goes there again.
  }, [location.pathname, location.hash, location.key])
  useEffect(() => {
    document.title = title ? `${title} · ${PRODUCT}` : `${PRODUCT}: coupon cards that bring guests back, mailed for you`
  }, [title])

  const start = user ? { to: '/enter', label: 'Open the site' } : site && !site.signUpOpen ? { to: '/contact', label: 'Get started' } : { to: '/signup', label: 'Create your account' }
  return (
    <div className="mk">
      <header className={`mk-nav ${overHero && !scrolled && !open ? 'clear' : 'solid'}`}>
        <div className="mk-wrap mk-nav-row">
          <div className="mk-brand">
            <Link to="/" className="mk-brand-link" aria-label={`${PRODUCT} home`}>
              <LogoMark size={34} />
            </Link>
            <div>
              <Link to="/" className="mk-brand-name">{PRODUCT}</Link>
              <Tagline />
              <CompanyLine />
            </div>
          </div>
          <button type="button" className="mk-menu" aria-label="Menu" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
            <span /><span /><span />
          </button>
          <nav className={`mk-links ${open ? 'open' : ''}`}>
            <Link to="/#mailing">Mailed for you</Link>
            <Link to="/#assistant">The assistant</Link>
            <Link to="/#features">Features</Link>
            <NavLink to="/prices">Prices</NavLink>
            <NavLink to="/contact">Contact</NavLink>
            {!user && <NavLink to="/login" className="mk-signin">Sign in</NavLink>}
            <Link to={start.to} className="mk-btn mk-btn-primary mk-btn-sm">{start.label}</Link>
          </nav>
        </div>
      </header>
      <main>{children}</main>
      <footer className="mk-footer">
        <div className="mk-wrap mk-footer-grid">
          <div>
            <div className="mk-brand">
              <LogoMark size={30} />
              <div>
                <div className="mk-brand-name">{PRODUCT}</div>
                <Tagline />
                <CompanyLine />
              </div>
            </div>
            <p className="mk-footer-say">Coupon cards that bring guests back: entered in about a minute, printed, stamped and mailed for you.</p>
          </div>
          <div>
            <h4>Product</h4>
            <Link to="/#mailing">Mailed for you</Link>
            <Link to="/#assistant">The assistant</Link>
            <Link to="/#features">Features</Link>
            <Link to="/prices">Prices</Link>
          </div>
          <div>
            <h4>Company</h4>
            <Link to="/contact">Contact us</Link>
            <Link to="/privacy">Privacy</Link>
            <a href={COMPANY_URL} target="_blank" rel="noopener noreferrer">{COMPANY}</a>
          </div>
          <div>
            <h4>Your account</h4>
            {user ? <Link to="/enter">Open the site</Link> : <Link to="/login">Sign in</Link>}
            {!user && <Link to={start.to}>{start.label}</Link>}
            {!user && <Link to="/forgot">Forgot password</Link>}
          </div>
        </div>
        <div className="mk-wrap mk-footer-end">© {new Date().getFullYear()} {COMPANY}. All rights reserved.</div>
      </footer>
    </div>
  )
}

/** The plain top of an inside page (Prices, Privacy, Contact): a title and a sentence on the brand's dark blue. */
export function PageHead({ kicker, title, children }: { kicker?: string; title: string; children?: ReactNode }) {
  return (
    <section className="mk-pagehead">
      <div className="mk-wrap">
        {kicker && <div className="mk-kicker light">{kicker}</div>}
        <h1>{title}</h1>
        {children && <p>{children}</p>}
      </div>
    </section>
  )
}
