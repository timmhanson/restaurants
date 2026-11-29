import { useEffect, useState, type FormEvent } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { api } from '../api/client'
import type { LoginResponse } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { Alert, Field } from '../components/ui'
import AuthCard from './AuthCard'

/**
 * A forgotten password: name the login (or its email address), then enter the 6-digit code emailed to the address on
 * the account together with a new password. A login with no email on file cannot be reset this way, and the page
 * says who can: there is always the way back to signing in.
 */
export default function ForgotPasswordPage() {
  const { applyLogin } = useAuth()
  const nav = useNavigate()
  const [login, setLogin] = useState('')
  const [sent, setSent] = useState(false)
  const [code, setCode] = useState('')
  const [password, setPassword] = useState('')
  const [wait, setWait] = useState(0)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    if (wait <= 0) return
    const t = window.setTimeout(() => setWait((w) => w - 1), 1000)
    return () => window.clearTimeout(t)
  }, [wait])

  const ask = async () => {
    setBusy(true)
    setError(null)
    try {
      const res = await api.post<{ resendAfterSeconds: number }>('/auth/forgot', { login })
      setSent(true)
      setWait(res.resendAfterSeconds)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }
  const reset = async (e: FormEvent) => {
    e.preventDefault()
    if (password.length < 8) return setError('Choose a password of at least 8 characters.')
    setBusy(true)
    setError(null)
    try {
      const res = await api.post<LoginResponse>('/auth/reset', { login, code, newPassword: password })
      applyLogin(res)
      nav('/', { replace: true })
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <AuthCard wide>
      <h1>Forgot your password?</h1>
      {!sent ? (
        <>
          <p className="muted">Enter your username or the email address on your account. We email a 6-digit code to the address on file.</p>
          {error && <Alert kind="error">{error}</Alert>}
          <form onSubmit={(e) => { e.preventDefault(); void ask() }}>
            <Field label="Username or email">
              <input value={login} onChange={(e) => setLogin(e.target.value)} autoComplete="username" maxLength={200} autoFocus required />
            </Field>
            <button className="btn btn-primary" type="submit" disabled={busy}>{busy ? 'Sending…' : 'Email me a code'}</button>
          </form>
        </>
      ) : (
        <>
          <Alert kind="info">If that login has an email address on file, a 6-digit code is on its way to it. It works for 10 minutes.</Alert>
          {error && <Alert kind="error">{error}</Alert>}
          <form onSubmit={reset}>
            <Field label="6-digit code">
              <input className="code-input" value={code} onChange={(e) => setCode(e.target.value.replace(/\D/g, '').slice(0, 6))} inputMode="numeric" autoComplete="one-time-code" pattern="\d{6}" autoFocus required />
            </Field>
            <Field label="New password" hint="At least 8 characters.">
              <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" minLength={8} maxLength={200} required />
            </Field>
            <button className="btn btn-primary" type="submit" disabled={busy || code.length !== 6}>{busy ? 'Saving…' : 'Set my password and sign in'}</button>
          </form>
          <div className="login-links">
            <button type="button" className="btn-link" onClick={() => void ask()} disabled={busy || wait > 0}>{wait > 0 ? `Send a new code in ${wait}s` : 'Send a new code'}</button>
            <button type="button" className="btn-link" onClick={() => { setSent(false); setCode(''); setError(null) }} disabled={busy}>Try a different login</button>
          </div>
        </>
      )}
      <p className="muted small" style={{ margin: '1rem 0 0' }}>
        No code? Your login may have no email address on file, and the shared team login never does. Your owner or manager can reset it for you on their Staff screen.
      </p>
      <div className="login-links">
        <Link to="/login">Back to sign in</Link>
      </div>
    </AuthCard>
  )
}
