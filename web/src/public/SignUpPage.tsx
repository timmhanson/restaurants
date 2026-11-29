import { useEffect, useState, type FormEvent } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { api } from '../api/client'
import type { LoginResponse } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { Alert, Field, Spinner } from '../components/ui'
import AuthCard from './AuthCard'
import { usePublicSite } from './PublicLayout'

interface Started { token: string; emailMasked: string; expiresAt: string; resendAfterSeconds: number }

/**
 * Creating an account from the public site: who you are and your company, then the 6-digit code emailed to you.
 * The right code creates your investment group with you as its administrator and signs you in, to Getting Started.
 * Every step has a way back, and nothing is created until the code proves the email address.
 */
export default function SignUpPage() {
  const site = usePublicSite()
  const { applyLogin } = useAuth()
  const nav = useNavigate()
  const [v, setV] = useState({ name: '', company: '', email: '', password: '', website: '' })
  const [step, setStep] = useState<Started | null>(null)
  const [code, setCode] = useState('')
  const [wait, setWait] = useState(0)
  const [error, setError] = useState<string | null>(null)
  const [note, setNote] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const set = (k: keyof typeof v) => (e: { target: { value: string } }) => setV((s) => ({ ...s, [k]: e.target.value }))

  useEffect(() => {
    if (wait <= 0) return
    const t = window.setTimeout(() => setWait((w) => w - 1), 1000)
    return () => window.clearTimeout(t)
  }, [wait])

  const run = async (work: () => Promise<void>) => {
    setBusy(true)
    setError(null)
    setNote(null)
    try {
      await work()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  const start = (e: FormEvent) => {
    e.preventDefault()
    if (v.password.length < 8) return setError('Choose a password of at least 8 characters.')
    void run(async () => {
      const res = await api.post<Started>('/public/signup', { name: v.name, company: v.company, email: v.email, password: v.password, website: v.website })
      setStep(res)
      setCode('')
      setWait(res.resendAfterSeconds)
    })
  }
  const verify = (e: FormEvent) => {
    e.preventDefault()
    if (!step) return
    void run(async () => {
      const res = await api.post<LoginResponse>('/public/signup/verify', { token: step.token, code })
      applyLogin(res)
      nav('/welcome', { replace: true })
    })
  }
  const resend = () => {
    if (!step) return
    void run(async () => {
      const res = await api.post<Started>('/public/signup/resend', { token: step.token })
      setStep(res)
      setWait(res.resendAfterSeconds)
      setNote('A new code is on its way. The earlier one no longer works.')
    })
  }

  if (!site) return <AuthCard><Spinner /></AuthCard>
  if (!site.signUpOpen) {
    return (
      <AuthCard wide>
        <h1>Create an account</h1>
        <p className="muted">New accounts are set up with us for now, so that everything is ready when you first sign in. Send us a note and we will get you going.</p>
        <div className="actions" style={{ marginTop: '1rem' }}>
          <Link className="btn btn-primary" to="/contact">Contact us</Link>
          <Link className="btn" to="/login">Sign in</Link>
        </div>
      </AuthCard>
    )
  }

  return (
    <AuthCard wide>
      {!step ? (
        <>
          <h1>Create your account</h1>
          <p className="muted">It takes a minute. You will be the administrator for your restaurants, and you can add your owners and managers afterwards.</p>
          {error && <Alert kind="error">{error}</Alert>}
          <form onSubmit={start}>
            <Field label="Your name">
              <input value={v.name} onChange={set('name')} autoComplete="name" maxLength={120} autoFocus required />
            </Field>
            <Field label="Your company or restaurant group" hint="How your restaurants are known together. You add each restaurant after signing in.">
              <input value={v.company} onChange={set('company')} autoComplete="organization" maxLength={120} required />
            </Field>
            <Field label="Email address" hint="You sign in with it, and a 6-digit code is sent to it now to check it is yours.">
              <input type="email" value={v.email} onChange={set('email')} autoComplete="email" maxLength={100} required />
            </Field>
            <Field label="Choose a password" hint="At least 8 characters.">
              <input type="password" value={v.password} onChange={set('password')} autoComplete="new-password" minLength={8} maxLength={200} required />
            </Field>
            {/* Nobody sees this field; only a robot fills it in. */}
            <div className="mk-hp" aria-hidden="true">
              <label>Website <input tabIndex={-1} autoComplete="off" value={v.website} onChange={set('website')} /></label>
            </div>
            <button className="btn btn-primary" type="submit" disabled={busy}>{busy ? 'Sending your code…' : 'Email me a code'}</button>
          </form>
          <p className="muted small" style={{ margin: '0.9rem 0 0' }}>
            Creating an account costs nothing. See the <Link to="/prices">prices</Link> and how we look after your <Link to="/privacy">information</Link>.
          </p>
          <div className="login-links">
            <span>Already have a login? <Link to="/login">Sign in</Link></span>
          </div>
        </>
      ) : (
        <>
          <h1>Check your email</h1>
          <p className="muted">We sent a 6-digit code to <strong>{v.email.trim()}</strong>. Enter it here within 10 minutes to finish.</p>
          {error && <Alert kind="error">{error}</Alert>}
          {note && <Alert kind="info">{note}</Alert>}
          <form onSubmit={verify}>
            <Field label="6-digit code">
              <input className="code-input" value={code} onChange={(e) => setCode(e.target.value.replace(/\D/g, '').slice(0, 6))} inputMode="numeric" autoComplete="one-time-code" pattern="\d{6}" autoFocus required />
            </Field>
            <button className="btn btn-primary" type="submit" disabled={busy || code.length !== 6}>{busy ? 'Checking…' : 'Create my account'}</button>
          </form>
          <div className="login-links">
            <button type="button" className="btn-link" onClick={resend} disabled={busy || wait > 0}>{wait > 0 ? `Send a new code in ${wait}s` : 'Send a new code'}</button>
            <button type="button" className="btn-link" onClick={() => { setStep(null); setError(null); setNote(null) }} disabled={busy}>Use a different email</button>
          </div>
          <p className="muted small" style={{ margin: '0.9rem 0 0' }}>Nothing arriving? Look in your junk folder, or <Link to="/contact">tell us</Link> and we will set you up.</p>
        </>
      )}
    </AuthCard>
  )
}
