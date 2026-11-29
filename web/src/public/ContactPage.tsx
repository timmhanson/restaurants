import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import PublicLayout, { PageHead, usePublicSite } from './PublicLayout'

const EMPTY = { name: '', email: '', company: '', phone: '', restaurants: '', topic: 'demo', message: '', website: '' }

/** Contact Us: a short form. What is sent is kept for the people who run the site and emailed to them. */
export default function ContactPage() {
  const site = usePublicSite()
  const [v, setV] = useState(EMPTY)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [sent, setSent] = useState<string | null>(null)
  const set = (k: keyof typeof EMPTY) => (e: { target: { value: string } }) => setV((s) => ({ ...s, [k]: e.target.value }))

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      const res = await api.post<{ message: string }>('/public/contact', v)
      setSent(res.message)
      setV(EMPTY)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <PublicLayout title="Contact us">
      <PageHead kicker="Contact us" title="Tell us about your restaurants.">
        Ask for a walk-through, a price for a larger group, or anything else. A person reads every message and writes back.
      </PageHead>
      <section className="mk-section" style={{ paddingTop: '3.5rem' }}>
        <div className="mk-wrap mk-contact">
          {sent ? (
            <div className="mk-form mk-sent" role="status">
              <div>
                <div className="tick">✓</div>
                <h2 className="mk-h2" style={{ margin: '0 auto', fontSize: '1.7rem' }}>Thank you</h2>
                <p className="mk-lead" style={{ margin: '0.8rem auto 1.5rem' }}>{sent}</p>
                <div style={{ display: 'flex', gap: '0.7rem', justifyContent: 'center', flexWrap: 'wrap' }}>
                  <Link to="/" className="mk-btn mk-btn-blue">Back to the home page</Link>
                  <button type="button" className="mk-btn mk-btn-line" onClick={() => setSent(null)}>Send another</button>
                </div>
              </div>
            </div>
          ) : (
            <form className="mk-form" onSubmit={submit}>
              {error && <div className="err" role="alert">{error}</div>}
              <div className="two">
                <label>Your name<input value={v.name} onChange={set('name')} autoComplete="name" maxLength={120} required /></label>
                <label>Email address<input type="email" value={v.email} onChange={set('email')} autoComplete="email" maxLength={200} required /></label>
              </div>
              <div className="two">
                <label><span>Company or restaurant <span className="opt">(optional)</span></span><input value={v.company} onChange={set('company')} autoComplete="organization" maxLength={160} /></label>
                <label><span>Phone <span className="opt">(optional)</span></span><input type="tel" value={v.phone} onChange={set('phone')} autoComplete="tel" maxLength={40} /></label>
              </div>
              <div className="two">
                <label>How many restaurants?
                  <select value={v.restaurants} onChange={set('restaurants')}>
                    <option value="">Choose…</option>
                    <option value="1">1</option>
                    <option value="2-5">2 to 5</option>
                    <option value="6-20">6 to 20</option>
                    <option value="21+">More than 20</option>
                  </select>
                </label>
                <label>What is it about?
                  <select value={v.topic} onChange={set('topic')}>
                    <option value="demo">I would like a walk-through</option>
                    <option value="pricing">Prices for my group</option>
                    <option value="question">A question</option>
                    <option value="support">Help with my account</option>
                  </select>
                </label>
              </div>
              <label>Your message<textarea value={v.message} onChange={set('message')} maxLength={4000} required placeholder="What would you like to know, and when is a good time to reach you?" /></label>
              {/* Nobody sees this field; only a robot fills it in. */}
              <div className="mk-hp" aria-hidden="true"><label>Website <input tabIndex={-1} autoComplete="off" value={v.website} onChange={set('website')} /></label></div>
              <div style={{ display: 'flex', alignItems: 'center', gap: '1rem', flexWrap: 'wrap' }}>
                <button type="submit" className="mk-btn mk-btn-blue" disabled={busy}>{busy ? 'Sending…' : 'Send message'}</button>
                <span style={{ fontSize: '0.88rem', color: 'var(--mk-muted)' }}>We use this only to answer you. See <Link to="/privacy">Privacy</Link>.</span>
              </div>
            </form>
          )}
          <aside className="mk-aside">
            <div>
              <h3>Prefer email?</h3>
              <p>Write to {site ? <a href={`mailto:${site.contactEmail}`}>{site.contactEmail}</a> : '…'} and it reaches the same people.</p>
            </div>
            <div>
              <h3>Already a customer?</h3>
              <p>Choose “Help with my account” and tell us the login you use. Never send us a password.</p>
            </div>
            <div>
              <h3>Ready to start?</h3>
              <p>{site && !site.signUpOpen ? 'Tell us in the form and we will set your account up with you.' : <>You can <Link to="/signup">create your account</Link> yourself in a minute, and write to us whenever you get stuck.</>}</p>
            </div>
          </aside>
        </div>
      </section>
    </PublicLayout>
  )
}
